using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>記録(架空)を組み立てて判定エンジンを確かめる。</summary>
public class JudgeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 21, 0, 0, TimeSpan.FromHours(9));

    private const string ModelYaml = """
        schema: 1
        terminals:
          reception:
            states:
              Home:    { screen: Home, expect: { btnNew.enabled: true } }
              Editing: { screen: Edit }
              Sent:    { screen: Done, expect: { lblNumber.value: { pattern: "^A[0-9]{4}$" } } }
            forbidden:
              - { dialog: ErrorDialog }
              - { process: crashed }
          display:
            states:
              Empty:   { screen: Board, expect: { lstWaiting.count: 0 } }
              Listing: { screen: Board, expect: { lstWaiting.count: { min: 1 } } }
            forbidden:
              - { expect: { lstWaiting.items: { duplicates: true } }, name: duplicated numbers }
          server:
            forbidden:
              - { log: { level: Error } }
        constraints:
          - name: number shows on display
            when: { terminal: reception, enters: Sent }
            then: { terminal: display, reaches: Listing, within: 2s }
            data: { value: reception.lblNumber.value, in: display.lstWaiting.items }
        """;

    private static ModelDef Model(string yaml = ModelYaml) => Yaml.Parse<ModelDef>(yaml, "model.yaml");

    private sealed class Rec
    {
        public readonly List<RunEvent> Events = new();
        private readonly Dictionary<string, long> _seq = new();

        public Rec Start(params StepDef[] steps)
        {
            var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = steps.ToList() };
            Events.Add(new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } });
            Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
            return this;
        }

        public Rec Step(int i, double sec, StepDef def)
        {
            Events.Add(new RunEvent { Ev = "step.start", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = i, Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
            return this;
        }

        public Rec Sym(double sec, string term, string? screen, string? dialog = null, bool full = true, params (string K, JsonNode? V)[] values)
        {
            _seq[term] = _seq.GetValueOrDefault(term) + 1;
            var dict = values.ToDictionary(v => v.K, v => v.V);
            if (full) dict.TryAdd("process.state", "running");
            Events.Add(new RunEvent
            {
                Ev = "symbol",
                Rt = T0.AddSeconds(sec),
                Scenario = "s1",
                Symbol = new StateSymbol { Kind = full ? SymbolKind.Full : SymbolKind.Diff, Time = T0.AddSeconds(sec), Terminal = term, Seq = _seq[term], Screen = screen, Dialog = dialog, Values = dict },
            });
            return this;
        }

        public Rec Add(RunEvent e) { Events.Add(e); return this; }

        public Rec End(double sec, bool aborted = false)
        {
            Events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Data = new JsonObject { ["aborted"] = aborted } });
            return this;
        }
    }

    private static StepDef Reach(string term, string state, string within = "3s") =>
        new() { On = term, Reach = new ReachDef { State = state, Within = within } };

    private static RunJudgement J(Rec r, string yaml = ModelYaml) => Judge.Run(r.Events, Model(yaml), "h");

    private static RunEvent ObserveStart(double sec) => new() { Ev = "observe.start", Rt = T0.AddSeconds(sec), Scenario = "s1" };

    private static (string, JsonNode?)[] Items(params string[] items) =>
        [("lstWaiting.count", items.Length), ("lstWaiting.items", new JsonArray(items.Select(i => (JsonNode?)i).ToArray()))];

    [Fact]
    public void A_run_without_any_scenario_is_aborted_not_passed()
    {
        // 1.19B: エージェントにつながらず、シナリオを1つも流さなかった実行(以前は合格・終了コード 0 だった)
        var events = new List<RunEvent>
        {
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } },
            new() { Ev = "preflight", Rt = T0, Data = new JsonObject { ["agent"] = "local" }, Ok = false, Error = "Unable to connect to the remote server" },
            new() { Ev = "run.end", Rt = T0.AddSeconds(1) },
        };

        var j = Judge.Run(events, Model(), "h");

        Assert.Equal(Verdict.Aborted, j.Verdict);
        Assert.Empty(j.Scenarios);
        Assert.Contains("preflight failed (Unable to connect to the remote server)", j.Note);
    }

    [Fact]
    public void Observation_findings_before_the_start_mark_are_at_start_and_need_review()
    {
        // 前の実行の残り(重複した番号)が、観測の開始の前から表示に出ている
        var r = new Rec().Start()
            .Sym(0.5, "display", "Board", null, true, Items("A0001", "A0001"))
            .Add(ObserveStart(2.0))
            .End(10.0);

        var j = J(r);

        Assert.Equal(Verdict.NeedsReview, j.Verdict);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("at-start", f.Kind);
        Assert.Equal("forbidden", f.Detail?["kind"]?.GetValue<string>());
    }

    [Fact]
    public void Observation_findings_after_the_start_mark_fail_as_usual()
    {
        var r = new Rec().Start()
            .Sym(0.5, "display", "Board", null, true, Items())
            .Add(ObserveStart(2.0))
            .Sym(5.0, "display", "Board", null, true, Items("A0001", "A0001"))
            .End(10.0);

        var j = J(r);

        Assert.Equal(Verdict.Fail, j.Verdict);
        Assert.Equal("forbidden", Assert.Single(j.AllFindings).Kind);
    }

    [Fact]
    public void A_violation_that_lasts_from_before_the_start_does_not_hide_new_duplicates()
    {
        // 1.4A の E5: 開始の前からの重複が続いている間に、人の操作で別の重複が増えた。
        // 1.4A では同じ禁止状態の続きとして隠れた。1.6A では、新しく重複した番号を新しい指摘にする
        var r = new Rec().Start()
            .Sym(0.5, "display", "Board", null, true, Items("A0001", "A0001"))
            .Add(ObserveStart(2.0))
            .Sym(4.0, "display", "Board", null, true, Items("A0001", "A0001", "A0003"))          // 重複でない番号が増えただけ
            .Sym(5.0, "display", "Board", null, true, Items("A0001", "A0001", "A0003", "A0002", "A0002"))
            .End(10.0);

        var j = J(r);

        Assert.Equal(Verdict.Fail, j.Verdict);
        Assert.Equal(["at-start", "forbidden"], j.AllFindings.Select(f => f.Kind).ToArray());
        Assert.Contains("again (new: lstWaiting.items=A0002)", j.AllFindings.Last().Message);
    }

    [Fact]
    public void Forbidden_state_interrupted_for_an_instant_is_the_same_occurrence()
    {
        // 一覧の作り直しで一瞬空になり、重複の禁止状態が途切れて戻った。中身が同じなら同じ発生、新しい重複があれば「again」
        var r = new Rec().Start()
            .Sym(0.5, "display", "Board", null, true, Items("A0001", "A0001"))
            .Sym(3.0, "display", "Board", null, true, Items())
            .Sym(3.016, "display", "Board", null, true, Items("A0001", "A0001", "A0003"))
            .Sym(5.0, "display", "Board", null, true, Items())
            .Sym(5.010, "display", "Board", null, true, Items("A0001", "A0001", "A0003", "A0004", "A0004"))
            .End(8.0);

        var msgs = J(r).AllFindings.Select(f => f.Message).ToList();
        Assert.Equal(2, msgs.Count);
        Assert.Contains("again (new: lstWaiting.items=A0004)", msgs[1]);
    }

    [Fact]
    public void A_dialog_that_appears_again_soon_is_a_new_occurrence()
    {
        // 0.3 秒のエラーのダイアログが、0.2 秒あけてもう一度出た。一瞬の途切れの扱い([仮案-38])は値の組み合わせだけなので、2件
        var r = new Rec().Start()
            .Sym(0.5, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .Sym(1.0, "reception", "Done", "ErrorDialog", true, ("lblNumber.value", "A0001"))
            .Sym(1.3, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .Sym(1.5, "reception", "Done", "ErrorDialog", true, ("lblNumber.value", "A0002"))
            .End(4.0);
        Assert.Equal(2, J(r).AllFindings.Count(f => f.Kind == "forbidden"));
    }

    [Fact]
    public void Reached_state_passes()
    {
        var r = new Rec().Start(Reach("reception", "Editing"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Step(1, 1.0, Reach("reception", "Editing"))
            .Sym(1.5, "reception", "Edit", null, true)
            .End(2.0);

        var j = J(r);

        Assert.Equal(Verdict.Pass, j.Verdict);
        Assert.Equal(Verdict.Pass, j.Scenarios[0].Steps[1].Verdict);
    }

    [Fact]
    public void Not_reached_within_limit_fails()
    {
        var r = new Rec().Start(Reach("reception", "Editing", "1s"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Step(1, 1.0, Reach("reception", "Editing", "1s"))
            .Sym(2.5, "reception", "Edit", null, true)
            .End(3.0, aborted: true);

        var j = J(r);

        Assert.Equal(Verdict.Fail, j.Verdict);
        var f = Assert.Single(j.Scenarios[0].Steps[1].Findings);
        Assert.Equal("unreached", f.Kind);
        Assert.False(j.Scenarios[0].Completed);
    }

    [Fact]
    public void Flash_of_forbidden_dialog_is_detected()
    {
        var r = new Rec().Start(Reach("reception", "Home"))
            .Step(1, 0.0, Reach("reception", "Home"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Sym(0.2, "reception", "Home", "ErrorDialog", true, ("btnNew.enabled", true))
            .Sym(0.4, "reception", "Home", null, true, ("btnNew.enabled", true))
            .End(1.0);

        var j = J(r);

        Assert.Equal(Verdict.Fail, j.Verdict);
        Assert.Contains(j.AllFindings, f => f.Kind == "forbidden" && f.Message.Contains("ErrorDialog"));
        Assert.DoesNotContain(j.AllFindings, f => f.Kind == "undefined"); // 300ms の非禁止ではない状態は settle 未満
    }

    [Fact]
    public void Short_undefined_state_is_ignored_but_long_one_needs_review()
    {
        var shortGap = new Rec().Start()
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Sym(0.2, "reception", "Home", null, true, ("btnNew.enabled", false))
            .Sym(0.5, "reception", "Home", null, true, ("btnNew.enabled", true))
            .End(2.0);
        Assert.Equal(Verdict.Pass, J(shortGap).Verdict);

        var longGap = new Rec().Start()
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Sym(0.2, "reception", "Home", null, true, ("btnNew.enabled", false))
            .Sym(1.5, "reception", "Home", null, true, ("btnNew.enabled", true))
            .End(2.0);
        var j = J(longGap);
        Assert.Equal(Verdict.NeedsReview, j.Verdict);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("undefined", f.Kind);
        Assert.Equal(0.2, f.Offset, 3);
    }

    [Fact]
    public void Constraint_with_data_passes_when_number_appears_in_time()
    {
        var r = new Rec().Start()
            .Sym(0.0, "display", "Board", null, true, ("lstWaiting.count", 0), ("lstWaiting.items", new JsonArray()))
            .Sym(1.0, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .Sym(2.5, "display", "Board", null, true, ("lstWaiting.count", 1), ("lstWaiting.items", new JsonArray("A0001")))
            .End(3.0);

        Assert.Equal(Verdict.Pass, J(r).Verdict);
    }

    [Fact]
    public void Constraint_fails_when_display_is_late_even_if_already_listing_old_numbers()
    {
        var r = new Rec().Start()
            .Sym(0.0, "display", "Board", null, true, ("lstWaiting.count", 1), ("lstWaiting.items", new JsonArray("A0001")))
            .Sym(1.0, "reception", "Done", null, true, ("lblNumber.value", "A0002"))
            .Sym(4.0, "display", "Board", null, true, ("lstWaiting.count", 2), ("lstWaiting.items", new JsonArray("A0001", "A0002")))
            .End(5.0);

        var j = J(r);

        Assert.Equal(Verdict.Fail, j.Verdict);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("constraint", f.Kind);
        Assert.Equal("A0002", f.Detail!["value"]!.GetValue<string>());
    }

    [Fact]
    public void Constraint_whose_deadline_is_after_the_end_of_the_record_needs_review()
    {
        // 1.11A(G-5、[仮案-48]): 期限(3.0 秒)の前に記録が終わった。守られなかったとは決められないので要確認(以前は不合格)
        var r = new Rec().Start()
            .Sym(0.0, "display", "Board", null, true, Items())
            .Sym(1.0, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .End(2.0);

        var j = J(r);

        Assert.Equal(Verdict.NeedsReview, j.Verdict);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("constraint-open", f.Kind);
        Assert.Contains("not settled", f.Message);
        Assert.Contains("1.0s before it could be judged", f.Message);
        Assert.Equal("number shows on display", f.Detail!["constraint"]!.GetValue<string>());
    }

    [Fact]
    public void Open_constraint_of_an_aborted_scenario_does_not_turn_it_into_a_failure()
    {
        var r = new Rec().Start()
            .Sym(0.0, "display", "Board", null, true, Items())
            .Sym(1.0, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .End(2.0, aborted: true);

        var j = J(r);

        Assert.Equal(Verdict.Aborted, j.Verdict);
        Assert.Equal("constraint-open", Assert.Single(j.AllFindings).Kind);
    }

    [Fact]
    public void State_scoped_forbidden_applies_only_in_its_states()
    {
        // 1.17A(G-10): 知らせ(toast)は Home では正常(別の知らせにも使う)、Editing では禁止。ダイアログが出ている間は直前の状態で決める
        const string yaml = """
            schema: 1
            terminals:
              reception:
                states:
                  Home:    { screen: Home }
                  Editing: { screen: Edit }
                forbidden:
                  - { expect: { toast.text: { contains: error } }, in: [Editing], name: error toast while editing }
                  - { dialog: WarnDialog, in: [Editing], name: warning while editing }
            """;
        var r = new Rec().Start()
            .Sym(0.0, "reception", "Home", null, true, ("toast.text", "error: monitor down"))
            .Sym(0.5, "reception", "Home", "WarnDialog", true)
            .Sym(1.0, "reception", "Home", null, true)
            .Sym(2.0, "reception", "Edit", null, true)
            .Sym(2.5, "reception", "Edit", "WarnDialog", true)
            .Sym(3.0, "reception", "Edit", null, true, ("toast.text", "error: save failed"))
            .End(4.0);

        var f = J(r, yaml).AllFindings.Where(x => x.Kind == "forbidden").ToList();

        Assert.Equal(2, f.Count);
        Assert.Contains(f, x => x.Message.Contains("'warning while editing'") && x.Offset == 2.5);
        Assert.Contains(f, x => x.Message.Contains("'error toast while editing'") && x.Offset == 3.0);
    }

    [Fact]
    public void State_scoped_forbidden_is_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Terminals["reception"].Forbidden.Add(new ForbiddenDef { Dialog = "ErrorDialog", In = ["Nope"], Name = "x1" });
        d.Model.Terminals["server"].Forbidden.Add(new ForbiddenDef { Log = new LogMatchDef { Level = "Error" }, In = ["Home"], Name = "x2" });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("forbidden 'x1': in: unknown state 'Nope'"));
        Assert.Contains(errors, e => e.Contains("forbidden 'x2': in: works with dialog, screen, expect or process"));
    }

    [Fact]
    public void Constraint_is_not_applied_when_the_other_terminal_is_not_running()
    {
        var r = new Rec().Start()
            .Sym(1.0, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .End(5.0);

        Assert.Equal(Verdict.Pass, J(r).Verdict);
    }

    [Fact]
    public void Duplicate_items_and_error_log_are_forbidden()
    {
        var r = new Rec().Start()
            .Sym(0.0, "display", "Board", null, true, ("lstWaiting.count", 2), ("lstWaiting.items", new JsonArray("A0001", "A0001")))
            .Add(new RunEvent { Ev = "log", Rt = T0.AddSeconds(0.5), Scenario = "s1", Terminal = "server", Level = "Error", Message = "boom" })
            .Add(new RunEvent { Ev = "log", Rt = T0.AddSeconds(0.6), Scenario = "s1", Terminal = "server", Level = "Information", Message = "fine" })
            .End(1.0);

        var j = J(r);

        Assert.Equal(2, j.AllFindings.Count(f => f.Kind == "forbidden"));
    }

    [Fact]
    public void Failed_action_aborts_and_later_steps_are_not_executed()
    {
        var click = new StepDef { On = "reception", Do = new ActionDef { Click = "btnMissing" } };
        var r = new Rec().Start(click, Reach("reception", "Editing"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Step(1, 0.5, click)
            .Add(new RunEvent { Ev = "action", Rt = T0.AddSeconds(0.6), Scenario = "s1", Step = 1, Terminal = "reception", Op = "click", Ok = false, Error = "element not found" })
            .End(0.7, aborted: true);

        var j = J(r);
        var s = j.Scenarios[0];

        Assert.Equal(Verdict.Aborted, s.Verdict);
        Assert.Equal(Verdict.Aborted, s.Steps[1].Verdict);
        Assert.Null(s.Steps[2].Verdict);
    }

    [Fact]
    public void Rejudging_the_same_record_gives_the_same_result_and_a_new_model_can_change_it()
    {
        var r = new Rec().Start()
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", false))
            .End(2.0);

        var a = JsonSerializer.Serialize(J(r), RecordJson.Options);
        var b = JsonSerializer.Serialize(J(r), RecordJson.Options);
        Assert.Equal(a, b);
        Assert.Equal(Verdict.NeedsReview, J(r).Verdict);

        var widened = ModelYaml.Replace("Editing: { screen: Edit }", "Editing: { screen: Edit }\n      Busy:    { screen: Home, expect: { btnNew.enabled: false } }");
        Assert.Equal(Verdict.Pass, J(r, widened).Verdict);
    }

    [Fact]
    public void State_carried_over_from_the_previous_scenario_is_not_a_finding()
    {
        var r = new Rec().Start()
            .Sym(0.5, "reception", null, null, true, ("process.state", "crashed"))
            .End(1.0);
        r.Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0.AddSeconds(2), Scenario = "s2", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Schema = 1, Scenario = "s2" }) } });
        r.Events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(3), Scenario = "s2", Data = new JsonObject { ["aborted"] = false } });

        var j = J(r);

        Assert.Equal(Verdict.Fail, j.Scenarios[0].Verdict);   // 落ちたシナリオは不合格
        Assert.Equal(Verdict.Pass, j.Scenarios[1].Verdict);   // 次のシナリオには持ち込まない
    }

    [Fact]
    public void Truncated_record_is_judged_as_aborted()
    {
        var r = new Rec().Start(Reach("reception", "Home"))
            .Step(1, 0.0, Reach("reception", "Home"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true));

        var s = J(r).Scenarios[0];

        Assert.Equal(Verdict.Aborted, s.Verdict);
        Assert.False(s.Completed);
    }

    // ---- 1.29A(運用試行の改善案 T-1): 到達の時間切れの理由 ----

    private const string GameYaml = """
        schema: 1
        terminals:
          game:
            states:
              Select: { screen: SELECT }
              Ended:  { screen: END, expect: { log.saves: 0, score.text: "100" } }
              Many:   { screen: END, expect: { a.v: 1, b.v: 1, c.v: 1, d.v: 1 } }
        """;

    private static Finding Unreached(RunJudgement j) => Assert.Single(j.Scenarios[0].Steps[1].Findings, f => f.Kind == "unreached");

    [Fact]
    public void Unreached_names_the_closest_point_where_the_screen_matched_and_the_values_that_differed()
    {
        var r = new Rec().Start(Reach("reception", "Home", "1s"))
            .Sym(0.1, "reception", "Edit", null, true)
            .Step(1, 1.0, Reach("reception", "Home", "1s"))
            .Sym(1.2, "reception", "Home", null, true, ("btnNew.enabled", false))
            .Sym(1.3, "reception", "Home", null, true, ("btnNew.enabled", false))
            .Sym(1.6, "reception", "Edit", null, true)
            .End(3.0);

        var f = Unreached(J(r));

        Assert.Equal("reception did not reach Home within 1s (was Editing); closest at +1.3s on screen Home: btnNew.enabled was false (expected = true)", f.Message);
        var closest = f.Detail!["closest"]!;
        Assert.Equal(1.3, closest["offset"]!.GetValue<double>());
        Assert.Equal("value", closest["mismatches"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal("btnNew.enabled", closest["mismatches"]![0]!["key"]!.GetValue<string>());
        Assert.Equal("Edit", f.Detail!["screen"]!.GetValue<string>()); // 期限の時点の状態は今までどおり残る
        Assert.Equal(["Edit", "Home"], f.Detail!["screensSeen"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    [Fact]
    public void Unreached_says_when_the_screen_never_appeared()
    {
        var r = new Rec().Start(Reach("reception", "Sent", "1s"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Step(1, 1.0, Reach("reception", "Sent", "1s"))
            .Sym(1.5, "reception", "Edit", null, true)
            .End(3.0);

        var f = Unreached(J(r));

        Assert.Equal("reception did not reach Sent within 1s (was Editing); screen Done never appeared (seen: Home, Edit)", f.Message);
        Assert.Null(f.Detail!["closest"]);
    }

    [Fact]
    public void Unreached_reports_the_step_expect_when_only_that_differed()
    {
        var step = new StepDef { On = "reception", Reach = new ReachDef { State = "Sent", Within = "1s", Expect = new() { ["lblNumber.value"] = ExpectValue.Exactly("A0002") } } };
        var r = new Rec().Start(step)
            .Step(1, 1.0, step)
            .Sym(1.2, "reception", "Done", null, true, ("lblNumber.value", "A0001"))
            .End(3.0);

        var f = Unreached(J(r));

        Assert.Equal("reception did not reach Sent within 1s (was Sent); closest at +1.2s on screen Done: lblNumber.value was \"A0001\" (expected = A0002)", f.Message);

        // 状態の expect とステップの expect が同じキーで外れたら1つにまとめる
        var both = new StepDef { On = "reception", Reach = new ReachDef { State = "Sent", Within = "1s", Expect = new() { ["lblNumber.value"] = ExpectValue.Exactly("A0002") } } };
        var r2 = new Rec().Start(both)
            .Step(1, 1.0, both)
            .Sym(1.2, "reception", "Done", null, true, ("lblNumber.value", "x"))
            .End(3.0);
        Assert.EndsWith("on screen Done: lblNumber.value was \"x\" (expected ~ /^A[0-9]{4}$/, = A0002)", Unreached(J(r2)).Message);
    }

    [Fact]
    public void Unreached_prefers_fewer_differences_over_a_later_point_and_caps_the_list()
    {
        var r = new Rec().Start(Reach("game", "Ended", "2s"))
            .Sym(0.1, "game", "SELECT", null, true)
            .Step(1, 1.0, Reach("game", "Ended", "2s"))
            .Sym(1.2, "game", "END", null, true, ("log.saves", 0), ("score.text", "50"))
            .Sym(1.5, "game", "END", null, true, ("log.saves", 3), ("score.text", "50"))
            .Sym(1.8, "game", "SELECT", null, true)
            .End(4.0);

        var f = Unreached(J(r, GameYaml));
        Assert.EndsWith("(was Select); closest at +1.2s on screen END: score.text was \"50\" (expected = 100)", f.Message);

        var many = new Rec().Start(Reach("game", "Many", "1s"))
            .Step(1, 0.0, Reach("game", "Many", "1s"))
            .Sym(0.5, "game", "END", null, true, ("a.v", 0), ("b.v", 0), ("c.v", 0), ("d.v", 0))
            .End(2.0);
        var m = Unreached(J(many, GameYaml));
        Assert.EndsWith("a.v was 0 (expected = 1); b.v was 0 (expected = 1); c.v was 0 (expected = 1) (+1 more)", m.Message);
        Assert.Equal(4, m.Detail!["closest"]!["mismatches"]!.AsArray().Count);
    }

    [Fact]
    public void Unreached_reason_is_deterministic_and_left_out_of_the_signature()
    {
        Rec Make(int saves) => new Rec().Start(Reach("game", "Ended", "2s"))
            .Sym(0.1, "game", "SELECT", null, true)
            .Step(1, 1.0, Reach("game", "Ended", "2s"))
            .Sym(1.5, "game", "END", null, true, ("log.saves", saves), ("score.text", "100"))
            .End(4.0);

        var a = Unreached(J(Make(3), GameYaml));
        Assert.Equal(a.Message, Unreached(J(Make(3), GameYaml)).Message);
        var b = Unreached(J(Make(7), GameYaml));
        Assert.NotEqual(a.Message, b.Message);
        Assert.Equal(Judge.FindingSignature(a), Judge.FindingSignature(b));
    }

    // ---- 1.33A(U-3): 到達の時間切れの文に直前の操作 ----

    private static RunEvent Act(int step, double sec, string term, string op, string key = "", string? text = null, bool ok = true) =>
        new() { Ev = "action", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = step, Terminal = term, Op = op, Ok = ok, Data = new JsonObject { ["key"] = key, ["text"] = text } };

    private static StepDef ProbeReach(string cmd, string state, string within = "1s") =>
        new() { On = "game", Do = new ActionDef { Probe = cmd }, Reach = new ReachDef { State = state, Within = within } };

    [Fact]
    public void Unreached_names_the_action_of_the_same_step_and_no_change_after_it()
    {
        var step = ProbeReach("key escape", "Ended");
        var r = new Rec().Start(step)
            .Sym(0.1, "game", "SELECT", null, true)
            .Step(1, 1.0, step)
            .Add(Act(1, 1.1, "game", "probe", text: "key escape"))
            .End(3.0);

        var f = Unreached(J(r, GameYaml));

        Assert.Equal("game did not reach Ended within 1s (was Select); after probe \"key escape\" (step 1), no change seen on game; screen END never appeared (seen: SELECT)", f.Message);
        var la = f.Detail!["lastAction"]!;
        Assert.Equal(1, la["step"]!.GetValue<int>());
        Assert.Equal("probe", la["op"]!.GetValue<string>());
        Assert.Equal("key escape", la["text"]!.GetValue<string>());
        Assert.False(la["changedAfter"]!.GetValue<bool>());
        Assert.Equal(1.1, la["offset"]!.GetValue<double>());
    }

    [Fact]
    public void Unreached_omits_no_change_when_the_state_changed_after_the_action()
    {
        var step = ProbeReach("key return", "Ended");
        var r = new Rec().Start(step)
            .Sym(0.1, "game", "SELECT", null, true)
            .Step(1, 1.0, step)
            .Add(Act(1, 1.1, "game", "probe", text: "key return"))
            .Sym(1.5, "game", "END", null, true, ("log.saves", 3), ("score.text", "100"))
            .End(3.0);

        var f = Unreached(J(r, GameYaml));

        Assert.Contains("; after probe \"key return\" (step 1); closest at +1.5s on screen END: log.saves was 3 (expected = 0)", f.Message);
        Assert.True(f.Detail!["lastAction"]!["changedAfter"]!.GetValue<bool>());
    }

    [Fact]
    public void Unreached_goes_back_to_the_previous_step_action_and_skips_failed_ones()
    {
        var pick = new StepDef { On = "reception", Do = new ActionDef { Click = "btnNew" } };
        var wait = Reach("reception", "Sent", "1s");
        var r = new Rec().Start(pick, wait)
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Step(1, 0.5, pick)
            .Add(Act(1, 0.6, "reception", "click", "btnNew"))
            .Add(Act(1, 0.7, "reception", "type", "txtName", "x", ok: false))
            .Sym(0.8, "reception", "Edit", null, true)
            .Step(2, 2.0, wait)
            .End(4.0);

        var f = Assert.Single(J(r).Scenarios[0].Steps[2].Findings, x => x.Kind == "unreached");

        // 前のステップの操作の後に画面は変わった(Home → Edit)ので no change は付かない
        Assert.Equal("reception did not reach Sent within 1s (was Editing); last action click btnNew (step 1, 1.4s before); screen Done never appeared (seen: Edit)", f.Message);
    }

    [Fact]
    public void Unreached_without_any_action_has_no_action_clause()
    {
        var r = new Rec().Start(Reach("reception", "Sent", "1s"))
            .Sym(0.1, "reception", "Home", null, true, ("btnNew.enabled", true))
            .Step(1, 1.0, Reach("reception", "Sent", "1s"))
            .End(3.0);

        var f = Unreached(J(r));

        Assert.DoesNotContain("action", f.Message);
        Assert.DoesNotContain("after", f.Message);
        Assert.Null(f.Detail!["lastAction"]);
    }

    [Fact]
    public void Action_clause_cuts_long_values_keeps_secret_references_and_names_other_terminals()
    {
        var typeStep = new StepDef { On = "display", Do = new ActionDef { Type = new() { ["txtPass"] = "${secret:pw}" } } };
        var wait = Reach("reception", "Sent", "1s");
        var r = new Rec().Start(typeStep, wait)
            .Step(1, 0.5, typeStep)
            .Add(Act(1, 0.6, "display", "type", "txtPass", "${secret:pw}"))
            .Step(2, 1.0, wait)
            .End(3.0);
        var f = Assert.Single(J(r).Scenarios[0].Steps[2].Findings, x => x.Kind == "unreached");
        Assert.Contains("; last action display: type txtPass=\"${secret:pw}\" (step 1, 0.4s before), no change seen on reception", f.Message);

        var longCmd = new string('k', 80);
        var step = ProbeReach(longCmd, "Ended");
        var r2 = new Rec().Start(step).Step(1, 0.0, step).Add(Act(1, 0.1, "game", "probe", text: longCmd)).End(2.0);
        Assert.Contains($"after probe \"{new string('k', 60)}…\" (step 1)", Unreached(J(r2, GameYaml)).Message);
    }

    [Fact]
    public void Action_clause_is_left_out_of_the_signature()
    {
        Rec Make(string cmd, bool withAction) 
        {
            var step = ProbeReach(cmd, "Ended");
            var r = new Rec().Start(step).Sym(0.1, "game", "SELECT", null, true).Step(1, 1.0, step);
            if (withAction) r.Add(Act(1, 1.1, "game", "probe", text: cmd));
            return r.End(3.0);
        }
        var a = Unreached(J(Make("key escape", true), GameYaml));
        var b = Unreached(J(Make("key 1", true), GameYaml));
        var c = Unreached(J(Make("key escape", false), GameYaml));
        Assert.NotEqual(a.Message, b.Message);
        Assert.Equal(Judge.FindingSignature(a), Judge.FindingSignature(b));
        Assert.Equal(Judge.FindingSignature(a), Judge.FindingSignature(c));
    }

    [Fact]
    public void Mismatches_is_empty_exactly_when_the_state_matches()
    {
        var model = Model();
        var cases = new (string? Screen, string? Dialog, (string, JsonNode?)[] Values)[]
        {
            ("Home", null, [("btnNew.enabled", true)]),
            ("Home", null, [("btnNew.enabled", false)]),
            ("Home", "ErrorDialog", [("btnNew.enabled", true)]),
            ("Done", null, [("lblNumber.value", "A0001")]),
            ("Done", null, [("lblNumber.value", "x")]),
            (null, null, []),
        };
        foreach (var (screen, dialog, values) in cases)
        {
            var s = new TermState();
            s.Apply(new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "reception", Seq = 1, Screen = screen, Dialog = dialog, Values = values.ToDictionary(v => v.Item1, v => v.Item2) });
            foreach (var (_, def) in model.Terminals["reception"].States)
                Assert.Equal(Evaluator.Matches(def, s), Evaluator.Mismatches(def, s).Count == 0);
        }
    }
}
