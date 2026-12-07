using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>
/// 1.36A: 端末の局面(X-1: 起動中・後片付け・故障の後の到達)と、主ウィンドウの選び方(X-2)。
/// 試用 E(Qt のクライアント複数)と S-8 で起きたことを、架空の記録で確かめる。
/// </summary>
public class PhaseTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 21, 0, 0, TimeSpan.FromHours(9));

    private const string ModelYaml = """
        schema: 1
        terminals:
          alice:
            states:
              WithBob: { screen: Main, expect: { users.count: 2 } }
              Alone:   { screen: Main, expect: { users.count: 1 } }
          bob:
            states:
              WithAlice: { screen: Main, expect: { users.count: 2 } }
              Alone:     { screen: Main, expect: { users.count: 1 } }
        constraints:
          - name: bob sees alice leave
            when: { terminal: alice, enters: Alone }
            then: { terminal: bob, reaches: Alone, within: 2s }
        agreements:
          - { name: user count, a: alice.users.count, b: bob.users.count, settle: 2s }
        settings: { startupGrace: 4s }
        """;

    private sealed class Rec
    {
        public readonly List<RunEvent> Events = new();
        private readonly Dictionary<string, long> _seq = new();

        public Rec(params StepDef[] steps)
        {
            var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = steps.ToList() };
            Events.Add(new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } });
            Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
        }

        public Rec Sym(double sec, string term, string? screen, string process = "running", int? users = null)
        {
            _seq[term] = _seq.GetValueOrDefault(term) + 1;
            var values = new Dictionary<string, JsonNode?> { ["process.state"] = process, ["users.count"] = users };
            Events.Add(new RunEvent
            {
                Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
                Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = _seq[term], Screen = screen, Values = values },
            });
            return this;
        }

        public Rec Ev(double sec, string ev, int? step = null, string? term = null, string? op = null)
        {
            Events.Add(new RunEvent { Ev = ev, Rt = T0.AddSeconds(sec), Scenario = "s1", Step = step, Terminal = term, Op = op, Ok = ev == "fault" ? true : null });
            return this;
        }

        public Rec Step(int i, double sec, StepDef def)
        {
            Events.Add(new RunEvent { Ev = "step.start", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = i, Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
            return this;
        }

        public Rec End(double sec)
        {
            Events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } });
            return this;
        }
    }

    private static RunJudgement J(Rec r, string yaml = ModelYaml) => Judge.Run(r.Events, Yaml.Parse<ModelDef>(yaml, "model.yaml"), "h");

    private static IEnumerable<Finding> All(RunJudgement j) => j.AllFindings;

    // ---- 起動中(Q-2) ----

    [Fact]
    public void Nulls_while_a_gui_has_no_screen_yet_are_neither_undefined_nor_a_disagreement()
    {
        // bob は起動し直した直後、プロセスは動いているが窓がまだ無い(画面なし・値は null)まま 3 秒。以前は未定義と一致の規則の違反になった
        var r = new Rec()
            .Sym(0.0, "alice", "Main", users: 2)
            .Sym(0.0, "bob", null, process: "closed")
            .Sym(1.0, "bob", null, users: null)
            .Sym(4.0, "bob", "Main", users: 2)
            .End(6.0);

        var j = J(r);

        Assert.Empty(All(j));
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void A_screen_that_never_appears_is_undefined_from_the_end_of_the_startup_grace()
    {
        // startupGrace 4s: 1 秒に動き出して画面を認識しないまま。5 秒から未定義として数える(記号が来なくても)
        var r = new Rec()
            .Sym(0.0, "bob", null, process: "closed")
            .Sym(1.0, "bob", null, users: 0)
            .End(8.0);

        var f = Assert.Single(All(J(r)), x => x.Kind == "undefined");
        Assert.Equal(5.0, f.Offset);
        Assert.Contains("undefined state for 3.0s", f.Message);
    }

    [Fact]
    public void A_dialog_instead_of_the_main_window_ends_starting_at_once()
    {
        // 起動し直した後の確認窓だけが出た(主ウィンドウの規則に当たらないのでダイアログとして届く)。起動中の扱いで隠さない
        var r = new Rec()
            .Sym(0.0, "bob", null, process: "closed")
            .Sym(1.0, "bob", null, users: null);
        r.Events.Add(new RunEvent
        {
            Ev = "symbol", Rt = T0.AddSeconds(1.2), Scenario = "s1",
            Symbol = new StateSymbol { Kind = SymbolKind.Diff, Time = T0.AddSeconds(1.2), Terminal = "bob", Seq = 9, Dialog = "Potentially broken settings", Values = new Dictionary<string, JsonNode?>() },
        });
        r.End(3.0);

        var f = Assert.Single(All(J(r)), x => x.Kind == "undefined");
        Assert.Equal(1.2, f.Offset);
        Assert.Contains("dialog=Potentially broken settings", f.Message);
    }

    [Fact]
    public void Starting_does_not_hide_a_crash()
    {
        var model = ModelYaml.Replace("\nconstraints:", "\n  bob2:\n    states:\n      Up: { screen: Main }\n    forbidden:\n      - { process: crashed }\nconstraints:");
        var r = new Rec()
            .Sym(0.0, "bob2", null, process: "closed")
            .Sym(1.0, "bob2", null)
            .Sym(2.0, "bob2", null, process: "crashed")
            .End(3.0);

        Assert.Contains(All(J(r, model)), x => x.Kind == "forbidden" && x.Message.Contains("crash"));
    }

    // ---- 後片付け(Q-3) ----

    [Fact]
    public void Triggers_undefined_states_and_disagreements_during_teardown_are_not_counted()
    {
        // 後片付けで alice の相手が先に閉じた: alice が Alone に入る(制約のきっかけ)、bob は閉じかけで食い違う
        var r = new Rec()
            .Sym(0.0, "alice", "Main", users: 2)
            .Sym(0.0, "bob", "Main", users: 2)
            .Ev(5.0, "teardown.start")
            .Sym(5.2, "alice", "Main", users: 1)
            .Sym(5.3, "bob", "Main", users: 5)   // 未定義の値
            .Sym(9.0, "bob", null, process: "closed")
            .Sym(9.5, "alice", null, process: "closed")
            .End(10.0);

        var j = J(r);

        Assert.Empty(All(j));
        Assert.Empty(j.Scenarios[0].ConstraintTriggers!);
    }

    [Fact]
    public void An_undefined_state_that_began_before_teardown_is_still_reported()
    {
        var r = new Rec()
            .Sym(0.0, "alice", "Main", users: 2)
            .Sym(0.0, "bob", "Main", users: 2)
            .Sym(1.0, "bob", "Main", users: 7)
            .Ev(4.0, "teardown.start")
            .Sym(5.0, "bob", null, process: "closed")
            .End(6.0);

        var f = Assert.Single(All(J(r)), x => x.Kind == "undefined");
        Assert.Contains("undefined state for 3.0s", f.Message); // 後片付けの開始で区切る
    }

    // ---- 故障の後の到達(Q-1) ----

    private static StepDef RestartServerThenReach(bool allowUnchanged = false) => new()
    {
        Do = new ActionDef { Restart = "server" },
        Reach = new ReachDef { Terminal = "alice", State = "WithBob", Within = "5s", AllowUnchanged = allowUnchanged },
    };

    [Fact]
    public void A_reach_right_after_a_fault_does_not_pass_on_the_state_from_before_the_fault()
    {
        // 試用 E の server-restart: 注入の直後、alice はまだ切断に気づいていない(WithBob のまま)。以前はこれで合格になった
        var step = RestartServerThenReach();
        var r = new Rec(step)
            .Sym(0.0, "alice", "Main", users: 2)
            .Step(1, 1.0, step)
            .Ev(1.0, "fault", step: 1, term: "server", op: "restart")
            .End(7.0);

        var f = Assert.Single(All(J(r)), x => x.Kind == "unreached");
        Assert.Contains("did not change after the fault at +1.0s", f.Message);
    }

    [Fact]
    public void A_reach_after_a_fault_passes_once_the_terminal_changed_and_came_back()
    {
        var step = RestartServerThenReach();
        var r = new Rec(step)
            .Sym(0.0, "alice", "Main", users: 2)
            .Step(1, 1.0, step)
            .Ev(1.0, "fault", step: 1, term: "server", op: "restart")
            .Sym(1.1, "alice", "Main", users: 1)
            .Sym(3.0, "alice", "Main", users: 2)
            .End(7.0);

        Assert.DoesNotContain(All(J(r)), x => x.Kind == "unreached");
    }

    [Fact]
    public void AllowUnchanged_accepts_the_state_from_before_the_fault()
    {
        var step = RestartServerThenReach(allowUnchanged: true);
        var r = new Rec(step)
            .Sym(0.0, "alice", "Main", users: 2)
            .Step(1, 1.0, step)
            .Ev(1.0, "fault", step: 1, term: "server", op: "restart")
            .End(7.0);

        Assert.DoesNotContain(All(J(r)), x => x.Kind == "unreached");
    }

    [Fact]
    public void The_fault_counts_for_the_first_reach_after_it_even_in_a_later_step()
    {
        var fault = new StepDef { Do = new ActionDef { Restart = "server" } };
        var reach = new StepDef { On = "alice", Reach = new ReachDef { State = "WithBob", Within = "3s" } };
        var again = new StepDef { On = "alice", Reach = new ReachDef { State = "WithBob", Within = "3s" } };
        var r = new Rec(fault, reach, again)
            .Sym(0.0, "alice", "Main", users: 2)
            .Step(1, 1.0, fault)
            .Ev(1.0, "fault", step: 1, term: "server", op: "restart")
            .Step(2, 1.5, reach)
            .Step(3, 5.0, again)
            .End(9.0);

        var steps = J(r).Scenarios[0].Steps;
        Assert.Contains(steps[2].Findings, x => x.Kind == "unreached");      // 故障の後の最初の到達
        Assert.DoesNotContain(steps[3].Findings, x => x.Kind == "unreached"); // その次の到達はふつうに判定
    }

    // ---- 主ウィンドウの選び方(X-2) ----

    private static WindowInfo W(string title, string cls = "HwndWrapper[app]", bool owned = false) => new(title, cls, owned);

    [Fact]
    public void An_untitled_main_window_is_chosen_when_it_is_the_only_one()
    {
        Assert.Equal(0, ScreenResolver.MainWindow([W("")], null));
        Assert.Equal(-1, ScreenResolver.MainWindow([W("", owned: true)], null));
    }

    [Fact]
    public void A_titled_window_is_preferred_and_kept()
    {
        Assert.Equal(1, ScreenResolver.MainWindow([W(""), W("App")], null));
        Assert.Equal(1, ScreenResolver.MainWindow([W(""), W("App")], null, current: 0));          // 題名の無い窓から乗り換える
        Assert.Equal(1, ScreenResolver.MainWindow([W("Other"), W("App")], null, current: 1));     // 題名のある今の窓は保つ
    }

    [Fact]
    public void A_main_rule_keeps_other_windows_out()
    {
        var rule = new MainWindowRule { Title = @"^Chat \|" };
        Assert.Equal(-1, ScreenResolver.MainWindow([W("Potentially broken settings", "#32770")], rule));
        Assert.Equal(1, ScreenResolver.MainWindow([W("Potentially broken settings", "#32770"), W("Chat | alice")], rule));
        var byClass = new MainWindowRule { Class = "^HwndWrapper" };
        Assert.Equal(1, ScreenResolver.MainWindow([W("", "#32770"), W("")], byClass));
    }

    // ---- 定義 ----

    [Fact]
    public void Definitions_read_and_check_the_new_items()
    {
        var m = Yaml.Parse<ModelDef>(ModelYaml, "model.yaml");
        Assert.Equal("4s", m.Settings!.StartupGrace);
        var sc = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: p
            steps:
              - { on: alice, reach: { state: WithBob, allowUnchanged: true } }
            """, "scenarios/p.yaml");
        Assert.True(sc.Steps[0].Reach!.AllowUnchanged);
        var scr = Yaml.Parse<ScreensDef>("""
            schema: 1
            terminal: alice
            main: { class: '^HwndWrapper' }
            """, "screens/alice.yaml");
        Assert.Equal("^HwndWrapper", scr.Main!.Class);

        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Settings ??= new ModelSettings();
        d.Model.Settings.ActWait = "soon";
        d.Model.Settings.StartupGrace = "later";
        var uia = d.System.Terminals.First(t => t.Value.Adapter == "uia").Key;
        var web = d.System.Terminals.FirstOrDefault(t => t.Value.Adapter is "log" or "http").Key;
        d.Screens[uia] = new ScreensDef { Schema = 1, Terminal = uia, Main = new MainWindowRule { Title = "([" } };
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("settings.actWait: invalid duration"));
        Assert.Contains(errors, e => e.Contains("settings.startupGrace: invalid duration"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: main: title: invalid regex"));
        if (web is not null)
        {
            d.Screens[web] = new ScreensDef { Schema = 1, Terminal = web, Main = new MainWindowRule { Class = "x" } };
            Assert.Contains(d.Validate(), e => e.Contains($"screens/{web}: main works with uia terminals"));
        }
    }
}
