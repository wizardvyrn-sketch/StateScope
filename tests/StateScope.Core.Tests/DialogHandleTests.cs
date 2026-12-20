using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>
/// 1.45A: ダイアログの扱い(D-1)。定義の読み込み・上書きの解決・検証・判定(局面と指摘 dialog・到達の延長)。
/// ホストが答える・エージェントが待ちを延ばす部分は S-11 の対象で確かめる。
/// </summary>
public class DialogHandleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 12, 0, 0, TimeSpan.FromHours(9));

    // ---- 定義 ----

    private const string ModelYaml = """
        schema: 1
        terminals:
          app:
            dialogs:
              Busy:   { wait: 3s }
              Notice: { do: { click: noticeLater }, max: 2 }
              Toast:  allow
            states:
              Main: { screen: Main, expect: { status.text: { pattern: "^(idle|done)$" } } }
              Done: { screen: Main, expect: { status.text: done } }
        """;

    private static ModelDef Model() => Yaml.Parse<ModelDef>(ModelYaml, "model.yaml");

    [Fact]
    public void Handling_is_read_as_one_word_or_a_map()
    {
        var d = Model().Terminals["app"].Dialogs;
        Assert.Equal("wait", d["Busy"].KindOf());
        Assert.Equal("3s", d["Busy"].Wait);
        Assert.Equal("do", d["Notice"].KindOf());
        Assert.Equal("noticeLater", d["Notice"].Do!.Click);
        Assert.Equal(2, d["Notice"].Max);
        Assert.Equal("allow", d["Toast"].KindOf());

        var s = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: s
            setup: { dialogs: { app: { Notice: off } } }
            steps:
              - { on: app, do: { click: save }, dialogs: { Confirm: { do: { click: yes } } } }
            """, "s.yaml");
        Assert.True(s.Setup.Dialogs!["app"]["Notice"].Off);
        Assert.Equal("yes", s.Steps[0].Dialogs!["Confirm"].Do!.Click);

        var e = Assert.Throws<DefinitionException>(() => Yaml.Parse<ModelDef>("schema: 1\nterminals: { app: { dialogs: { Busy: wait } } }", "m.yaml"));
        Assert.Contains("must be allow or off", e.Message);
        Assert.Throws<DefinitionException>(() => Yaml.Parse<ModelDef>("schema: 1\nterminals: { app: { dialogs: { Busy: { wiat: 3s } } } }", "m.yaml"));
    }

    [Fact]
    public void The_narrowest_layer_wins_and_off_removes()
    {
        var model = Model();
        var scenario = new ScenarioDef { Scenario = "s", Setup = new SetupDef { Dialogs = new() { ["app"] = new() { ["Notice"] = new DialogHandleDef { Off = true } } } } };
        var step = new StepDef { On = "app", Dialogs = new() { ["Toast"] = new DialogHandleDef { Wait = "1s" }, ["Confirm"] = new DialogHandleDef { Allow = true } } };

        var e = DialogHandles.Effective(model, scenario, step, "app");
        Assert.Equal(["Busy", "Confirm", "Toast"], e.Keys.Order());
        Assert.Equal("wait", e["Toast"].KindOf());

        // ステップの dialogs は on の端末だけ
        var other = DialogHandles.Effective(model, null, new StepDef { On = "other", Dialogs = step.Dialogs }, "app");
        Assert.Equal(["Busy", "Notice", "Toast"], other.Keys.Order());
    }

    [Fact]
    public void Handling_is_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Screens["reception"].Dialogs.Add(new DialogRule { Id = "Notice", Title = "^Notice$" });
        var tm = d.Model.Terminals["reception"];
        tm.Dialogs["Notice"] = new DialogHandleDef { Do = new ActionDef { Click = "later" } };
        Assert.DoesNotContain(d.Validate(), e => e.Contains("dialogs"));

        tm.Dialogs["Nope"] = new DialogHandleDef { Allow = true };
        tm.Dialogs["Notice"] = new DialogHandleDef { Wait = "2s", Allow = true };
        d.Model.Terminals["admin"].Dialogs["X"] = new DialogHandleDef { Allow = true };
        var s = d.Scenarios[0];
        s.Setup.Dialogs = new() { ["reception"] = new() { ["Notice"] = new DialogHandleDef { Off = true } } };
        s.Steps.Add(new StepDef { Dialogs = new() { ["Notice"] = new DialogHandleDef { Allow = true } } });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("model: reception: dialogs.Nope: 'Nope' is not a dialog of screens/reception"));
        Assert.Contains(errors, e => e.Contains("model: reception: dialogs.Notice: write exactly one of wait, do, allow, off"));
        Assert.Contains(errors, e => e.Contains("model: admin: dialogs: dialog handling works only on uia, atspi and android terminals ('admin' is web)"));
        Assert.Contains(errors, e => e.Contains($"step {s.Steps.Count}: dialogs needs on"));
        Assert.DoesNotContain(errors, e => e.Contains("setup.dialogs")); // off はシナリオで書ける

        tm.Dialogs.Remove("Nope");
        tm.Dialogs["Notice"] = new DialogHandleDef { Off = true };
        Assert.Contains(d.Validate(), e => e.Contains("model: reception: dialogs.Notice: off works only in a scenario"));
        tm.Dialogs["Notice"] = new DialogHandleDef { Allow = true, Max = 2 };
        Assert.Contains(d.Validate(), e => e.Contains("dialogs.Notice: max works only with do"));
        tm.Dialogs["Notice"] = new DialogHandleDef { Do = new ActionDef { Restart = "server" } };
        Assert.Contains(d.Validate(), e => e.Contains("dialogs.Notice: do can click, type, select or send a probe command"));
    }

    [Fact]
    public void A_like_terminal_gets_the_handling_of_its_original()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var h = d.Model.Terminals["reception2"].Dialogs["Notice"];
        Assert.Equal("noticeLater", h.Do!.Click);
        Assert.Equal(2, h.Max);
    }

    // ---- 区間と到達の延長 ----

    [Fact]
    public void Episodes_follow_changes_of_the_dialog()
    {
        var eps = DialogHandles.Episodes([(T0, null), (T0.AddSeconds(1), "A"), (T0.AddSeconds(2), "A"), (T0.AddSeconds(3), "B"), (T0.AddSeconds(4), null), (T0.AddSeconds(5), "A")]);
        Assert.Equal(3, eps.Count);
        Assert.Equal(new DialogEpisode("A", T0.AddSeconds(1), T0.AddSeconds(3)), eps[0]);
        Assert.Equal(new DialogEpisode("B", T0.AddSeconds(3), T0.AddSeconds(4)), eps[1]);
        Assert.Equal(new DialogEpisode("A", T0.AddSeconds(5), null), eps[2]);
    }

    [Fact]
    public void A_reach_deadline_grows_by_the_time_a_wait_dialog_was_open()
    {
        var w = TimeSpan.FromSeconds(3);
        Assert.Equal(T0.AddSeconds(3), DialogHandles.ExtendedDeadline(T0, w, [], T0.AddSeconds(100)));
        // 1〜3 秒に開いていた: 2 秒延びる
        Assert.Equal(T0.AddSeconds(5), DialogHandles.ExtendedDeadline(T0, w, [(T0.AddSeconds(1), T0.AddSeconds(3))], T0.AddSeconds(100)));
        // 延びた分(3〜5 秒)にまた開いていた分も足す: 4〜6 秒 → 3 + 2(1〜3)+ 2(4〜6)= 7
        Assert.Equal(T0.AddSeconds(7), DialogHandles.ExtendedDeadline(T0, w, [(T0.AddSeconds(1), T0.AddSeconds(3)), (T0.AddSeconds(4), T0.AddSeconds(6))], T0.AddSeconds(100)));
        // 今も開いている(To = null)は openUntil まで
        Assert.Equal(T0.AddSeconds(5), DialogHandles.ExtendedDeadline(T0, w, [(T0.AddSeconds(1), null)], T0.AddSeconds(3)));
        // 期限の前の区間は数えない
        Assert.Equal(T0.AddSeconds(13), DialogHandles.ExtendedDeadline(T0.AddSeconds(10), w, [(T0, T0.AddSeconds(5))], T0.AddSeconds(100)));
    }

    // ---- 判定 ----

    private static RunEvent Sym(double sec, long seq, string? dialog, string status) => new()
    {
        Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
        Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = "app", Seq = seq, Screen = "Main", Dialog = dialog,
            Values = new Dictionary<string, JsonNode?> { ["process.state"] = "running", ["status.text"] = status } },
    };

    private static RunEvent Answer(double sec, bool ok = true, string? error = null) => new()
    {
        Ev = "action", Rt = T0.AddSeconds(sec), Scenario = "s1", Step = 1, Terminal = "app", Op = "click", Ok = ok, Error = error,
        Data = new JsonObject { ["key"] = "noticeLater", ["handler"] = "Notice" },
    };

    private static List<RunEvent> Record(ScenarioDef? def, double end, params RunEvent[] middle)
    {
        def ??= new ScenarioDef { Schema = 1, Scenario = "s1", Steps = [new StepDef { On = "app", Wait = "1s" }] };
        var list = new List<RunEvent>
        {
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } },
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } },
            Sym(0, 1, null, "idle"),
            new() { Ev = "step.start", Rt = T0.AddSeconds(0.1), Scenario = "s1", Step = 1, Data = new JsonObject { ["def"] = RecordJson.ToObject(def.Steps[0]) } },
        };
        list.AddRange(middle);
        list.Add(new() { Ev = "step.end", Rt = T0.AddSeconds(end - 0.1), Scenario = "s1", Step = 1, Data = new JsonObject { ["outcome"] = "done" } });
        list.Add(new() { Ev = "scenario.end", Rt = T0.AddSeconds(end), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } });
        return list;
    }

    [Fact]
    public void A_handled_dialog_is_not_an_undefined_state()
    {
        // Toast(allow)が 3 秒開いていても未定義にならない。扱いの無い Other は未定義
        var j = Judge.Run(Record(null, 6, Sym(1, 2, "Toast", "idle"), Sym(4, 3, null, "idle")), Model(), "h");
        Assert.Equal(Verdict.Pass, j.Verdict);
        var k = Judge.Run(Record(null, 6, Sym(1, 2, "Other", "idle"), Sym(4, 3, null, "idle")), Model(), "h");
        Assert.Contains(k.AllFindings, f => f.Kind == "undefined");
    }

    [Fact]
    public void A_wait_dialog_open_longer_than_its_limit_is_a_dialog_finding()
    {
        var ok = Judge.Run(Record(null, 6, Sym(1, 2, "Busy", "idle"), Sym(3.5, 3, null, "done")), Model(), "h");
        Assert.Equal(Verdict.Pass, ok.Verdict);
        var j = Judge.Run(Record(null, 8, Sym(1, 2, "Busy", "idle"), Sym(5, 3, null, "done")), Model(), "h");
        var f = Assert.Single(j.AllFindings, x => x.Kind == "dialog");
        Assert.Equal("app: dialog 'Busy' stayed open 4.0s (wait 3s)", f.Message);
        Assert.Equal(Verdict.Fail, j.Verdict);
    }

    [Fact]
    public void A_do_dialog_must_be_answered_and_close()
    {
        // 答えて 0.2 秒で閉じた: 合格
        Assert.Equal(Verdict.Pass, Judge.Run(Record(null, 6, Sym(1, 2, "Notice", "idle"), Answer(1.1), Sym(1.3, 3, null, "idle")), Model(), "h").Verdict);
        // 答えなかった(3 秒開いていた)
        var j1 = Judge.Run(Record(null, 6, Sym(1, 2, "Notice", "idle"), Sym(4, 3, null, "idle")), Model(), "h");
        Assert.Contains(j1.AllFindings, f => f.Message == "app: dialog 'Notice' was not answered (open 3.0s)");
        // 答えが失敗した(失敗は action-failed でなく dialog の指摘)
        var j2 = Judge.Run(Record(null, 6, Sym(1, 2, "Notice", "idle"), Answer(1.5, ok: false, error: "element not found: noticeLater"), Sym(4, 3, null, "idle")), Model(), "h");
        Assert.Contains(j2.AllFindings, f => f.Message == "app: answer click noticeLater to dialog 'Notice' failed: element not found: noticeLater");
        Assert.DoesNotContain(j2.AllFindings, f => f.Kind == "action-failed");
        // 答えても閉じなかった
        var j3 = Judge.Run(Record(null, 6, Sym(1, 2, "Notice", "idle"), Answer(1.1), Sym(4, 3, null, "idle")), Model(), "h");
        Assert.Contains(j3.AllFindings, f => f.Message == "app: dialog 'Notice' still open 2.9s after the answer click noticeLater");
    }

    [Fact]
    public void A_do_dialog_appearing_more_than_max_times_is_a_dialog_finding()
    {
        var j = Judge.Run(Record(null, 8,
            Sym(1, 2, "Notice", "idle"), Answer(1.1), Sym(1.2, 3, null, "idle"),
            Sym(2, 4, "Notice", "idle"), Answer(2.1), Sym(2.2, 5, null, "idle"),
            Sym(3, 6, "Notice", "idle"), Sym(3.2, 7, null, "idle")), Model(), "h");
        var f = Assert.Single(j.AllFindings, x => x.Kind == "dialog");
        Assert.Equal("app: dialog 'Notice' appeared 3 times (max 2); the rest were not answered", f.Message);
    }

    [Fact]
    public void A_scenario_can_switch_handling_off()
    {
        var def = new ScenarioDef
        {
            Schema = 1, Scenario = "s1", Steps = [new StepDef { On = "app", Wait = "1s" }],
            Setup = new SetupDef { Dialogs = new() { ["app"] = new() { ["Toast"] = new DialogHandleDef { Off = true } } } },
        };
        var j = Judge.Run(Record(def, 6, Sym(1, 2, "Toast", "idle"), Sym(4, 3, null, "idle")), Model(), "h");
        Assert.Contains(j.AllFindings, f => f.Kind == "undefined");
    }

    [Fact]
    public void A_reach_waits_longer_while_a_wait_dialog_is_open()
    {
        // within 2s。Busy が 1〜3 秒に開いていたので期限は 2 + 2 = 4 秒(から測る)。3.5 秒に Done
        var step = new StepDef { On = "app", Reach = new ReachDef { State = "Done", Within = "2s" } };
        var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = [step] };
        var j = Judge.Run(Record(def, 6, Sym(1, 2, "Busy", "idle"), Sym(3, 3, null, "idle"), Sym(3.5, 4, null, "done")), Model(), "h");
        Assert.Equal(Verdict.Pass, j.Verdict);

        // 扱いが無ければ 2 秒で届かない。文に延ばした時間は出ない
        var plain = Model();
        plain.Terminals["app"].Dialogs.Clear();
        var k = Judge.Run(Record(def, 6, Sym(1, 2, "Busy", "idle"), Sym(3, 3, null, "idle"), Sym(3.5, 4, null, "done")), plain, "h");
        Assert.Contains(k.AllFindings, f => f.Kind == "unreached" && f.Message.StartsWith("app did not reach Done within 2s (was"));

        // 届かなかったときは延ばした時間を文に出す
        var n = Judge.Run(Record(def, 8, Sym(1, 2, "Busy", "idle"), Sym(3, 3, null, "idle")), Model(), "h");
        Assert.Contains(n.AllFindings, f => f.Kind == "unreached" && f.Message.StartsWith("app did not reach Done within 2s (+2.0s while a wait dialog was open)"));
    }

    [Fact]
    public void A_handled_dialog_is_invisible_to_state_matching_unless_a_state_names_it()
    {
        var model = Model();
        var handles = DialogHandles.Effective(model, null, null, "app");
        var st = new TermState();
        st.Apply(new StateSymbol { Kind = SymbolKind.Full, Time = T0, Terminal = "app", Seq = 1, Screen = "Main", Dialog = "Notice", Values = new Dictionary<string, JsonNode?> { ["status.text"] = "done" } });
        var view = DialogHandles.MatchView(model.Terminals["app"], handles, st);
        Assert.Null(view.Dialog);
        Assert.Equal("Notice", view.HandledDialog);
        Assert.Equal("Main", Evaluator.MatchState(model.Terminals["app"], view));

        // 状態がそのダイアログを書いていれば見える
        model.Terminals["app"].States["Noticed"] = new StateDef { Screen = "Main", Dialog = "Notice" };
        Assert.Equal("Notice", DialogHandles.MatchView(model.Terminals["app"], handles, st).Dialog);
        // 扱いの無いダイアログは見える
        Assert.Equal("Notice", DialogHandles.MatchView(model.Terminals["app"], [], st).Dialog);
    }

    [Fact]
    public void A_reach_is_met_while_a_handled_dialog_is_open()
    {
        // Done の値が来たときお知らせ(do)が開いていても、Done に届いている(閉じるまで待たない)
        var step = new StepDef { On = "app", Reach = new ReachDef { State = "Done", Within = "1s" } };
        var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = [step] };
        var j = Judge.Run(Record(def, 6, Sym(0.5, 2, "Notice", "done"), Answer(0.6), Sym(1.8, 3, null, "done")), Model(), "h");
        Assert.DoesNotContain(j.AllFindings, f => f.Kind == "unreached");
    }
}
