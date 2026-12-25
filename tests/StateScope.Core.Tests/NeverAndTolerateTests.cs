using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.65A [仮案-98]: 端末をまたぐ禁止(never)。1.66A [仮案-99]: 起きてよい異常(tolerate)。架空の記録で確かめる。</summary>
public class NeverAndTolerateTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 5, 21, 0, 0, TimeSpan.FromHours(9));

    const string ModelYaml = """
        schema: 1
        terminals:
          reception:
            states:
              Editing: { screen: Main, expect: { lblState.text: 入力中 } }
              Done: { screen: Main, expect: { lblState.text: 受付済み } }
          db: { states: {} }
          server:
            states: {}
            forbidden: [ { log: { level: Error }, name: error log } ]
            events: { rollback: { log: { pattern: '^rollback (?<num>A\d+)$' } } }
        never:
          - { name: 受付済みなのに登録が無い, when: { reception.lblState.text: 受付済み, db.tickets.count: 0 } }
          - { name: 受付済みの間に巻き戻し, states: { reception: Done }, event: server.rollback }
          - { name: サーバーが止まったまま入力, states: { reception: Editing }, when: { server.process.state: exited }, for: 1s }
          - { name: ふだんは見ない, when: { db.tickets.count: { min: 100 } }, off: true }
        """;

    sealed class Rec
    {
        public readonly List<RunEvent> Events = [];
        readonly Dictionary<string, long> _seq = [];
        public Rec(string scenarioYaml = "steps: []")
        {
            var def = Yaml.Parse<ScenarioDef>("schema: 1\nscenario: s1\n" + scenarioYaml, "s1.yaml");
            Def = def;
            Add(0, new RunEvent { Rt = T0, Ev = "run.start", Data = new JsonObject { ["runId"] = "r1" } });
            Add(0, new RunEvent { Rt = T0, Ev = "scenario.start", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
        }
        public ScenarioDef Def { get; }
        public Rec Add(double sec, RunEvent e) { Events.Add(e with { Rt = T0.AddSeconds(sec), Scenario = "s1" }); return this; }
        Rec Sym(double sec, string term, string? screen, string process, params (string K, JsonNode? V)[] values)
        {
            var d = values.ToDictionary(v => v.K, v => v.V); d["process.state"] = process;
            return Add(sec, new RunEvent { Rt = T0, Ev = "symbol", Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = _seq[term] = _seq.GetValueOrDefault(term) + 1, Screen = screen, Values = d } });
        }
        public Rec Reception(double sec, string state, string process = "running") => Sym(sec, "reception", "Main", process, ("lblState.text", state));
        public Rec Db(double sec, int count, string process = "running") => Sym(sec, "db", null, process, ("tickets.count", count));
        public Rec Server(double sec, string process) => Sym(sec, "server", null, process);
        public Rec Log(double sec, string message, string level = "Information") => Add(sec, new RunEvent { Rt = T0, Ev = "log", Terminal = "server", Level = level, Message = message });
        public Rec Step(double sec, int i) => Add(sec, new RunEvent { Rt = T0, Ev = "step.start", Step = i, Data = new JsonObject { ["def"] = RecordJson.ToObject(Def.Steps[i - 1]) } });
        public RunJudgement End(double sec)
        {
            var model = Yaml.Parse<ModelDef>(ModelYaml, "m.yaml");
            // 途中の判定で出た指摘は、最後の判定にも必ず出る(1.7A の約束)
            var early = new HashSet<string>();
            for (double t = 0.25; t < sec; t += 0.25)
                early.UnionWith(Judge.Interim(Events.Where(e => e.Rt <= T0.AddSeconds(t)).ToList(), model, "h", T0.AddSeconds(t)).AllFindings.Select(Judge.FindingKey));
            Add(sec, new RunEvent { Rt = T0, Ev = "scenario.end", Data = new JsonObject { ["aborted"] = false } });
            var j = Judge.Run(Events, model, "h");
            var last = j.AllFindings.Concat(j.AllTolerated.Select(x => x.Finding)).Select(Judge.FindingKey).ToHashSet();
            Assert.Empty(early.Except(last));
            return j;
        }
    }

    static List<string> Never(RunJudgement j) => [.. j.AllFindings.Where(f => f.Detail?["never"] is not null).Select(f => $"{f.Detail!["never"]}@{f.Offset:0.0}")];

    [Fact]
    public void Values_of_two_terminals_together_are_a_failure_with_both_values()
    {
        var j = new Rec().Reception(0, "入力中").Db(0, 0).Reception(2, "受付済み").Db(4, 1).End(6);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal(("forbidden", 2.0, Verdict.Fail), (f.Kind, f.Offset, j.Verdict));
        Assert.Equal("never '受付済みなのに登録が無い': reception.lblState.text=\"受付済み\", db.tickets.count=0 for 2.0s", f.Message);
    }

    [Fact]
    public void Short_overlaps_blinks_and_inactive_terminals_are_not_counted()
    {
        Assert.Empty(new Rec().Reception(0, "入力中").Db(0, 0).Reception(2, "受付済み").Db(2.4, 1).End(5).AllFindings);     // 届くずれ(既定 500ms 未満)
        Assert.Empty(new Rec().Reception(0, "受付済み").Db(0, 0, "starting").Db(3, 1).End(5).AllFindings);                    // 相手がまだ動いていない
        Assert.Empty(new Rec().Reception(0, "受付済み").End(5).AllFindings);                                                  // 相手がこのシナリオに居ない
        // 一瞬の途切れ(300ms 未満)は続きとみなし 1 件。長い途切れは別の 1 件
        Assert.Equal(["受付済みなのに登録が無い@1.0"], Never(new Rec().Db(0, 0).Reception(1, "受付済み").Reception(1.4, "入力中").Reception(1.5, "受付済み").End(3)));
        Assert.Equal(["受付済みなのに登録が無い@1.0", "受付済みなのに登録が無い@4.0"], Never(new Rec().Db(0, 0).Reception(1, "受付済み").Reception(2, "入力中").Reception(4, "受付済み").End(6)));
        // 後片付けに入ってから成り立ったものは数えない
        Assert.Empty(new Rec().Db(0, 1).Reception(0, "受付済み").Add(3, new RunEvent { Rt = T0, Ev = "teardown.start" }).Db(3.1, 0).End(6).AllFindings);
    }

    [Fact]
    public void An_event_is_forbidden_only_while_the_conditions_hold()
    {
        var j = new Rec().Reception(0, "入力中").Db(0, 1).Log(1, "rollback A1").Reception(2, "受付済み").Log(3, "rollback A2").End(5);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("never '受付済みの間に巻き戻し': event server.rollback (num=A2) while reception in Done", f.Message);
    }

    [Fact]
    public void A_stopped_terminal_can_be_a_condition_but_a_deliberate_kill_is_not()
    {
        Rec R() => new Rec().Reception(0, "入力中").Db(0, 1).Server(0, "running");
        Assert.Equal(["サーバーが止まったまま入力@1.0"], Never(R().Server(1, "exited").End(4)));
        var killed = R().Add(0.9, new RunEvent { Rt = T0, Ev = "fault", Terminal = "server", Ok = true, Op = "kill" }).Server(1, "exited").Add(3, new RunEvent { Rt = T0, Ev = "launch", Terminal = "server", Ok = true }).Server(3.1, "running");
        Assert.Empty(Never(killed.End(6)));
        // 起動し直したのに 1 秒の余裕の後も止まっている: 余裕の終わりから数える(記号が来なくても)
        var dead = R().Add(0.9, new RunEvent { Rt = T0, Ev = "fault", Terminal = "server", Ok = true, Op = "kill" }).Server(1, "exited").Add(3, new RunEvent { Rt = T0, Ev = "launch", Terminal = "server", Ok = true });
        Assert.Equal(["サーバーが止まったまま入力@4.0"], Never(dead.End(6)));
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("on", "", true)]
    [InlineData("on", "off", false)]
    [InlineData("", "on", true)]
    public void Rules_are_switched_by_the_scenario_and_the_step(string setup, string step, bool expected)
    {
        var yaml = $"setup: {{ never: {{ {(setup == "" ? "" : "ふだんは見ない: " + setup)} }} }}\nsteps:\n  - {{ wait: 1s{(step == "" ? "" : $", never: {{ ふだんは見ない: {step} }}")} }}\n";
        Assert.Equal(expected ? 1 : 0, new Rec(yaml).Db(0, 1).Step(1, 1).Db(2, 100).End(4).AllFindings.Count());
    }

    [Fact]
    public void Tolerated_findings_are_kept_apart_with_the_reason_and_do_not_fail_the_scenario()
    {
        const string Tol = "tolerate:\n  - { reason: 再試行の行(BUG-7), kind: forbidden, terminal: server, contains: retrying, max: 2 }\n";
        var j = new Rec(Tol + "steps: []").Log(1, "retrying (1)", "Error").Log(2, "retrying (2)", "Error").End(4);
        Assert.Equal(Verdict.Pass, j.Verdict);
        Assert.Empty(j.AllFindings);
        Assert.Equal(["再試行の行(BUG-7)", "再試行の行(BUG-7)"], j.AllTolerated.Select(t => t.Reason));
        // 回数を超えた分・文の違うもの・端末の違うものは指摘のまま
        j = new Rec(Tol + "steps: []").Log(1, "retrying (1)", "Error").Log(2, "retrying (2)", "Error").Log(3, "retrying (3)", "Error").Log(3.5, "disk full", "Error").End(5);
        Assert.Equal(Verdict.Fail, j.Verdict);
        Assert.Equal([3.0, 3.5], j.AllFindings.Select(f => f.Offset));
        Assert.Equal(2, j.AllTolerated.Count());
        Assert.Contains("\"tolerated\"", RecordJson.ToObject(j).ToJsonString());
        Assert.DoesNotContain("\"tolerated\"", RecordJson.ToObject(new Rec().End(1)).ToJsonString());   // 無ければ記録の形は前と同じ
    }

    [Fact]
    public void A_step_tolerates_only_during_that_step()
    {
        const string S = "steps:\n  - { wait: 1s, tolerate: [ { reason: 切断の行, kind: forbidden, pattern: '^server: forbidden log .*disconnected' } ] }\n  - { wait: 1s }\n";
        var j = new Rec(S).Step(1, 1).Log(1.5, "disconnected", "Error").Step(2, 2).Log(2.5, "disconnected", "Error").End(4);
        Assert.Equal(2.5, Assert.Single(j.AllFindings).Offset);
        Assert.Equal(1.5, Assert.Single(j.AllTolerated).Finding.Offset);
    }

    static List<string> Validate(string model, string scenario)
    {
        var dir = Directory.CreateTempSubdirectory("statescope-never-").FullName;
        try
        {
            foreach (var d in new[] { "scenarios", "model", "secrets" }) Directory.CreateDirectory(Path.Combine(dir, d));
            File.WriteAllText(Path.Combine(dir, "secrets", "agent.token"), "test-token-not-secret");
            File.WriteAllText(Path.Combine(dir, "system.yaml"), "schema: 1\nname: n\nagents: { a: { address: 'localhost:1' } }\nterminals:\n  db: { agent: a, adapter: http, http: { url: 'http://x/', values: { tickets.count: { count: true } } } }\n  server: { agent: a, adapter: log, log: { path: a.log } }\n");
            File.WriteAllText(Path.Combine(dir, "model", "m.yaml"), "schema: 1\nterminals: { db: { states: {} }, server: { states: {}, events: { e: { log: { pattern: x } } } } }\n" + model);
            File.WriteAllText(Path.Combine(dir, "scenarios", "s.yaml"), "schema: 1\n" + scenario);
            var set = DefinitionSet.Load(dir);
            if (model.Contains("ok:")) Assert.Contains("orders.count", set.WatchKeys("db"));   // エージェントが条件の値を読む
            return set.Validate();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Validation_refuses_rules_that_cannot_work_and_tolerances_that_hide_too_much()
    {
        Assert.Empty(Validate("never: [ { name: 'ok:', when: { db.orders.count: 0, server.process.state: running }, event: server.e } ]\n",
            "setup: { never: { 'ok:': off } }\nsteps:\n  - { wait: 1s, continueOnFailure: true, never: { 'ok:': on }, tolerate: [ { reason: r, kind: unreached, contains: x } ] }\n"));
        var e = Validate("""
            never:
              - { name: a }
              - { name: a, when: { db.count: 1, nope.x.y: 1 }, states: { db: Gone } }
              - { name: b, event: server.none, for: 1s }
              - { when: { db.t.count: 1 }, for: soon }
            """, """
            setup: { never: { zzz: maybe } }
            tolerate:
              - { kind: forbidden, contains: x }
              - { reason: r, kind: forbidden }
              - { reason: r, kind: agent-lost, contains: x }
              - { reason: r, kind: unreached, contains: x, terminal: nope, max: 0 }
            steps:
              - { wait: 1s, tolerate: [ { reason: r, kind: check-failed, pattern: '(' } ] }
            """);
        foreach (var x in new[] { "'a': write when, states or event", "'a': two rules have this name", "'db.count' must be terminal.element.attribute", "unknown terminal 'nope'", "for cannot be used with event", "never needs a name", "invalid duration 'soon'",
            "no never rule 'zzz'", "write on or off (was 'maybe')", "tolerate[1]: write a reason", "tolerate[2]: write contains or pattern", "kind 'agent-lost' cannot be tolerated", "tolerate[4]: unreached can be tolerated only on a step with continueOnFailure",
            "tolerate[4]: unknown terminal 'nope'", "max must be positive", "check-failed can be tolerated only on a step", "invalid regex" })
            Assert.True(e.Any(m => m.Contains(x, StringComparison.Ordinal)), $"missing: {x}\n{string.Join("\n", e)}");
        Assert.Contains(e, m => m.Contains("db", StringComparison.Ordinal) && m.Contains("Gone", StringComparison.Ordinal));
        Assert.Contains(e, m => m.Contains("none", StringComparison.Ordinal) && m.Contains("event", StringComparison.Ordinal));
    }

    [Fact]
    public void A_run_with_a_tolerated_check_passes_and_says_so_everywhere()
    {
        var dir = Directory.CreateTempSubdirectory("statescope-tol-").FullName;
        try
        {
            foreach (var d in new[] { "scenarios", "model", "secrets" }) Directory.CreateDirectory(Path.Combine(dir, d));
            File.WriteAllText(Path.Combine(dir, "secrets", "agent.token"), "test-token-not-secret");
            File.WriteAllText(Path.Combine(dir, "system.yaml"), "schema: 1\nname: n\nagents: {}\nterminals: {}\ncommands: { no: { run: 'exit 1' }, yes: { run: 'exit 0' } }\n");
            File.WriteAllText(Path.Combine(dir, "model", "m.yaml"), "schema: 1\n");
            const string T = "tolerate: [ { reason: 既知(BUG-9), kind: check-failed, contains: check no } ]";
            File.WriteAllText(Path.Combine(dir, "scenarios", "a.yaml"), $"schema: 1\nsteps:\n  - {{ check: {{ command: no }}, continueOnFailure: true, {T} }}\n  - check: {{ command: yes }}\n");
            var o = new StringWriter();
            Assert.True(Cli.Run(["run", dir, "--out", Path.Combine(dir, "runs"), "--junit", Path.Combine(dir, "j.xml")], o, o) == Cli.ExitOk, o.ToString());
            var run = Directory.GetDirectories(Path.Combine(dir, "runs")).Single();
            Assert.Contains("~ tolerated [check-failed]", o.ToString());
            foreach (var f in new[] { Path.Combine(run, "report.html"), Path.Combine(run, "summary.md"), Path.Combine(dir, "j.xml") })
                Assert.True(System.Net.WebUtility.HtmlDecode(File.ReadAllText(f)) is var t && t.Contains("既知(BUG-9)", StringComparison.Ordinal) && t.Contains("tolerated", StringComparison.Ordinal), f);
        }
        finally { Directory.Delete(dir, true); }
    }
}
