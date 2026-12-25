using StateScope.Core.Definitions;
using StateScope.Core.Judging;

namespace StateScope.Core.Tests;

/// <summary>
/// 1.38A: WPF の標準コントロールの読み取りの直し(S-9、W-1〜W-3・W-8・W-11)。
/// UIA のパターンを読む部分はエージェントにあり、S-9 の定義(prototype/S9-WpfControls)で確かめる。ここは Core の規則だけ。
/// </summary>
public class WpfControlTests
{
    // S-9 で測った窓のスタイル(style, exStyle)
    [Theory]
    [InlineData(0x96000000L, 0x08080088L, true)]   // コンボの一覧・子メニュー・DatePicker のカレンダー(層あり)
    [InlineData(0x96000000L, 0x08000088L, true)]   // Popup
    [InlineData(0x16CF0000L, 0x00040100L, false)]  // 主ウィンドウ・持ち主のある題名なしの Window
    [InlineData(0x160F0000L, 0x00000100L, false)]  // 枠の無い窓(WindowStyle=None)
    [InlineData(0x94C808CCL, 0x00010101L, false)]  // 標準のダイアログ(#32770)の典型: WS_POPUP だが NOACTIVATE が無い
    public void A_popup_window_has_popup_toolwindow_and_noactivate(long style, long ex, bool popup) =>
        Assert.Equal(popup, WindowKinds.IsPopup(style, ex));

    // ---- 1.39A: expand / collapse / addSelect(W-6・W-7) ----

    [Fact]
    public void Expand_collapse_and_addSelect_are_read_and_labelled()
    {
        var s = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: w
            steps:
              - { on: app, do: { expand: nodeFruits, select: { tree: "Fruits > Apple" }, addSelect: { lstMulti: Three }, click: btn, collapse: exp } }
            """, "scenarios/w.yaml");
        var d = s.Steps[0].Do!;
        Assert.Equal("nodeFruits", d.Expand);
        Assert.Equal("exp", d.Collapse);
        Assert.Equal("Three", d.AddSelect!["lstMulti"]);
        Assert.True(d.HasElementAction);
        var label = Judge.Label(s.Steps[0]);
        Assert.Contains("app: expand nodeFruits", label);
        Assert.Contains("app: addSelect lstMulti=Three", label);
        Assert.Contains("app: collapse exp", label);
    }

    [Fact]
    public void AddSelect_is_uia_only_and_expand_is_not_for_other_terminals()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var s = d.Scenarios.First(x => x.Setup.Launch.Contains("reception"));
        s.Steps.AddRange(
        [
            new StepDef { On = "reception", Do = new ActionDef { Expand = "grpMemo" } },                          // 単独でよい
            new StepDef { On = "reception", Do = new ActionDef { AddSelect = new() { ["lstWaiting"] = "A0001" } } },
            new StepDef { On = "admin", Do = new ActionDef { AddSelect = new() { ["menu"] = "x" }, Collapse = "menu" } }, // web: collapse は 1.69A からよい
            new StepDef { On = "reception", Do = new ActionDef { Probe = "x", Expand = "grpMemo" } },             // プローブと混ぜた
        ]);
        int n = s.Steps.Count;
        var errors = d.Validate().Where(e => e.StartsWith($"scenarios/{s.Scenario}")).ToList();
        string Step(int fromEnd) => $"scenarios/{s.Scenario}: step {n - fromEnd}"; // 0 = 最後のステップ
        Assert.DoesNotContain(errors, e => e.StartsWith(Step(3) + ":") || e.StartsWith(Step(2) + ":"));
        Assert.Equal([$"{Step(1)}: addSelect works only on uia terminals ('admin' is web)"], errors.Where(e => e.StartsWith(Step(1) + ":")));
        Assert.Contains(errors, e => e.StartsWith(Step(0) + ": write probe alone"));
    }

    // ---- 1.40A: itemName / cell(W-9・W-10) ----

    [Fact]
    public void ItemName_and_cell_are_read_from_screens()
    {
        var sd = Yaml.Parse<ScreensDef>("""
            schema: 1
            terminal: app
            elements:
              gridT:     { id: grid, itemName: text }
              qtyBanana: { id: grid, itemName: text, cell: { row: Banana, column: Qty } }
              doneFirst: { id: grid, cell: { row: "0", column: "2" } }
            """, "screens/app.yaml");
        Assert.Equal("text", sd.Elements["gridT"].ItemName);
        Assert.Equal("Banana", sd.Elements["qtyBanana"].Cell!.Row);
        Assert.Equal("Qty", sd.Elements["qtyBanana"].Cell!.Column);
        Assert.Equal("2", sd.Elements["doneFirst"].Cell!.Column);
    }

    [Fact]
    public void ItemName_and_cell_are_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var rec = d.Screens["reception"].Elements;
        rec["okName"] = new ElementDef { Id = "lstWaiting", ItemName = "text" };
        rec["okCell"] = new ElementDef { Id = "grdTickets", Cell = new CellDef { Row = "0", Column = "Name" } };
        rec["badName"] = new ElementDef { Id = "lstWaiting", ItemName = "content" };
        rec["noColumn"] = new ElementDef { Id = "grdTickets", Cell = new CellDef { Row = "0" } };
        rec["cellAll"] = new ElementDef { Id = "grdTickets", All = true, Cell = new CellDef { Row = "0", Column = "1" } };
        d.Screens["admin"].Elements["webCell"] = new ElementDef { Css = "table", ItemName = "text", Cell = new CellDef { Row = "0", Column = "1" } };
        var errors = d.Validate();
        Assert.DoesNotContain(errors, e => e.Contains("'okName'") || e.Contains("'okCell'"));
        Assert.Contains("screens/reception: element 'badName': itemName must be text", errors);
        Assert.Contains("screens/reception: element 'noColumn': cell needs column", errors);
        Assert.Contains("screens/reception: element 'cellAll': cell cannot be combined with all or button", errors);
        Assert.Contains("screens/admin: element 'webCell': itemName works with uia terminals", errors);
        Assert.DoesNotContain(errors, e => e.Contains("'webCell': cell"));   // 1.68A: web の表でも使える
    }
}
