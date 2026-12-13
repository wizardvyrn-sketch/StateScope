using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>実行後の分類(triage)と再判定・レポートを、架空の記録と偽の AI コマンドで確かめる。</summary>
public class TriageTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 22, 0, 0, TimeSpan.FromHours(9));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "statescope-triage-" + Guid.NewGuid().ToString("N"));

    private const string Model = """
        schema: 1
        terminals:
          t:
            states:
              Home: { screen: Home, expect: { a.enabled: true } }
        """;

    public TriageTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "defs", "model"));
        File.WriteAllText(Path.Combine(_dir, "defs", "model", "t.yaml"), Model);
        var events = new List<RunEvent>
        {
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1", ["system"] = "fake" } },
        };
        long seq = 0;
        foreach (var id in new[] { "s1", "s2" })
        {
            var t = T0.AddSeconds(seq * 10);
            events.Add(new() { Ev = "scenario.start", Rt = t, Scenario = id, Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Schema = 1, Scenario = id }) } });
            events.Add(Sym(id, t.AddSeconds(1), ++seq, true));
            events.Add(Sym(id, t.AddSeconds(2), ++seq, false)); // a.enabled=false は未定義(2 秒続く)
            events.Add(Sym(id, t.AddSeconds(4), ++seq, true));
            events.Add(new() { Ev = "scenario.end", Rt = t.AddSeconds(5), Scenario = id, Data = new JsonObject { ["aborted"] = false } });
        }
        File.WriteAllLines(Path.Combine(_dir, "events.jsonl"), events.Select(RecordJson.Serialize));
        var j = Judge.Run(events, Yaml.Parse<ModelDef>(Model, "m"), "h");
        Artifacts.WriteJudgement(_dir, j);
    }

    private static RunEvent Sym(string scenario, DateTimeOffset t, long seq, bool enabled) => new()
    {
        Ev = "symbol",
        Rt = t,
        Scenario = scenario,
        Terminal = "t",
        Symbol = new StateSymbol
        {
            Kind = SymbolKind.Full, Time = t, Terminal = "t", Seq = seq, Screen = "Home",
            Values = new Dictionary<string, JsonNode?> { ["a.enabled"] = enabled, ["process.state"] = "running" },
        },
    };

    [Fact]
    public void Identical_undefined_states_are_merged_into_one_group()
    {
        var j = Artifacts.ReadJudgement(_dir)!;
        var g = Assert.Single(Triage.GroupReviewItems(j));
        Assert.Equal(2, g.Occurrences.Count);
    }

    [Fact]
    public void Prompt_has_other_terminals_and_internal_events_around_the_item()
    {
        // 1.22A(E-3): 未定義の状態の 8 秒前のエラーのログ(タイムラインの -3 秒より前)、近くの多くの情報のログ、長い行、ほかの端末の状態
        var s = T0.AddMinutes(1);
        var events = new List<RunEvent>
        {
            new() { Ev = "run.start", Rt = s, Data = new JsonObject { ["runId"] = "r2" } },
            new() { Ev = "scenario.start", Rt = s, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Schema = 1, Scenario = "s1" }) } },
            Sym("s1", s.AddSeconds(1), 1, true),
            new() { Ev = "symbol", Rt = s.AddSeconds(1), Scenario = "s1", Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = s.AddSeconds(1), Terminal = "u", Seq = 1, Screen = "Board", Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running" } } },
            new() { Ev = "log", Rt = s.AddSeconds(2), Scenario = "s1", Terminal = "server", Level = "ERROR", Message = "db write failed: timeout" },
        };
        for (int i = 0; i < 20; i++)
            events.Add(new() { Ev = "log", Rt = s.AddSeconds(5 + i * 0.25), Scenario = "s1", Terminal = "server", Level = "info", Message = $"tick {i} " + new string('x', i == 19 ? 400 : 5) });
        events.Add(Sym("s1", s.AddSeconds(10), 2, false)); // 未定義(10 秒)
        events.Add(Sym("s1", s.AddSeconds(12), 3, true));
        events.Add(new() { Ev = "scenario.end", Rt = s.AddSeconds(13), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } });
        var model = Yaml.Parse<ModelDef>(Model, "m");
        var j = Judge.Run(events, model, "h");

        var (prompt, included, _, _) = Triage.BuildPrompt(_dir, events, Triage.GroupReviewItems(j), Model, maxTokens: 50_000, model);

        Assert.Single(included);
        Assert.Contains("そのときのほかの端末の状態: u=(Board)", prompt);
        Assert.Contains("-8.000 server log [ERROR] db write failed: timeout", prompt);   // 警告以上は遠くても入る
        var context = prompt[prompt.IndexOf("内部の出来事", StringComparison.Ordinal)..];
        Assert.Equal(Triage.ContextLines, context.Split('\n').Count(l => l.Contains(" server log ")));
        // 長い行は切る: 内部の出来事は 160 文字、タイムラインは 300 文字まで
        Assert.Contains("…", context);
        Assert.All(context.Split('\n'), l => Assert.True(l.TrimEnd('\r').Length <= Triage.ContextChars, l));
        Assert.All(prompt.Split('\n').Where(l => l.Contains(" log [")), l => Assert.True(l.TrimEnd('\r').Length <= Triage.MaxLine, l));
    }

    [Fact]
    public void Budget_overflow_is_left_unclassified()
    {
        var j = Artifacts.ReadJudgement(_dir)!;
        var events = RecordJson.ReadFile(Path.Combine(_dir, "events.jsonl"));
        var (_, included, unclassified, _) = Triage.BuildPrompt(_dir, events, Triage.GroupReviewItems(j), Model, maxTokens: 300);
        Assert.Empty(included);
        Assert.Single(unclassified);
    }

    [Fact]
    public void Fake_ai_command_result_is_saved_and_shown_in_the_report()
    {
        // 1.51A: Windows は cmd のスクリプト、ほかは sh のスクリプト(ホストは OS のシェルで AI のコマンドを動かす)
        const string json = "{\"items\":[{\"id\":\"G1\",\"category\":\"model-candidate\",\"title\":\"disabled home\",\"reason\":\"test\",\"suggestion\":\"\"}]}";
        var fake = Path.Combine(_dir, OperatingSystem.IsWindows() ? "fake-ai.cmd" : "fake-ai.sh");
        if (OperatingSystem.IsWindows()) File.WriteAllText(fake, $"@echo off\r\nmore > nul\r\necho {json}\r\n");
        else
        {
            File.WriteAllText(fake, $"#!/bin/sh\ncat > /dev/null\necho '{json}'\n");
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int code = Triage.Run(_dir, $"\"{fake}\"", 50000, dryRun: false, stdout, stderr);

        Assert.True(code == Cli.ExitOk, stderr.ToString());
        var triage = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "triage.json")))!;
        Assert.Equal("model-candidate", triage["items"]![0]!["category"]!.GetValue<string>());
        Assert.Contains("disabled home", File.ReadAllText(Path.Combine(_dir, "report.html")));
    }

    [Fact]
    public void Rejudge_with_a_widened_model_turns_review_into_pass()
    {
        File.WriteAllText(Path.Combine(_dir, "defs", "system.yaml"), "schema: 1\nname: fake\n");
        File.WriteAllText(Path.Combine(_dir, "defs", "model", "t.yaml"), Model + "\n      Busy: { screen: Home, expect: { a.enabled: false } }\n");
        var stdout = new StringWriter();

        Cli.Rejudge(_dir, Path.Combine(_dir, "defs"), write: true, stdout, new StringWriter());

        Assert.Contains("review → pass", stdout.ToString());
        Assert.Equal(Verdict.Pass, Artifacts.ReadJudgement(_dir)!.Verdict);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
