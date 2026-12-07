using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.35A(U-2): 不合格が確定したら止める(stopOnFailure)、目当ての画面で変化が止まったらあきらめる(giveUpAfter)。</summary>
public class StopAndGiveUpTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 21, 0, 0, TimeSpan.FromHours(9));

    private const string GameYaml = """
        schema: 1
        terminals:
          game:
            states:
              Select: { screen: SELECT }
              Result: { screen: RESULT, expect: { session.phase: null } }
            forbidden:
              - { expect: { log.saves: { min: 1 } }, name: saved a discarded log }
        settings: { reachGiveUpAfter: 3s }
        """;

    private static ModelDef Model(string yaml = GameYaml) => Yaml.Parse<ModelDef>(yaml, "model.yaml");

    private static TermState State(string? screen, params (string K, JsonNode? V)[] values)
    {
        var s = new TermState();
        var dict = values.ToDictionary(v => v.K, v => v.V);
        dict["process.state"] = "running";
        s.Apply(new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "game", Seq = 1, Screen = screen, Values = dict });
        return s;
    }

    private static StateDef Result() => Model().Terminals["game"].States["Result"];

    // ---- ReachWatch(実行がその場で使う純粋な関数) ----

    [Fact]
    public void Does_not_give_up_on_another_screen()
    {
        var st = ReachWatch.Evaluate(Result(), null, State("PLAY", ("session.phase", "PLAYING")), T0, T0.AddSeconds(60), TimeSpan.FromSeconds(3), out _);
        Assert.Equal(ReachStatus.Waiting, st);
    }

    [Fact]
    public void Does_not_give_up_while_values_still_change()
    {
        // 最後の変化から 2 秒: まだ 3 秒たっていない
        var st = ReachWatch.Evaluate(Result(), null, State("RESULT", ("session.phase", "FINISHED")), T0.AddSeconds(10), T0.AddSeconds(12), TimeSpan.FromSeconds(3), out _);
        Assert.Equal(ReachStatus.Waiting, st);
    }

    [Fact]
    public void Gives_up_after_the_quiet_time_on_the_target_screen_with_a_mismatch()
    {
        var st = ReachWatch.Evaluate(Result(), null, State("RESULT", ("session.phase", "FINISHED")), T0.AddSeconds(10), T0.AddSeconds(13), TimeSpan.FromSeconds(3), out var mm);
        Assert.Equal(ReachStatus.GaveUp, st);
        Assert.Equal("session.phase", Assert.Single(mm).Key);
    }

    [Fact]
    public void Reached_wins_and_no_give_up_without_the_setting_or_a_screen()
    {
        Assert.Equal(ReachStatus.Reached, ReachWatch.Evaluate(Result(), null, State("RESULT", ("session.phase", null)), T0, T0.AddSeconds(60), TimeSpan.FromSeconds(3), out _));
        Assert.Equal(ReachStatus.Waiting, ReachWatch.Evaluate(Result(), null, State("RESULT", ("session.phase", "X")), T0, T0.AddSeconds(60), null, out _));
        var noScreen = new StateDef { Expect = new() { ["a.b"] = ExpectValue.Exactly("1") } };
        Assert.Equal(ReachStatus.Waiting, ReachWatch.Evaluate(noScreen, null, State(null, ("a.b", "0")), T0, T0.AddSeconds(60), TimeSpan.FromSeconds(3), out _));
        Assert.Equal(ReachStatus.Waiting, ReachWatch.Evaluate(Result(), null, null, T0, T0.AddSeconds(60), TimeSpan.FromSeconds(3), out _));
    }

    [Fact]
    public void Give_up_time_comes_from_the_step_then_the_model_settings()
    {
        var settings = Model().Settings;
        Assert.Equal(TimeSpan.FromSeconds(3), ReachWatch.GiveUpAfter(new ReachDef { State = "Result" }, settings).Value);
        Assert.Equal(TimeSpan.FromSeconds(1), ReachWatch.GiveUpAfter(new ReachDef { State = "Result", GiveUpAfter = "1s" }, settings).Value);
        Assert.Null(ReachWatch.GiveUpAfter(new ReachDef { State = "Result" }, null).Value);
    }

    // ---- 判定(記録から) ----

    private sealed class Rec
    {
        public readonly List<RunEvent> Events = new();
        private long _seq;

        public Rec Start(params StepDef[] steps)
        {
            var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = steps.ToList() };
            Events.Add(new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } });
            Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
            return this;
        }

        public Rec Step(int i, double sec, StepDef def) => Add(new RunEvent { Ev = "step.start", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = i, Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });

        public Rec StepEnd(int i, double sec, string outcome) => Add(new RunEvent { Ev = "step.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = i, Data = new JsonObject { ["outcome"] = outcome } });

        public Rec Sym(double sec, string? screen, params (string K, JsonNode? V)[] values)
        {
            var dict = values.ToDictionary(v => v.K, v => v.V);
            dict.TryAdd("process.state", "running");
            return Add(new RunEvent { Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1", Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = "game", Seq = ++_seq, Screen = screen, Values = dict } });
        }

        public Rec GiveUp(int step, double sec) => Add(new RunEvent { Ev = "reach.giveup", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = step, Terminal = "game", Data = new JsonObject { ["state"] = "Result", ["after"] = "3s" } });

        public Rec Stop(int step, double sec, string msg) => Add(new RunEvent { Ev = "scenario.stop", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = step, Message = msg, Data = new JsonObject { ["kind"] = "forbidden" } });

        public Rec Add(RunEvent e) { Events.Add(e); return this; }

        public Rec End(double sec, bool aborted) => Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Data = new JsonObject { ["aborted"] = aborted } });
    }

    private static StepDef ReachResult(string within = "3m") => new() { On = "game", Reach = new ReachDef { State = "Result", Within = within } };

    private static ScenarioVerdict J(Rec r) => Judge.Run(r.Events, Model(), "h").Scenarios[0];

    [Fact]
    public void Gave_up_reach_is_judged_up_to_the_recorded_time_with_its_own_text()
    {
        var r = new Rec().Start(ReachResult())
            .Sym(0.1, "PLAY", ("session.phase", "PLAYING"))
            .Step(1, 9.2, ReachResult())
            .Sym(26.2, "RESULT", ("session.phase", "FINISHED"))
            .GiveUp(1, 29.2)
            .StepEnd(1, 29.2, "gave-up")
            .End(30.0, aborted: true);

        var s = J(r);
        var f = Assert.Single(s.Steps[1].Findings, x => x.Kind == "unreached");
        Assert.Equal(Verdict.Fail, s.Verdict);
        Assert.Equal("game gave up on Result after 3s without change (waited 20.0s from +9.2s, was undefined); closest at +26.2s on screen RESULT: session.phase was \"FINISHED\" (expected null)", f.Message);
        Assert.Equal("3s", f.Detail!["gaveUp"]!["after"]!.GetValue<string>());
        // 同じ記録は同じ判定(rejudge)
        Assert.Equal(f.Message, Assert.Single(J(r).Steps[1].Findings, x => x.Kind == "unreached").Message);
    }

    [Fact]
    public void A_value_that_arrives_before_the_give_up_time_counts_as_reached()
    {
        // 実行の判断と記録が食い違っても、記録(判定)が正: あきらめた時点より前に満たしていれば到達
        var r = new Rec().Start(ReachResult())
            .Step(1, 1.0, ReachResult())
            .Sym(2.0, "RESULT", ("session.phase", null))
            .GiveUp(1, 5.0)
            .StepEnd(1, 5.0, "gave-up")
            .End(6.0, aborted: true);
        Assert.DoesNotContain(J(r).Steps[1].Findings, x => x.Kind == "unreached");
    }

    [Fact]
    public void Stopped_scenario_names_the_reason_and_does_not_judge_the_interrupted_reach()
    {
        var steps = new[] { ReachResult(), ReachResult("5s") };
        var r = new Rec().Start(steps)
            .Sym(0.1, "PLAY", ("session.phase", "PLAYING"), ("log.saves", 0))
            .Step(1, 1.0, steps[0])
            .Sym(1.3, "PLAY", ("session.phase", "PLAYING"), ("log.saves", 1))
            .Stop(1, 2.3, "game: forbidden state 'saved a discarded log'")
            .StepEnd(1, 2.3, "stopped")
            .End(3.0, aborted: true);

        var s = J(r);
        Assert.Equal(Verdict.Fail, s.Verdict);
        Assert.Equal("game: forbidden state 'saved a discarded log'", s.StoppedBy);
        Assert.Contains(s.Steps[1].Findings, x => x.Kind == "forbidden");
        Assert.DoesNotContain(s.Steps[1].Findings, x => x.Kind == "unreached"); // 3m を待ち切っていない
        Assert.Null(s.Steps[2].Verdict);                                          // 後ろは行っていない
    }

    [Fact]
    public void A_stopped_scenario_does_not_report_constraints_it_did_not_wait_for()
    {
        // 止めたので期限まで待たなかった制約は要確認(constraint-open)にしない。止めていなければ今までどおり要確認
        const string yaml = """
            schema: 1
            terminals:
              game:
                states:
                  Select: { screen: SELECT }
                  Result: { screen: RESULT }
                forbidden:
                  - { expect: { log.saves: { min: 1 } }, name: saved a discarded log }
            constraints:
              - name: result follows select
                when: { terminal: game, enters: Select }
                then: { terminal: game, reaches: Result, within: 10s }
            """;
        Rec Make(bool stopped)
        {
            var r = new Rec().Start(ReachResult()).Step(1, 0.5, ReachResult())
                .Sym(1.0, "SELECT", ("log.saves", 0))
                .Sym(1.5, "SELECT", ("log.saves", 1));
            if (stopped) r.Stop(1, 2.5, "game: forbidden state 'saved a discarded log'").StepEnd(1, 2.5, "stopped");
            return r.End(3.0, aborted: true);
        }
        var m = Yaml.Parse<ModelDef>(yaml, "model.yaml");
        var stopped = Judge.Run(Make(true).Events, m, "h").Scenarios[0];
        Assert.DoesNotContain(stopped.Steps.SelectMany(x => x.Findings), x => x.Kind == "constraint-open");
        Assert.Equal(Verdict.Fail, stopped.Verdict);
        var notStopped = Judge.Run(Make(false).Events, m, "h").Scenarios[0];
        Assert.Contains(notStopped.Steps.SelectMany(x => x.Findings), x => x.Kind == "constraint-open");
    }

    [Fact]
    public void Old_records_without_the_new_events_are_judged_as_before()
    {
        var r = new Rec().Start(ReachResult("3s"))
            .Step(1, 1.0, ReachResult("3s"))
            .Sym(1.5, "RESULT", ("session.phase", "FINISHED"))
            .StepEnd(1, 4.0, "timeout")
            .End(5.0, aborted: true);
        var s = J(r);
        Assert.Null(s.StoppedBy);
        Assert.StartsWith("game did not reach Result within 3s", Assert.Single(s.Steps[1].Findings, x => x.Kind == "unreached").Message);
    }

    [Fact]
    public void Gave_up_and_timeout_findings_keep_a_stable_signature()
    {
        Finding Make(double at) => Assert.Single(J(new Rec().Start(ReachResult())
            .Step(1, 1.0, ReachResult()).Sym(at, "RESULT", ("session.phase", "FINISHED")).GiveUp(1, at + 3).StepEnd(1, at + 3, "gave-up").End(at + 4, true)).Steps[1].Findings, x => x.Kind == "unreached");
        Assert.Equal(Judge.FindingSignature(Make(5)), Judge.FindingSignature(Make(17.5)));
    }

    // ---- 定義と CLI ----

    [Fact]
    public void Definitions_read_and_validate_the_new_settings()
    {
        var s = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: p
            stopOnFailure: false
            steps:
              - { on: game, reach: { state: Result, within: 3m, giveUpAfter: 3s } }
            """, "scenarios/p.yaml");
        Assert.False(s.StopOnFailure);
        Assert.Equal("3s", s.Steps[0].Reach!.GiveUpAfter);
        Assert.Null(Yaml.Parse<ScenarioDef>("schema: 1\nscenario: q\nsteps: []\n", "scenarios/q.yaml").StopOnFailure);
        Assert.Equal("3s", Model().Settings!.ReachGiveUpAfter);

        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var sc = d.Scenarios[0];
        var term = d.Model.Terminals.First(t => t.Value.States.Count > 0);
        var state = term.Value.States.Keys.First();
        sc.Steps.Add(new StepDef { On = term.Key, Reach = new ReachDef { State = state, Within = "3s", GiveUpAfter = "5s" } });
        sc.Steps.Add(new StepDef { On = term.Key, Reach = new ReachDef { State = state, Within = "3s", GiveUpAfter = "soon" } });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("reach.giveUpAfter (5s) must be shorter than within (3s)"));
        Assert.Contains(errors, e => e.Contains("reach.giveUpAfter must be a positive duration"));
    }

    [Fact]
    public void Command_line_stop_on_failure_wins_and_both_flags_are_refused()
    {
        Assert.True(Cli.StopOnFailureOption(new Args(["run", "defs", "--stop-on-failure"])));
        Assert.False(Cli.StopOnFailureOption(new Args(["run", "defs", "--no-stop-on-failure"])));
        Assert.Null(Cli.StopOnFailureOption(new Args(["run", "defs"])));
        Assert.Throws<UsageException>(() => Cli.StopOnFailureOption(new Args(["run", "defs", "--stop-on-failure", "--no-stop-on-failure"])));
    }
}
