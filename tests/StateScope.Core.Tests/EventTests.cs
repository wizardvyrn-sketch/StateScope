using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>1.5A: 出来事(ログの行・プローブの申告)と、出来事・値の変化をきっかけにする制約(架空の記録)。</summary>
public class EventTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 21, 0, 0, TimeSpan.FromHours(9));

    private const string ModelYaml = """
        schema: 1
        terminals:
          display:
            states:
              Board: { screen: Board }
          admin:
            states:
              Ready: { screen: Admin }
          reception:
            states:
              Home: { screen: Home }
            events:
              issued: { probe: ticket.issued }
              retried: { probe: send.retry }
            forbidden:
              - { event: retried, name: send retried }
          server:
            events:
              registered: { log: { pattern: 'registered (?<num>A\d+)' } }
              canceled:   { log: { level: Information, pattern: 'canceled (?<num>A\d+)' } }
              called:     { log: { pattern: '^called (?<num>A\d+)' } }
        constraints:
          - name: canceled number leaves the display
            when: { terminal: server, event: canceled }
            then: { terminal: display, within: 2s }
            data: { value: event.num, notIn: display.lstWaiting.items }
          - name: called number shows on the display
            when: { terminal: admin, changes: lblLastNumber.text }
            then: { terminal: display, within: 2s }
            data: { value: admin.lblLastNumber.text, equalTo: display.lblCalling.text }
          - name: issued number is registered on the server
            when: { terminal: reception, event: issued }
            then: { terminal: server, event: registered, within: 2s }
            data: { value: event.number, equalTo: event.num }
        """;

    private sealed class Rec
    {
        public readonly List<RunEvent> Events = new();
        private readonly Dictionary<string, long> _seq = new();

        public Rec()
        {
            var def = new ScenarioDef { Schema = 1, Scenario = "s1" };
            Events.Add(new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } });
            Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
        }

        public Rec Sym(double sec, string term, string? screen, params (string K, JsonNode? V)[] values)
        {
            _seq[term] = _seq.GetValueOrDefault(term) + 1;
            var dict = values.ToDictionary(v => v.K, v => v.V);
            dict.TryAdd("process.state", "running");
            Events.Add(new RunEvent
            {
                Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
                Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = _seq[term], Screen = screen, Values = dict },
            });
            return this;
        }

        /// <param name="src">ログに書かれた時刻(ホストの時刻に直したもの、data.at)。届いた時刻 sec より前。</param>
        public Rec Log(double sec, string message, string level = "Information", double? src = null)
        {
            var data = src is null ? null : new JsonObject { ["at"] = T0.AddSeconds(src.Value) };
            Events.Add(new RunEvent { Ev = "log", Rt = T0.AddSeconds(sec), Scenario = "s1", Terminal = "server", Level = level, Message = message, Data = data });
            return this;
        }

        public Rec Probe(double sec, string term, string name, JsonObject? data = null)
        {
            Events.Add(new RunEvent { Ev = "probe.event", Rt = T0.AddSeconds(sec), Scenario = "s1", Terminal = term, Message = name, Data = new JsonObject { ["data"] = data } });
            return this;
        }

        public RunJudgement End(double sec, string yaml = ModelYaml)
        {
            Events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } });
            return Judge.Run(Events, Yaml.Parse<ModelDef>(yaml, "model.yaml"), "h");
        }
    }

    private static (string, JsonNode?) Waiting(params string[] items) => ("lstWaiting.items", new JsonArray(items.Select(i => (JsonNode?)i).ToArray()));

    private static Rec Running() => new Rec()
        .Sym(0.1, "server", null)
        .Sym(0.2, "display", "Board", Waiting("A0001", "A0002"), ("lblCalling.text", ""))
        .Sym(0.3, "admin", "Admin", ("lblLastNumber.text", ""))
        .Sym(0.4, "reception", "Home");

    [Fact]
    public void Log_event_triggers_a_constraint_even_when_no_screen_was_operated()
    {
        // 取消は API から(管理画面は何も変わらない)。表示から消えたので合格
        var ok = Running().Log(3.0, "canceled A0002").Sym(3.5, "display", "Board", Waiting("A0001"), ("lblCalling.text", "")).End(8.0);
        Assert.Equal(Verdict.Pass, ok.Verdict);

        // 表示に残ったまま(cancel-no-notify)→ 不合格。捕まえた番号がメッセージに出る
        var ng = Running().Log(3.0, "canceled A0002").End(8.0);
        var f = Assert.Single(ng.AllFindings);
        Assert.Equal("constraint", f.Kind);
        Assert.Contains("event server.canceled (num=A0002)", f.Message);
    }

    [Fact]
    public void Screen_that_changed_just_before_the_log_arrived_counts()
    {
        // 続けて2回呼ぶ。表示は A0001 → A0002 と変わり、ログの行は両方ともその後に届く(ログは遅れて読まれる、[仮案-36])
        const string yaml = ModelYaml + """

              - name: called number shows
                when: { terminal: server, event: called }
                then: { terminal: display, within: 2s }
                data: { value: event.num, equalTo: display.lblCalling.text }
            """;
        string Model(string lag) => yaml.Replace("constraints:", $"settings: {{ eventLag: {lag} }}\nconstraints:");
        Rec R() => Running()
            .Sym(3.83, "display", "Board", Waiting("A0002"), ("lblCalling.text", "A0001"))
            .Sym(3.87, "display", "Board", Waiting(), ("lblCalling.text", "A0002"))
            .Log(3.90, "called A0001", src: 3.80).Log(3.90, "called A0002", src: 3.82);

        Assert.Equal(Verdict.Pass, R().End(8.0, Model("500ms")).Verdict);
        Assert.Equal(Verdict.Fail, R().End(8.0, Model("0ms")).Verdict); // さかのぼらなければ、1回目の表示を見逃す
    }

    [Fact]
    public void Lookback_uses_the_logged_time_not_a_fixed_lag()
    {
        // 登録の 0.4 秒後に取消(1.6A の評価で起きた)。一律に 0.5 秒さかのぼると「登録の前の表示」(番号が無い)に当たって見逃した。
        // ログに書かれた時刻(取消の時点)から見るので、表示に残ったままなら違反
        var j = new Rec()
            .Sym(0.1, "server", null)
            .Sym(0.2, "display", "Board", Waiting("A0001"), ("lblCalling.text", ""))
            .Sym(2.84, "display", "Board", Waiting("A0001", "A0002"), ("lblCalling.text", ""))
            .Log(3.25, "canceled A0002", src: 3.15)
            .End(8.0);
        Assert.Equal("constraint", Assert.Single(j.AllFindings).Kind);
    }

    [Fact]
    public void Log_lines_that_do_not_match_the_pattern_or_level_are_not_events()
    {
        var j = Running().Log(3.0, "canceled A0002", level: "Debug").Log(3.1, "cancel requested A0002").End(8.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Value_change_triggers_every_time_even_in_the_same_state()
    {
        // 続けて2回呼ぶ。状態は変わらない(enters では2回目を見ない、[仮案-22])。2回目が表示に出ない
        var j = Running()
            .Sym(2.0, "admin", "Admin", ("lblLastNumber.text", "A0001"))
            .Sym(2.5, "display", "Board", Waiting("A0002"), ("lblCalling.text", "A0001"))
            .Sym(4.0, "admin", "Admin", ("lblLastNumber.text", "A0002"))
            .End(9.0);

        var f = Assert.Single(j.AllFindings);
        Assert.Contains("admin.lblLastNumber.text changed to \"A0002\"", f.Message);
        Assert.Equal("A0002", f.Detail?["value"]?.GetValue<string>());
    }

    [Fact]
    public void Value_appearing_at_launch_is_not_a_change()
    {
        var j = new Rec()
            .Sym(0.2, "display", "Board", Waiting(), ("lblCalling.text", ""))
            .Sym(0.5, "admin", "Admin", ("lblLastNumber.text", "A0009")) // 起動したときから出ている値
            .End(5.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Event_on_the_then_side_may_arrive_just_before_the_trigger()
    {
        // サーバーのログが受付端末のプローブより先に届く(順序は決まらない、[仮案-35])
        var data = new JsonObject { ["number"] = "A0003" };
        var ok = Running().Log(2.0, "registered A0003").Probe(2.4, "reception", "ticket.issued", data).End(8.0);
        Assert.Equal(Verdict.Pass, ok.Verdict);

        // 番号が違う → 不合格
        var ng = Running().Log(2.0, "registered A0004").Probe(2.4, "reception", "ticket.issued", data.DeepClone().AsObject()).End(8.0);
        var f = Assert.Single(ng.AllFindings);
        Assert.Contains("did not report event registered", f.Message);
    }

    [Fact]
    public void Forbidden_event_is_a_finding_with_its_fields()
    {
        var j = Running().Probe(3.0, "reception", "send.retry", new JsonObject { ["attempt"] = 2 }).End(6.0);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("forbidden", f.Kind);
        Assert.Contains("send retried", f.Message);
        Assert.Contains("attempt=2", f.Message);
    }

    [Fact]
    public void Undeclared_probe_events_are_ignored()
    {
        var j = Running().Probe(3.0, "reception", "something.else").End(6.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Event_constraint_is_not_applied_when_the_then_terminal_is_not_running()
    {
        var j = new Rec().Sym(0.1, "server", null).Log(2.0, "canceled A0002").End(6.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Contains_compares_part_of_the_text()
    {
        const string yaml = """
            schema: 1
            terminals:
              a: { states: { S: { screen: A } } }
              b: { states: { T: { screen: B } } }
            constraints:
              - name: title shows
                when: { terminal: a, enters: S }
                then: { terminal: b, within: 2s }
                data: { value: a.title.text, contains: b.first.text }
            """;
        var ok = new Rec().Sym(0.1, "b", "B", ("first.text", "#1 Fix login")).Sym(0.5, "a", "A", ("title.text", "Fix login")).End(4.0, yaml);
        Assert.Equal(Verdict.Pass, ok.Verdict);
        var ng = new Rec().Sym(0.1, "b", "B", ("first.text", "#1 Other")).Sym(0.5, "a", "A", ("title.text", "Fix login")).End(4.0, yaml);
        Assert.Equal(Verdict.Fail, ng.Verdict);
    }

    [Fact]
    public void Event_definitions_and_references_are_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Terminals["server"].Events["bad"] = new EventDef { Log = new LogMatchDef { Pattern = "canceled (?<num>A\\d+)" }, Probe = "x" };
        d.Model.Constraints.Add(new ConstraintDef
        {
            Name = "c1",
            When = new ConstraintWhen { Terminal = "server", Event = "nope" },
            Then = new ConstraintThen { Terminal = "display", Within = "2s" },
            Data = new ConstraintData { Value = "server.x.y", NotIn = "display.lstWaiting.items" },
        });
        d.Model.Constraints.Add(new ConstraintDef
        {
            Name = "c2",
            When = new ConstraintWhen { Terminal = "admin", Enters = "Called", Changes = "lblLastNumber.text" },
            Then = new ConstraintThen { Terminal = "display", Within = "2s" },
        });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("events.bad: write exactly one of log or probe"));
        Assert.Contains(errors, e => e.Contains("unknown event 'server.nope'"));
        Assert.Contains(errors, e => e.Contains("must be event.<field>"));
        Assert.Contains(errors, e => e.Contains("'c2' when: write exactly one of enters, changes, event"));
        Assert.Contains(errors, e => e.Contains("'c2' then: write reaches, event, expect or data"));
    }

    [Fact]
    public void Probe_event_names_and_changed_keys_are_sent_to_the_agent()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Terminals["reception"].Events["issued"] = new EventDef { Probe = "ticket.issued" };
        d.Model.Constraints.Add(new ConstraintDef
        {
            Name = "c3",
            When = new ConstraintWhen { Terminal = "admin", Changes = "lblFoo.text" },
            Then = new ConstraintThen { Terminal = "display", Reaches = "Listing", Within = "2s" },
        });
        Assert.Contains("ticket.issued", d.ProbeEvents("reception"));
        Assert.Contains("lblFoo.text", d.WatchKeys("admin"));
    }

    [Fact]
    public void Constraint_data_contains_target_is_sent_to_the_agent()
    {
        // 1.8B: data の contains の参照先を読ませていなかった(Uptime Kuma のサンプルで、値が来ないまま違反になって発覚)
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Constraints.Add(new ConstraintDef
        {
            Name = "c4",
            When = new ConstraintWhen { Terminal = "admin", Changes = "lblFoo.text" },
            Then = new ConstraintThen { Terminal = "display", Within = "2s" },
            Data = new ConstraintData { Value = "admin.lblFoo.text", Contains = "display.lblAllText.text" },
        });
        Assert.Empty(d.Validate());
        Assert.Contains("lblAllText.text", d.WatchKeys("display"));
    }

    [Fact]
    public void Operated_elements_are_sent_to_the_agent_as_targets()
    {
        // 1.42A(N-2): シナリオの do(parallel の中も)とモデルの探索の操作の要素。読む要素ではない
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var keys = d.ActionKeys("reception2");
        Assert.Contains("btnSubmit", keys);  // concurrent-register の do: { click: btnSubmit }
        Assert.Contains("txtName", keys);    // do: { type: { txtName: ... } }
        Assert.Contains("btnNew", keys);
        Assert.DoesNotContain("btnSubmit.enabled", keys);
        d.Scenarios.Add(new ScenarioDef
        {
            Scenario = "par",
            Steps = [new StepDef { Parallel = [new StepDef { On = "display", Do = new ActionDef { Click = "btnInParallel" } }] }],
        });
        Assert.Contains("btnInParallel", d.ActionKeys("display"));
        Assert.DoesNotContain("btnInParallel", d.ActionKeys("reception2"));
    }
}
