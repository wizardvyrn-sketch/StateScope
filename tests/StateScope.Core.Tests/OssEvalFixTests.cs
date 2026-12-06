using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;
using Xunit;

namespace StateScope.Core.Tests;

/// <summary>OSS の題材(Uptime Kuma)の評価で見つけた問題の修正: 1.8C(案 G-4、G-6)、1.9A(案 G-3)。</summary>
public class OssEvalFixTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 23, 0, 0, TimeSpan.FromHours(9));

    [Fact]
    public void Changes_ignores_a_value_shorter_than_transient_settle()
    {
        // G-4: サーバーを起動し直すと画面がページを読み直し、一時停止の印が 0.2 秒だけ消えて戻る。これを変化と数えない
        var model = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              ops1:
                states:
                  Board: { screen: Board }
              server:
                events:
                  paused: { log: { pattern: '^paused$' } }
            constraints:
              - name: pause flag changes only with a server event
                when: { terminal: ops1, changes: shopPaused.exists }
                then: { terminal: server, event: paused, within: 1s }
            """, "m.yaml");
        var events = new List<RunEvent>
        {
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = "s" }) } },
            new()
            {
                Ev = "symbol", Rt = T0.AddSeconds(0.05), Scenario = "s",
                Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "server", Seq = 1, Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running" } },
            },
        };
        long seq = 0;
        void Sym(double sec, bool paused, string ping) => events.Add(new RunEvent
        {
            Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s",
            Symbol = new StateSymbol
            {
                Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = "ops1", Seq = ++seq, Screen = "Board",
                Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running", ["shopPaused.exists"] = paused, ["ping.text"] = ping },
            },
        });
        Sym(0.1, true, "3ms");     // 基準
        Sym(2.0, false, "3ms");    // ページの読み直し(0.2 秒だけ)
        Sym(2.2, true, "3ms");     // 元に戻る: 落ち着いた値は基準と同じなので変化ではない
        Sym(4.0, false, "3ms");    // 原因の無い変化(このあと、ほかの要素の値が 0.1 秒ごとに変わっても同じ値が続いている)
        Sym(4.1, false, "4ms");
        Sym(4.2, false, "5ms");
        Sym(4.3, false, "6ms");
        events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(8), Scenario = "s", Data = new JsonObject { ["aborted"] = false } });
        var f = Assert.Single(Judge.Run(events, model, "h").AllFindings);
        Assert.Equal("constraint", f.Kind);
        Assert.Equal(4.0, f.Offset);
    }

    [Fact]
    public void Placeholders_are_expanded_after_parsing_so_backslashes_in_double_quotes_are_kept()
    {
        // G-6: 置き換えを YAML を読む前に行っていたので、二重引用符の中の C:\WINDOWS の \W がエスケープと読まれて読めなかった
        var dir = Path.Combine(Path.GetTempPath(), "statescope-expand-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "system.yaml"), """
                schema: 1
                name: expand
                agents:
                  local: { address: "127.0.0.1:7700" }
                labels: { bugs: "${env:BUGS}" }
                terminals:
                  server:
                    agent: local
                    adapter: log
                    launch:
                      path: "${env:SystemRoot}/System32/cmd.exe"
                      args: '/c node "${defs}/app.js"'
                      env: { DATA: "${defs}/data", QUOTE: "say \"${env:BUGS}\"" }
                    log: { path: "${defs}/log.jsonl" }
                """);
            var env = new Dictionary<string, string> { ["SystemRoot"] = @"C:\WINDOWS", ["BUGS"] = @"a\b" };
            var d = DefinitionSet.Load(dir, n => env.GetValueOrDefault(n));
            var root = Path.GetFullPath(dir).Replace('\\', '/');
            var launch = d.System.Terminals["server"].Launch!;
            Assert.Equal(@"C:\WINDOWS/System32/cmd.exe", launch.Path);
            Assert.Equal($"/c node \"{root}/app.js\"", launch.Args);
            Assert.Equal($"{root}/data", launch.Env["DATA"]);
            Assert.Equal(@"say ""a\b""", launch.Env["QUOTE"]);   // 置き換えた値の中の \ や " はそのまま
            Assert.Equal($"{root}/log.jsonl", d.System.Terminals["server"].Log!.Path);
            Assert.Equal(@"a\b", d.System.Labels["bugs"]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static readonly string ThenExpectModel = """
        schema: 1
        terminals:
          ops1:
            states:
              Dashboard: { screen: Dashboard }
              Detail:    { screen: Detail }
          target:
            events:
              down: { log: { pattern: '^(?<svc>\S+) state down$' } }
        constraints:
          - name: down shows on ops1 whatever screen it has open
            when: { terminal: target, event: down }
            then: { terminal: ops1, expect: { shopDown.exists: true }, within: 3s }
        """;

    private static List<RunEvent> ThenExpectRecord(params (double Sec, string Screen, bool Down)[] ops)
    {
        var events = new List<RunEvent>
        {
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = "s" }) } },
            new()
            {
                Ev = "symbol", Rt = T0.AddSeconds(0.05), Scenario = "s",
                Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "target", Seq = 1, Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running" } },
            },
            new() { Ev = "log", Rt = T0.AddSeconds(1.0), Scenario = "s", Terminal = "target", Level = "info", Message = "web-shop state down" },
        };
        long seq = 0;
        foreach (var (sec, screen, down) in ops)
            events.Add(new RunEvent
            {
                Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s",
                Symbol = new StateSymbol
                {
                    Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = "ops1", Seq = ++seq, Screen = screen,
                    Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running", ["shopDown.exists"] = down },
                },
            });
        events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(8), Scenario = "s", Data = new JsonObject { ["aborted"] = false } });
        return events;
    }

    [Fact]
    public void Then_expect_is_checked_on_any_screen()
    {
        // G-3: 相手がどの画面(状態)を開いていても、値の条件で見る。詳細の画面にいる間に異常の印が出れば満たす
        var model = Yaml.Parse<ModelDef>(ThenExpectModel, "m.yaml");
        var ok = Judge.Run(ThenExpectRecord((0.1, "Dashboard", false), (0.5, "Detail", false), (2.0, "Detail", true)), model, "h");
        Assert.Empty(ok.AllFindings);
        var late = Judge.Run(ThenExpectRecord((0.1, "Dashboard", false), (0.5, "Detail", false), (5.0, "Detail", true)), model, "h");
        var f = Assert.Single(late.AllFindings);
        Assert.Equal("constraint", f.Kind);
        Assert.Contains("did not reach shopDown.exists = true within 3s", f.Message);
    }

    [Fact]
    public void Then_expect_is_validated_and_sent_to_the_agent()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Constraints.Add(new ConstraintDef
        {
            Name = "c5",
            When = new ConstraintWhen { Terminal = "admin", Changes = "lblFoo.text" },
            Then = new ConstraintThen { Terminal = "display", Within = "2s", Expect = new() { ["lblBar.text"] = new ExpectValue { Pattern = "^A" } } },
        });
        Assert.Empty(d.Validate());
        Assert.Contains("lblBar.text", d.WatchKeys("display"));
        d.Model.Constraints.Add(new ConstraintDef
        {
            Name = "c6",
            When = new ConstraintWhen { Terminal = "admin", Changes = "lblFoo.text" },
            Then = new ConstraintThen { Terminal = "server", Event = "called", Within = "2s", Expect = new() { ["x.text"] = new ExpectValue { Pattern = "(" } } },
        });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("'c6' then: write expect or event, not both"));
        Assert.Contains(errors, e => e.Contains("'c6' then.expect"));
    }
}
