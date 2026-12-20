using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>
/// 1.37A: モーダルとダイアログ(X-3 ダイアログの見分け、X-4 in、X-9 ふさがり、X-10 標準のダイアログのボタン)。
/// エージェントの Win32 / UIA の部分は S-8 とサンプルで確かめる。ここは Core の規則(名前づけ・検証・判定)だけ。
/// </summary>
public class ModalTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 23, 0, 0, TimeSpan.FromHours(9));

    // ---- X-3: ダイアログの名前づけ ----

    private static readonly List<DialogRule> Rules =
    [
        new() { Id = "AmountWarning", Class = "^#32770$", Text = "too large" },
        new() { Id = "AnyStandard", Title = "^$", Class = "^#32770$" },
        new() { Id = "ErrorDialog", Title = "^Error$" },
    ];

    [Fact]
    public void A_dialog_is_named_by_title_class_and_text_together()
    {
        Assert.Equal("AmountWarning", ScreenResolver.DialogFor(Rules, new DialogWindow("", "#32770", () => "Amount too large")));
        Assert.Equal("AnyStandard", ScreenResolver.DialogFor(Rules, new DialogWindow("", "#32770", () => "Really?")));
        Assert.Equal("ErrorDialog", ScreenResolver.DialogFor(Rules, new DialogWindow("Error", "HwndWrapper[app;;1]", () => "")));
    }

    [Fact]
    public void An_unmatched_untitled_window_is_named_by_its_class_without_the_changing_part()
    {
        Assert.Equal("untitled HwndWrapper", ScreenResolver.DialogFor(Rules, new DialogWindow("", "HwndWrapper[S8Target;;3e3d2173-ad50]", () => "")));
        Assert.Equal("Settings", ScreenResolver.DialogFor(Rules, new DialogWindow("Settings", "HwndWrapper[x]", () => "")));
        // web(題名だけ)は今までどおり: 当たらなければ表示文そのもの
        Assert.Equal("", ScreenResolver.DialogId([], ""));
        Assert.Null(ScreenResolver.DialogId(Rules, null));
    }

    [Fact]
    public void The_body_text_is_read_only_when_a_rule_needs_it()
    {
        int reads = 0;
        var w = new DialogWindow("Error", "HwndWrapper[a]", () => { reads++; return ""; });
        Assert.Equal("ErrorDialog", ScreenResolver.DialogFor([new DialogRule { Id = "ErrorDialog", Title = "^Error$" }], w));
        Assert.Equal(0, reads);
        ScreenResolver.DialogFor(Rules, new DialogWindow("", "#32770", () => { reads++; return "x"; }));
        Assert.Equal(1, reads); // 2 つの規則が text を見ても 1 回だけ(AnyStandard は text を見ない)
    }

    // ---- 定義と検証(X-3 / X-4 / X-10) ----

    [Fact]
    public void Screens_read_the_new_dialog_and_element_items()
    {
        var scr = Yaml.Parse<ScreensDef>("""
            schema: 1
            terminal: reception
            dialogs:
              - { id: AmountWarning, class: '^#32770$', text: too large }
            elements:
              warnOk: { button: 2, in: AmountWarning }
              dlgName: { id: uDlgName, in: AmountWarning }
            """, "screens/reception.yaml");
        Assert.Null(scr.Dialogs[0].Title);
        Assert.Equal("too large", scr.Dialogs[0].Text);
        Assert.Equal(2, scr.Elements["warnOk"].Button);
        Assert.Equal("AmountWarning", scr.Elements["warnOk"].In);
        Assert.Equal("AmountWarning", scr.Elements["dlgName"].In);
    }

    [Fact]
    public void Validation_checks_dialog_rules_in_and_button()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var uia = d.System.Terminals.First(t => t.Value.Adapter == "uia").Key;
        var web = d.System.Terminals.First(t => t.Value.Adapter == "web").Key;
        d.Screens[uia] = new ScreensDef
        {
            Schema = 1, Terminal = uia,
            Dialogs = [new() { Id = "Empty" }, new() { Id = "Bad", Class = "([" }, new() { Id = "Warn", Class = "^#32770$" }],
            Elements = new()
            {
                ["noDialog"] = new() { Id = "x", In = "Nope" },
                ["okBtn"] = new() { Button = 2, In = "Warn" },              // win32Dialogs が無い
                ["lonely"] = new() { Button = 1 },                          // in が無い
                ["mixed"] = new() { Button = 6, In = "Warn", Id = "yes" },  // id と一緒
                ["zero"] = new() { Button = 0, In = "Warn" },
            },
        };
        d.Screens[web] = new ScreensDef { Schema = 1, Terminal = web, Dialogs = [new() { Id = "W", Text = "x" }], Elements = new() { ["e"] = new() { Css = "#e", In = "W" } } };
        d.System.Terminals[web].Win32Dialogs = true;

        var errors = d.Validate();

        Assert.Contains(errors, e => e.Contains($"screens/{uia}: dialog 'Empty' needs title, class or text"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: dialog 'Bad': class: invalid regex"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: element 'noDialog': in 'Nope' is not a dialog of this terminal"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: element 'okBtn': button needs win32Dialogs: true on terminal '{uia}'"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: element 'lonely': button needs in"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: element 'mixed': button cannot be combined"));
        Assert.Contains(errors, e => e.Contains($"screens/{uia}: element 'zero': button must be a positive control ID"));
        Assert.Contains(errors, e => e.Contains($"screens/{web}: dialog 'W': text works with uia, atspi and android terminals"));   // 1.52A: atspi も本文で当てる
        Assert.Contains(errors, e => e.Contains($"screens/{web}: element 'e': in works with uia, atspi and android terminals"));
        Assert.Contains(errors, e => e.Contains($"system.yaml: terminal '{web}': win32Dialogs works with uia terminals"));

        d.System.Terminals[uia].Win32Dialogs = true;
        Assert.DoesNotContain(d.Validate(), e => e.Contains("'okBtn'"));
    }

    [Fact]
    public void Saving_from_the_desktop_app_keeps_win32Dialogs()
    {
        var edited = new TerminalDef { Agent = "local", Adapter = "uia" };
        var kept = TerminalDef.KeepUnedited(edited, new TerminalDef { Agent = "local", Adapter = "uia", Win32Dialogs = true });
        Assert.True(kept.Win32Dialogs);
    }

    // ---- X-9: ふさがりの間は一致の規則の相手にしない ----

    private const string ModelYaml = """
        schema: 1
        terminals:
          pos:
            states:
              Ready:  { screen: Main }
              Warned: { screen: Main, dialog: AmountWarning }
          db:
            states:
              Up: { expect: { process.state: running } }
        agreements:
          - { name: total, a: pos.total.text, b: db.total, settle: 2s }
        """;

    private static RunEvent Sym(double sec, string term, long seq, string? screen, string? dialog, Dictionary<string, JsonNode?> values) => new()
    {
        Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
        Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = seq, Screen = screen, Dialog = dialog, Values = values },
    };

    private static List<RunEvent> Record(bool blocked)
    {
        var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = [] };
        var posBlocked = new Dictionary<string, JsonNode?> { ["process.state"] = "running", ["total.text"] = "100" };
        if (blocked) posBlocked["ui.blocked"] = true;
        return
        [
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } },
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } },
            Sym(0, "pos", 1, "Main", null, new() { ["process.state"] = "running", ["total.text"] = "100" }),
            Sym(0, "db", 1, null, null, new() { ["process.state"] = "running", ["total"] = "100" }),
            // pos は 1 秒にモーダルでふさがり、値は最後の値(100)のまま。その間に db は 200 になる(古い値どうしを比べると 5 秒食い違う)
            Sym(1, "pos", 2, "Main", "AmountWarning", posBlocked),
            Sym(2, "db", 2, null, null, new() { ["process.state"] = "running", ["total"] = "200" }),
            Sym(7, "pos", 3, "Main", null, new() { ["process.state"] = "running", ["total.text"] = "200" }),
            new() { Ev = "scenario.end", Rt = T0.AddSeconds(8), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } },
        ];
    }

    [Fact]
    public void Held_values_while_blocked_are_not_compared_with_other_terminals()
    {
        var j = Judge.Run(Record(blocked: true), Yaml.Parse<ModelDef>(ModelYaml, "model.yaml"), "h");
        Assert.DoesNotContain(j.AllFindings, f => f.Kind == "agreement");
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Without_the_blocked_mark_the_same_values_are_a_disagreement()
    {
        var j = Judge.Run(Record(blocked: false), Yaml.Parse<ModelDef>(ModelYaml, "model.yaml"), "h");
        Assert.Contains(j.AllFindings, f => f.Kind == "agreement");
    }
}
