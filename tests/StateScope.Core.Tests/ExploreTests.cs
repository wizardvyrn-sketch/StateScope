using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Exploring;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>1.8A: 自動の探索(操作の選び方、種による再現)、故障の注入の判定、同時の操作、網羅(架空の状態と記録)。</summary>
public class ExploreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 22, 0, 0, TimeSpan.FromHours(9));

    private static DefinitionSet Sample() => DefinitionSet.Load(CliTests.SampleDefs());

    private static TermState State(string? screen, params (string K, JsonNode? V)[] values)
    {
        var s = new TermState();
        var dict = values.ToDictionary(v => v.K, v => v.V);
        dict["process.state"] = "running";
        s.Apply(new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "t", Seq = 1, Screen = screen, Values = dict });
        return s;
    }

    private static JsonArray Items(params string[] items) => new(items.Select(i => (JsonNode?)i).ToArray());

    /// <summary>受付は Home、管理画面は Ready(待ちの番号つき)。</summary>
    private static Dictionary<string, TermState> Live(params string[] waiting) => new()
    {
        ["reception"] = State("Home", ("btnNew.enabled", true)),
        ["admin"] = State("Admin", ("lblLastAction.text", ""), ("lstWaiting.items", Items(waiting))),
    };

    private static ExploreDef Def(double faultRate = 0, double parallel = 0, params ActionDef[] faults) =>
        new() { Terminals = ["reception", "admin"], FaultRate = faultRate, Parallel = parallel, Faults = faults.ToList() };

    private static List<string> Notes(Explorer e, Func<Dictionary<string, TermState>> live, int n) =>
        Enumerable.Range(0, n).Select(_ => e.Next(live())!.Step.Note!).ToList();

    [Fact]
    public void Same_seed_and_states_give_the_same_steps()
    {
        var m = Sample().Model;
        var a = Notes(new Explorer(m, Def(), 42), () => Live("A0001", "A0002"), 20);
        var b = Notes(new Explorer(m, Def(), 42), () => Live("A0001", "A0002"), 20);
        var c = Notes(new Explorer(m, Def(), 43), () => Live("A0001", "A0002"), 20);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Only_actions_of_the_current_states_are_chosen_and_values_are_written_into_the_step()
    {
        var m = Sample().Model;
        var e = new Explorer(m, Def(), 1);
        for (int i = 0; i < 30; i++)
        {
            var step = e.Next(Live("A0007"))!.Step;
            Assert.True(step.On is "reception" or "admin");
            if (step.On == "reception") Assert.Equal("btnNew", step.Do!.Click); // Home の操作は new だけ
            Assert.Equal(step.On == "reception" ? "Home" : "Ready", step.OnlyIn); // 選んだときの状態(流し直しでその状態でなければ飛ばす)
            if (step.Do!.Type is { } t) Assert.Equal("A0007", t["txtCancelNumber"]); // from: 今の待ちの番号から
        }
        // 待ちが空なら、取消(from の値が無い)は選べない
        var e2 = new Explorer(m, Def(), 1);
        for (int i = 0; i < 30; i++) Assert.Null(e2.Next(Live())!.Step.Do!.Type);
        // 動いている端末も当てはまる状態も無ければ行き止まり
        Assert.Null(new Explorer(m, Def(), 1).Next(new Dictionary<string, TermState> { ["reception"] = State("Unknown") }));
    }

    [Fact]
    public void Actions_not_chosen_yet_are_preferred()
    {
        var m = Sample().Model;
        var e = new Explorer(m, Def(), 5);
        Notes(e, () => Live("A0001"), 30);
        // 選べる操作は 3 つ(受付の new、管理画面の call next と cancel)。重みが 1 / (1 + 選んだ回数) なので偏らない
        Assert.Equal(3, e.Used.Count);
        Assert.All(e.Used.Values, n => Assert.InRange(n, 6, 14));
    }

    [Fact]
    public void Faults_and_parallel_steps_are_generated()
    {
        var m = Sample().Model;
        var f = new Explorer(m, Def(faultRate: 1, parallel: 0, new ActionDef { Restart = "server" }), 1).Next(Live())!;
        Assert.Equal("server", f.Step.Do!.Restart);
        Assert.Equal(["fault:restart server"], f.Keys);

        var p = new Explorer(m, Def(parallel: 1), 1).Next(Live("A0001"))!;
        Assert.NotNull(p.Step.Parallel);
        Assert.Equal(2, p.Step.Parallel!.Count);
        Assert.NotEqual(p.Step.Parallel[0].On, p.Step.Parallel[1].On);
        Assert.Equal(2, p.Keys.Count);
    }

    [Fact]
    public void A_crash_during_an_injected_fault_is_not_a_finding()
    {
        var model = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              display:
                states:
                  Board: { screen: Board }
                forbidden:
                  - { process: crashed, name: crash }
            """, "m.yaml");
        var events = new List<RunEvent>
        {
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = "s" }) } },
        };
        long seq = 0;
        void Sym(double sec, string proc) => events.Add(new RunEvent
        {
            Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s",
            Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = "display", Seq = ++seq, Screen = proc == "running" ? "Board" : null, Values = new Dictionary<string, JsonNode?> { ["process.state"] = proc } },
        });
        Sym(0.1, "running");
        events.Add(new RunEvent { Ev = "fault", Rt = T0.AddSeconds(1), Scenario = "s", Terminal = "display", Op = "kill", Ok = true });
        Sym(1.1, "crashed");                                                                                     // 注入した強制終了: 指摘にしない
        events.Add(new RunEvent { Ev = "launch", Rt = T0.AddSeconds(2), Scenario = "s", Terminal = "display", Ok = true });
        Sym(2.1, "running");
        Sym(5.0, "crashed");                                                                                     // 起動し直した後に落ちた: 指摘
        events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(6), Scenario = "s", Data = new JsonObject { ["aborted"] = false } });
        var f = Assert.Single(Judge.Run(events, model, "h").AllFindings);
        Assert.Equal("forbidden", f.Kind);
        Assert.Equal(5.0, f.Offset);
    }

    [Fact]
    public void Value_loaded_right_after_a_relaunch_is_not_a_change()
    {
        // 1.8A の試験で見つけた誤検出: 強制終了して起動し直した表示端末は「お待ちの番号」を 0.2 秒出してから、今の呼出番号を読み込む。
        // 起動の後に最初に落ち着いた値までは基準(changes のきっかけにしない)。その後の変化はきっかけ
        var model = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              display:
                states:
                  Board: { screen: Board }
              server:
                events:
                  called: { log: { pattern: '^called (?<num>A[0-9]{4})$' } }
            constraints:
              - name: calling has a cause
                when: { terminal: display, changes: lblCalling.text }
                then: { terminal: server, event: called, within: 2s }
                data: { value: display.lblCalling.text, equalTo: event.num }
            """, "m.yaml");
        var events = new List<RunEvent>
        {
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = "s" }) } },
        };
        long seq = 0;
        void Sym(double sec, string proc, string? calling) => events.Add(new RunEvent
        {
            Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s",
            Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = "display", Seq = ++seq, Screen = "Board", Values = new Dictionary<string, JsonNode?> { ["process.state"] = proc, ["lblCalling.text"] = calling } },
        });
        events.Add(new RunEvent
        {
            Ev = "symbol", Rt = T0.AddSeconds(0.05), Scenario = "s",
            Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "server", Seq = 1, Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running" } },
        });
        Sym(0.1, "running", "お待ちの番号");
        events.Add(new RunEvent { Ev = "log", Rt = T0.AddSeconds(1.0), Scenario = "s", Terminal = "server", Level = "Information", Message = "called A0001" });
        Sym(1.0, "running", "A0001");                    // 呼出による変化: 原因あり
        Sym(3.0, "crashed", null);                       // 強制終了
        Sym(3.5, "running", "お待ちの番号");             // 起動し直した直後(0.2 秒だけ)
        Sym(3.7, "running", "A0001");                    // 今の呼出番号を読み込む: 基準
        Sym(6.0, "running", "A0009");                    // その後の原因の無い変化: 違反
        events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(9), Scenario = "s", Data = new JsonObject { ["aborted"] = false } });
        var f = Assert.Single(Judge.Run(events, model, "h").AllFindings);
        Assert.Equal(6.0, f.Offset);
    }

    [Fact]
    public void Hold_of_an_action_is_written_into_the_step()
    {
        // 1.20A(G-12): 操作の後の保持。同時の操作では長い方
        var m = Sample().Model;
        foreach (var a in m.Terminals["reception"].States.Values.SelectMany(s => s.Actions)) a.Hold = "3s";
        foreach (var a in m.Terminals["admin"].States.Values.SelectMany(s => s.Actions)) a.Hold = "1500ms";

        var e = new Explorer(m, Def(), 1);
        for (int i = 0; i < 10; i++)
        {
            var step = e.Next(Live("A0001"))!.Step;
            Assert.Equal(step.On == "reception" ? "3s" : "1500ms", step.Hold);
        }
        var p = new Explorer(m, Def(parallel: 1), 1).Next(Live("A0001"))!;
        Assert.Equal("3s", p.Step.Hold);
        Assert.All(p.Step.Parallel!, sub => Assert.Null(sub.Hold));
        Assert.Equal("reception: click btnNew → hold 2s", Judge.Label(new StepDef { On = "reception", Do = new ActionDef { Click = "btnNew" }, Hold = "2s" }));
    }

    [Fact]
    public void Hold_is_validated()
    {
        var d = Sample();
        d.Scenarios.Add(new ScenarioDef
        {
            Schema = 1,
            Scenario = "holds",
            Steps =
            [
                new StepDef { On = "reception", Do = new ActionDef { Click = "btnNew" }, Hold = "2s" },  // よい
                new StepDef { Hold = "soon" },
                new StepDef { Parallel = [new StepDef { On = "reception", Do = new ActionDef { Click = "btnNew" }, Hold = "1s" }, new StepDef { Wait = "1s" }] },
                new StepDef { Hold = "1s" },                                                           // 保持だけのステップもよい
            ],
        });
        d.Model.Terminals["reception"].States["Home"].Actions[0].Hold = "later";
        var errors = d.Validate();
        Assert.Equal(3, errors.Count); // 2・3・操作の 3 件。1 と 4 は誤りにならない
        Assert.Contains(errors, e => e.Contains("step 2: hold: invalid duration 'soon'"));
        Assert.Contains(errors, e => e.Contains("step 3 parallel 1: only on, do, wait, onlyIn and note are allowed inside parallel"));
        Assert.Contains(errors, e => e.Contains("invalid duration 'later' in hold"));
    }

    [Fact]
    public void Sync_parallel_steps_are_validated()
    {
        // 1.43A(N-3): 同じ時刻に呼ぶのは、別々の端末の要素への操作 1 つずつ
        var d = Sample();
        d.Scenarios.Add(new ScenarioDef
        {
            Schema = 1,
            Scenario = "sync",
            Steps =
            [
                new StepDef { Sync = true, Parallel = [ new StepDef { On = "reception", Do = new ActionDef { Click = "btnSubmit" } },
                                                        new StepDef { On = "reception2", Do = new ActionDef { Type = new() { ["txtName"] = "x" } } } ] },   // よい
                new StepDef { Sync = true, On = "reception", Do = new ActionDef { Click = "btnNew" } },
                new StepDef { Sync = true, Parallel = [ new StepDef { On = "reception", Do = new ActionDef { Click = "btnSubmit" } },
                                                        new StepDef { On = "reception", Wait = "1s", Do = new ActionDef { Type = new() { ["txtName"] = "x" }, Click = "btnSubmit" } } ] },
                new StepDef { Sync = true, Parallel = [ new StepDef { On = "reception", Do = new ActionDef { Probe = "go" } },
                                                        new StepDef { On = "server", Do = new ActionDef { Click = "x" } } ] },
            ],
        });
        var errors = d.Validate();
        Assert.DoesNotContain(errors, e => e.Contains("step 1"));
        Assert.Contains(errors, e => e.Contains("step 2: sync needs parallel"));
        Assert.Contains(errors, e => e.Contains("step 3 parallel 2: wait and onlyIn are not allowed in a sync parallel step"));
        Assert.Contains(errors, e => e.Contains("step 3 parallel 2: terminal 'reception' appears twice"));
        Assert.Contains(errors, e => e.Contains("step 3 parallel 2: do in a sync parallel step needs exactly one element action"));
        Assert.Contains(errors, e => e.Contains("step 4 parallel 1: do in a sync parallel step needs exactly one element action"));
        Assert.Contains(errors, e => e.Contains("step 4 parallel 2: terminal 'server' cannot be operated (adapter log)"));
    }

    [Fact]
    public void Actions_are_ordered_as_documented()
    {
        var a = new ActionDef { Click = "b", Type = new() { ["t1"] = "x", ["t2"] = "y" }, Expand = "e", Collapse = "c", Select = new() { ["s"] = "i" } };
        Assert.Equal(["expand e", "type t1", "type t2", "select s", "click b", "collapse c"], a.Ordered().Select(x => $"{x.Action} {x.Key}"));
        Assert.Equal([("goto", "", (string?)"/p")], new ActionDef { Goto = "/p" }.Ordered());
        Assert.Empty(new ActionDef { Restart = "server" }.Ordered());
    }

    [Fact]
    public void Faults_parallel_steps_and_actions_are_validated()
    {
        var d = Sample();
        var s = new ScenarioDef
        {
            Schema = 1,
            Scenario = "bad",
            Steps =
            [
                new StepDef { Do = new ActionDef { Kill = "server" } },                                         // server は restart だけ許可
                new StepDef { Do = new ActionDef { Restart = "reception" } },                                   // 許可していない
                new StepDef { Parallel = [new StepDef { On = "reception", Do = new ActionDef { Click = "btnNew" }, Reach = new ReachDef { State = "Editing" } }, new StepDef { Wait = "1s" }] },
                new StepDef { On = "reception", Do = new ActionDef { Type = new() { ["txtName"] = "x" }, Click = "btnSubmit" } }, // 1.8A: type と click を一緒に書ける
                new StepDef { On = "reception", OnlyIn = "Nowhere", Do = new ActionDef { Click = "btnBack" } },
            ],
            Explore = new ExploreDef { Terminals = ["display"], FaultRate = 2 },
        };
        d.Scenarios.Add(s);
        d.Model.Terminals["reception"].States["Home"].Actions.Add(new ExploreActionDef { Type = new() { ["txtName"] = new InputDef { Values = ["a"], From = "reception.x.y" } } });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("step 1: kill is not allowed for terminal 'server'"));
        Assert.Contains(errors, e => e.Contains("step 2: restart is not allowed for terminal 'reception'"));
        Assert.Contains(errors, e => e.Contains("step 3 parallel 1: only on, do, wait, onlyIn and note are allowed inside parallel"));
        Assert.DoesNotContain(errors, e => e.Contains("step 4"));
        Assert.Contains(errors, e => e.Contains("step 5 onlyIn") && e.Contains("Nowhere"));
        Assert.Contains(errors, e => e.Contains("explore: terminals: 'display' has no actions"));
        Assert.Contains(errors, e => e.Contains("faultRate must be between 0 and 1"));
        Assert.Contains(errors, e => e.Contains("input 'txtName': write exactly one of values or from"));
        Assert.Contains("lstWaiting.items", d.WatchKeys("admin")); // from の値はエージェントに読ませる
    }

    [Fact]
    public void Coverage_counts_states_transitions_triggers_and_explore_actions()
    {
        var model = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              reception:
                states:
                  Home: { screen: Home, actions: [{ name: new, click: btnNew }] }
                  Done: { screen: Done, actions: [{ name: home, click: btnHome }] }
                  Error: { screen: Error }
              display:
                states:
                  Board: { screen: Board }
            constraints:
              - name: done shows
                when: { terminal: reception, enters: Done }
                then: { terminal: display, reaches: Board, within: 2s }
              - name: error shows
                when: { terminal: reception, enters: Error }
                then: { terminal: display, reaches: Board, within: 2s }
            """, "m.yaml");
        var events = new List<RunEvent>
        {
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = "s" }) } },
        };
        var seq = new Dictionary<string, long>();
        void Sym(double sec, string term, string screen)
        {
            seq[term] = seq.GetValueOrDefault(term) + 1;
            events.Add(new RunEvent { Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s", Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = seq[term], Screen = screen, Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running" } } });
        }
        Sym(0.1, "display", "Board");
        Sym(0.1, "reception", "Home");
        events.Add(new RunEvent { Ev = "explore.choice", Rt = T0.AddSeconds(0.5), Scenario = "s", Data = new JsonObject { ["keys"] = new JsonArray("reception.Home:new") } });
        Sym(1.0, "reception", "Done");
        Sym(2.0, "reception", "Home");
        Sym(3.0, "reception", "Done");
        events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(6), Scenario = "s", Data = new JsonObject { ["aborted"] = false } });
        var cov = Coverage.Compute(events, model, Judge.Run(events, model, "h"));
        Assert.Equal(new Dictionary<string, int> { ["Home"] = 2, ["Done"] = 2, ["Error"] = 0 }, cov.Terminals["reception"].States);
        Assert.Equal(2, cov.Terminals["reception"].Transitions["Home -> Done"]);
        Assert.Equal(1, cov.Terminals["reception"].Transitions["Done -> Home"]);
        Assert.Equal(2, cov.Constraints["done shows"]);
        Assert.Equal(0, cov.Constraints["error shows"]);
        Assert.Equal(1, cov.Actions["reception.Home:new"]);
        Assert.Equal(0, cov.Actions["reception.Done:home"]);
        Assert.Equal(["reception.Error"], cov.NotVisited);
        Assert.Equal("states 3/4, transitions 2, constraints triggered 1/2, explore actions 1/2", cov.Summary());
    }

    [Fact]
    public void Coverage_per_scenario_counts_states_transitions_triggers_and_events()
    {
        // 1.55A(V-1): 2 本を 1 回で流した記録でも、状態・遷移・制約のきっかけ・出来事をシナリオに割り当てる。
        // 途中の状態(Sending: reach で確かめないが通る)も数える。0 のものは書かない。値は数えない
        var model = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              reception:
                states:
                  Home: { screen: Home }
                  Sending: { screen: Sending }
                  Done: { screen: Done }
                events:
                  issued: { probe: ticket.issued }
              server:
                events:
                  registered: { log: { pattern: '^registered (?<num>A[0-9]{4})$' } }
                  called: { log: { pattern: '^called ' } }
              display:
                states:
                  Board: { screen: Board }
            constraints:
              - name: done shows
                when: { terminal: reception, enters: Done }
                then: { terminal: display, reaches: Board, within: 2s }
            """, "m.yaml");
        var events = new List<RunEvent>();
        var seq = new Dictionary<string, long>();
        double clock = 0;
        void Start(string id) => events.Add(new RunEvent { Ev = "scenario.start", Rt = T0.AddSeconds(clock += 1), Scenario = id, Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = id }) } });
        void End(string id) => events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(clock += 4), Scenario = id, Data = new JsonObject { ["aborted"] = false } });
        void Sym(string id, string term, string screen)
        {
            seq[term] = seq.GetValueOrDefault(term) + 1;
            var at = T0.AddSeconds(clock += 1);
            events.Add(new RunEvent { Ev = "symbol", Rt = at, Scenario = id, Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = at, Terminal = term, Seq = seq[term], Screen = screen, Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running" } } });
        }
        void Log(string id, string msg) => events.Add(new RunEvent { Ev = "log", Rt = T0.AddSeconds(clock += 0.1), Scenario = id, Terminal = "server", Level = "info", Message = msg });
        void Probe(string id, string name) => events.Add(new RunEvent { Ev = "probe.event", Rt = T0.AddSeconds(clock += 0.1), Scenario = id, Terminal = "reception", Message = name, Data = new JsonObject { ["data"] = new JsonObject { ["num"] = "A0001" } } });

        Start("register");
        Sym("register", "display", "Board");
        Sym("register", "reception", "Home");
        Sym("register", "reception", "Sending");
        Log("register", "registered A0001");
        Probe("register", "ticket.issued");
        Probe("register", "other.name");      // モデルに無いプローブの名前は数えない
        Sym("register", "reception", "Done");
        Sym("register", "reception", "Home");
        End("register");
        Log("register", "registered A0002"); // シナリオの外は数えない
        Start("call");
        Sym("call", "reception", "Home");
        Log("call", "called A0001");
        Log("call", "noise");
        End("call");

        var cov = Coverage.Compute(events, model, Judge.Run(events, model, "h"));
        Assert.Equal(["register", "call"], cov.Scenarios.Keys);
        var reg = cov.Scenarios["register"];
        Assert.Equal(new Dictionary<string, int> { ["display.Board"] = 1, ["reception.Done"] = 1, ["reception.Home"] = 2, ["reception.Sending"] = 1 }, reg.States);
        Assert.Equal(new Dictionary<string, int> { ["reception: Done -> Home"] = 1, ["reception: Home -> Sending"] = 1, ["reception: Sending -> Done"] = 1 }, reg.Transitions);
        Assert.Equal(new Dictionary<string, int> { ["done shows"] = 1 }, reg.Constraints);
        Assert.Equal(new Dictionary<string, int> { ["reception.issued"] = 1, ["server.registered"] = 1 }, reg.Events);
        var call = cov.Scenarios["call"];
        Assert.Equal(new Dictionary<string, int> { ["reception.Home"] = 1 }, call.States);  // 持ち越した display.Board は入り直していないので数えない
        Assert.Empty(call.Transitions);
        Assert.Empty(call.Constraints);
        Assert.Equal(new Dictionary<string, int> { ["server.called"] = 1 }, call.Events);
        // 実行全体の数は今までどおり(シナリオ別の和と合う)
        Assert.Equal(3, cov.Terminals["reception"].States["Home"]);
        Assert.Equal(1, cov.Constraints["done shows"]);

        // 同じ ID が記録に 2 回出れば足す(並びも同じ記録なら同じ)
        var twice = events.Concat(events.Select(e => e with { Rt = e.Rt.AddMinutes(1) })).ToList();
        var cov2 = Coverage.Compute(twice, model, Judge.Run(twice, model, "h"));
        Assert.Equal(2, cov2.Scenarios["register"].States["reception.Sending"]);
        Assert.Equal(2, cov2.Scenarios["register"].Events["server.registered"]);
        Assert.Equal(2, cov2.Scenarios["register"].Constraints["done shows"]);
    }

    [Fact]
    public void Finding_signature_ignores_time_and_numbers()
    {
        Finding F(double at, string msg, JsonObject? d = null) => new() { Kind = "agreement", Terminal = "db", At = T0.AddSeconds(at), Message = msg, Detail = d };
        Assert.Equal(
            Judge.FindingSignature(F(1, "x", new JsonObject { ["agreement"] = "lists agree" })),
            Judge.FindingSignature(F(9, "y", new JsonObject { ["agreement"] = "lists agree" })));
        Assert.Equal(
            Judge.FindingSignature(F(1, "display: undefined state for 1.2s")),
            Judge.FindingSignature(F(5, "display: undefined state for 3.4s")));
        Assert.NotEqual(Judge.FindingSignature(F(1, "a")), Judge.FindingSignature(F(1, "b")));
    }

    [Fact]
    public void The_rng_is_stable_across_runtimes()
    {
        // 種から作る列は固定(SplitMix64)。.NET の版で変わると、記録した種で同じ探索を流せなくなる
        var r = new ExploreRng(1);
        Assert.Equal(0x910A2DEC89025CC1UL, r.NextUInt64());
        Assert.Equal(0xBEEB8DA1658EEC67UL, r.NextUInt64());
    }
}
