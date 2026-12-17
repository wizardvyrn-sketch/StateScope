using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>
/// 1.61A: ステップの確認(04 §4.4 の check)。コマンドの結果で合否を決める。端末もエージェントも要らないので、
/// 実行(Runner)からレポート・再判定までをこのテストの中で通せる。コマンドは cmd と sh の両方で同じ意味になる書き方だけ使う。
/// </summary>
public class CheckTests
{
    [Theory]
    [InlineData(null, 0, "", "pass")]
    [InlineData(null, 1, "", "fail")]
    [InlineData("exit0", 2, "", "error")]
    [InlineData("exit0", 0, "False", "pass")]             // exit0 は出力を見ない
    [InlineData("true", 0, "log line\nTrue\n", "pass")]  // 最後の空でない行
    [InlineData("true", 0, "TRUE\r\n\r\n", "pass")]      // 大文字小文字・CRLF・後ろの空行
    [InlineData("true", 0, "False", "fail")]             // PowerShell の $false(終了コード 0)
    [InlineData("true", 1, "False", "fail")]
    [InlineData("true", 0, "", "error")]
    [InlineData("true", 0, "yes", "error")]
    [InlineData("true", 1, "", "error")]                 // スクリプトが例外で終わった
    public void A_try_is_pass_fail_or_undecided(string? pass, int exit, string stdout, string expected)
    {
        Assert.Equal(expected, CheckRule.Classify(pass, exit, stdout, null).Result);
    }

    [Fact]
    public void A_command_that_did_not_finish_is_undecided_with_its_reason()
    {
        var t = CheckRule.Classify("exit0", null, null, "did not finish within 1s");
        Assert.Equal(("error", "did not finish within 1s"), (t.Result, t.Reason));
        Assert.Equal(new string('x', 200) + "…", CheckRule.LastLine(new string('x', 300)));
    }

    static string NewDefs(string commands, params (string Name, string Yaml)[] scenarios)
    {
        var dir = Path.Combine(Path.GetTempPath(), "statescope-check-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "scenarios"));
        Directory.CreateDirectory(Path.Combine(dir, "model"));
        Directory.CreateDirectory(Path.Combine(dir, "secrets"));
        Directory.CreateDirectory(Path.Combine(dir, "checks"));
        File.WriteAllText(Path.Combine(dir, "secrets", "agent.token"), "test-token-not-secret");
        File.WriteAllText(Path.Combine(dir, "checks", "ok.txt"), "x");
        File.WriteAllText(Path.Combine(dir, "system.yaml"), "schema: 1\nname: checks\nagents: {}\nterminals: {}\ncommands:\n" + commands);
        File.WriteAllText(Path.Combine(dir, "model", "m.yaml"), "schema: 1\n");
        foreach (var (name, yaml) in scenarios) File.WriteAllText(Path.Combine(dir, "scenarios", name + ".yaml"), "schema: 1\n" + yaml);
        return dir;
    }

    static string EnvRef(string name) => OperatingSystem.IsWindows() ? $"%{name}%" : "$" + name;

    [Fact]
    public void Validation_refuses_unknown_http_and_misspelt_checks()
    {
        var dir = NewDefs(
            "  ok: { run: 'echo True' }\n  web: { http: 'POST http://localhost:1/x' }\n",
            ("s", """
                steps:
                  - check: { command: nope }
                  - check: { command: web }
                  - check: { command: ok, pass: yes, every: 0s, within: soon, env: { "1BAD": x, GOOD: "${secret:missing}" } }
                  - parallel: [ { check: { command: ok } }, { wait: 1s } ]
                  - check: { command: ok }
                """));
        try
        {
            var errors = DefinitionSet.Load(dir).Validate();
            Assert.Contains(errors, e => e.Contains("step 1: check: 'nope' is not an allowed command", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("step 2: check: command 'web' needs run", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("step 3: check: pass must be exit0 or true", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("step 3: check.every: must be a positive duration", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("step 3: check.within: invalid duration", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("'1BAD' is not an environment variable name", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("secret 'missing' not found", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("step 4 parallel 1: only on, do, wait", StringComparison.Ordinal));
            Assert.DoesNotContain(errors, e => e.Contains("step 5", StringComparison.Ordinal));   // check だけのステップは空ではない
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_run_decides_from_the_command_and_rejudging_gives_the_same_verdict()
    {
        var dir = NewDefs(
            $"  says-true: {{ run: 'echo True' }}\n  says-false: {{ run: 'echo False' }}\n  exit1: {{ run: 'exit 1' }}\n  exit3: {{ run: 'exit 3' }}\n" +
            $"  ticket: {{ run: 'echo {EnvRef("TICKET")}' }}\n",
            ("a-pass", "steps:\n  - check: { command: says-true, pass: \"true\" }\n  - check: { command: exit1, pass: \"true\" }\n"),
            ("b-false", "steps:\n  - check: { command: says-false, pass: \"true\", within: 1s, every: 300ms }\n  - check: { command: says-true, pass: \"true\" }\n"),
            ("c-exit1", "steps:\n  - check: { command: exit1 }\n"),
            ("d-exit3", "steps:\n  - check: { command: exit3 }\n"),
            ("e-env", "steps:\n  - check: { command: ticket, pass: exit0, env: { TICKET: \"42\" } }\n"));
        try
        {
            var o = new StringWriter();
            var code = Cli.Run(["run", dir, "--out", Path.Combine(dir, "runs")], o, new StringWriter());
            var text = o.ToString();
            Assert.Equal(Cli.ExitFailed, code);
            // a: 2 つ目の確認は exit 1 でも、約束 true では出力(空)が True/False でないので決められない = 中断
            Assert.Matches(@"a-pass(:| \.\.\.) aborted", text);   // 途中の判定の行が挟まると「名前: 結果」
            Assert.Contains("check exit1 could not decide: printed nothing (exit code 1)", text);
            // b: やり直しても False → 不合格。後ろのステップは流さない
            Assert.Matches(@"b-false(:| \.\.\.) fail", text);   // 途中の判定の行が挟まると「名前: 結果」
            Assert.Matches(@"check says-false failed after [2-9] tries: printed False", text);
            Assert.Matches(@"c-exit1(:| \.\.\.) fail", text);   // 途中の判定の行が挟まると「名前: 結果」
            Assert.Contains("[check-failed]", text);
            Assert.Matches(@"d-exit3(:| \.\.\.) aborted", text);   // 途中の判定の行が挟まると「名前: 結果」
            Assert.Contains("exit code 3 (0 = pass, 1 = fail)", text);
            Assert.Matches(@"e-env(:| \.\.\.) pass", text);   // 途中の判定の行が挟まると「名前: 結果」

            var run = Directory.GetDirectories(Path.Combine(dir, "runs")).Single();
            var checks = File.ReadAllLines(Path.Combine(run, "events.jsonl")).Select(l => JsonNode.Parse(l)!).Where(n => (string?)n["ev"] == "check").ToList();
            var env = checks.Single(c => (string?)c["scenario"] == "e-env");
            Assert.Equal("42", (string?)env["data"]!["env"]!["TICKET"]);
            Assert.Equal("42", (string?)env["data"]!["last"]);                 // 標準出力は最後の行だけ
            Assert.Null(env["data"]!["stdout"]);
            Assert.Single(checks, c => (string?)c["scenario"] == "b-false");   // b の 2 つ目は流さない

            // 再判定はコマンドを動かさず、記録だけで同じ結果
            var ro = new StringWriter();
            Assert.Equal(Cli.ExitOk, Cli.Run(["rejudge", run], ro, new StringWriter()));
            foreach (var (s, v) in new[] { ("a-pass", "aborted"), ("b-false", "fail"), ("c-exit1", "fail"), ("d-exit3", "aborted"), ("e-env", "pass") })
                Assert.Contains($"{s}: {v} → {v}", ro.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_index_names_the_check_and_the_script_files_but_not_the_command_line()
    {
        var dir = NewDefs("  probe-db: { run: 'powershell -NoProfile -File checks/ok.txt -Secret abc' }\n",
            ("s", "steps:\n  - check: { command: probe-db, pass: \"true\", env: { X: \"1\" } }\n"));
        try
        {
            var json = DefinitionIndex.ToJson(DefinitionIndex.Build(DefinitionSet.Load(dir)));
            var idx = JsonNode.Parse(json)!;
            var step = idx["scenarios"]![0]!["steps"]![0]!;
            Assert.Equal(("probe-db", "true"), ((string?)step["check"]!["command"], (string?)step["check"]!["pass"]));
            Assert.Equal(["checks/ok.txt"], idx["commands"]!.AsArray().Single()!["files"]!.AsArray().Select(f => (string?)f));
            Assert.DoesNotContain("powershell", json, StringComparison.Ordinal);
            Assert.DoesNotContain("abc", json, StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, true); }
    }
}
