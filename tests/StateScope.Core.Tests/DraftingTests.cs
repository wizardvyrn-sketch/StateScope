using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Drafting;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>1.48A(spec 06 §6.8): 操作の記録からシナリオの下書き。イベントの形は試作 S-12 の手での操作の記録に合わせた(値は作り話)。</summary>
public class DraftingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(9));

    private static Operation Op(int ms, string kind, string el = "", string ctrl = "", string name = "", string value = "", string owner = "", string term = "t") =>
        new(T0.AddMilliseconds(ms), term, kind, el, ctrl, name, value, owner.Length == 0 ? el : owner);

    private static List<string> Show(List<DraftItem> items) =>
        items.Select(i => i.Action is null ? $"# {i.Comment}" : $"{i.Action} {i.Element}{(i.Text is null ? "" : $" = {i.Text}")}").ToList();

    [Fact]
    public void Wpf_typing_buttons_lists_and_dialogs_become_steps()
    {
        var ops = new List<Operation>
        {
            Op(0, "value", "txtName", "Edit", value: "S"), Op(120, "value", "txtName", "Edit", value: "Sa"), Op(240, "value", "txtName", "Edit", value: "Sam"),
            Op(900, "isSelected", "", "ListItem", "Two", "True", "lstItems"), Op(903, "selected", "", "ListItem", "Two", owner: "lstItems"),
            Op(905, "selected", "", "ListItem", "Two", owner: "lstItems"),
            Op(2000, "invoked", "btnSave", "Button"),
            // ダイアログを開くボタン: Invoked はダイアログの開始より遅れて届き、重複する
            Op(3000, "we:dialogStart", "", "role 9", "Confirm"), Op(3005, "invoked", "btnDialog", "Button"), Op(3030, "invoked", "btnDialog", "Button"),
            Op(3020, "we:focus", "1", "role 43", "OK"), Op(4000, "we:state", "1", "role 43", "OK", "state=0x10010C"), Op(4100, "we:dialogEnd"),
            Op(5000, "isSelected", "rbTwo", "RadioButton", "Two", "True"), Op(5001, "isSelected", "rbOne", "RadioButton", "One", "False"),
            Op(6000, "toggle", "chkAgree", "CheckBox", value: "1"), Op(6020, "toggle", "chkAgree", "CheckBox"),
        };

        Assert.Equal(new[]
        {
            "type txtName = Sam", "select lstItems = Two", "click btnSave", "click btnDialog", "# dialog opened: 'Confirm'",
            "# dialog closed with 'OK'", "click rbTwo", "click chkAgree",
        }, Show(OperationRules.Steps(ops)));
    }

    [Fact]
    public void WinForms_buttons_checks_combos_and_enter_on_a_dialog()
    {
        var ops = new List<Operation>
        {
            Op(0, "we:value", "txtName", "role 42", value: "A"), Op(5, "value", "txtName", "Edit", value: "A"), Op(100, "we:value", "txtName", "role 42", value: "Ab"),
            // チェック: 押した瞬間(PRESSED つき)→ CHECKED が 2 回
            Op(1000, "we:state", "chkAgree", "role 44", "Agree", "state=0x10000C"), Op(1100, "we:state", "chkAgree", "role 44", "Agree", "state=0x100014"),
            Op(1101, "we:state", "chkAgree", "role 44", "Agree", "state=0x100014"), Op(1102, "we:name", "chkAgree", "role 44", "Agree"),
            // コンボ: 開いた一覧でマウスを動かすと選択が変わる。閉じたときの値で 1 つ
            Op(2000, "expand", "cmbKind", "ComboBox", value: "1"), Op(2100, "we:selection", "", "role 34", "B", owner: "cmbKind"),
            Op(2200, "we:selection", "", "role 34", "C", owner: "cmbKind"), Op(2300, "we:selection", "", "role 34", "B", owner: "cmbKind"),
            Op(2400, "we:value", "cmbKind", "role 46", value: "B"), Op(2410, "expand", "cmbKind", "ComboBox", value: "0"),
            Op(2420, "selected", "", "ListItem", "B", owner: "cmbKind"),
            Op(3000, "we:selection", "", "role 34", "Two", owner: "lstItems"),
            Op(4000, "we:state", "rbTwo", "role 45", "Two", "state=0x100004"), Op(4090, "we:state", "rbTwo", "role 45", "Two", "state=0x100014"),
            Op(4091, "we:state", "rbOne", "role 45", "One", "state=0x100000"),
            // ボタン: マウスは PRESSED と名前の変化、Enter は名前の変化だけ
            Op(5000, "we:state", "btnSave", "role 43", "Save", "state=0x10000C"), Op(5080, "we:name", "btnSave", "role 43", "Save"),
            Op(6000, "we:name", "btnDialog", "role 43", "Dialog"), Op(6010, "we:dialogStart", "", "role 9", "Confirm"),
            Op(6020, "we:focus", "1", "role 43", "OK"), Op(7000, "we:focus", "2", "role 43", "Cancel"), Op(7100, "we:dialogEnd"),
        };

        Assert.Equal(new[]
        {
            "type txtName = Ab", "click chkAgree", "select cmbKind = B", "select lstItems = Two", "click rbTwo", "click btnSave",
            "click btnDialog", "# dialog opened: 'Confirm'", "# dialog closed (focused button 'Cancel': Enter, or Esc / the close box)",
        }, Show(OperationRules.Steps(ops)));
    }

    [Fact]
    public void A_wpf_button_that_leaves_the_screen_is_found_from_the_focus()
    {
        var ops = new List<Operation>
        {
            Op(0, "focus", "btnNew", "Button", "新規"), Op(150, "invoked", "", "Window", "受付 - 入力"),   // 人の押し方: フォーカス → Invoked(送り主は窓)
            Op(5000, "invoked", "", "Window", "受付 - ホーム"),                                              // フォーカスの移らない押し方
        };
        Assert.Equal(new[] { "click btnNew", "# a button was pressed but cannot be identified (it left the screen; window '受付 - ホーム')" },
            Show(OperationRules.Steps(ops)));
    }

    [Fact]
    public void A_button_without_an_AutomationId_is_named_by_its_Name()
    {
        var items = OperationRules.Steps([Op(0, "invoked", "", "Button", "Save")]);
        Assert.True(items.Single().ByName);
        Assert.Equal("Save", items.Single().Element);
    }

    // ---- 下書き(記録 → draft.yaml) ----

    private static RunEvent Ev(int ms, string ev, string? term = null, JsonObject? data = null, StateSymbol? symbol = null, string? msg = null) =>
        new() { Ev = ev, Rt = T0.AddMilliseconds(ms), Terminal = term, Data = data, Symbol = symbol, Message = msg, Scenario = "observe" };

    private static long _seq;

    private static RunEvent Sym(int ms, string term, string screen, params (string Key, JsonNode? Value)[] values) =>
        Ev(ms, "symbol", term, symbol: new StateSymbol
        {
            Kind = SymbolKind.Full, Time = T0.AddMilliseconds(ms), Terminal = term, Seq = ++_seq, Screen = screen,
            Values = values.ToDictionary(v => v.Key, v => v.Value),
        });

    private static RunEvent Oper(int ms, string term, string kind, string el, string ctrl, string value = "", string name = "") =>
        Ev(ms, "operation", term, new JsonObject { ["at"] = T0.AddMilliseconds(ms), ["kind"] = kind, ["el"] = el, ["ctrl"] = ctrl, ["name"] = name, ["value"] = value, ["owner"] = el });

    private static List<RunEvent> Record() =>
    [
        Ev(0, "run.start", data: new JsonObject { ["runId"] = "20261212-100000" }),
        Ev(10, "scenario.start", data: new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Scenario = "observe", Setup = new SetupDef { Reset = ["reset-db"], Launch = ["server", "display", "reception"] } }) }),
        Sym(100, "reception", "Home", ("btnNew.enabled", true)),
        Sym(110, "display", "Board", ("lstWaiting.count", 0), ("lblStatus.text", "接続中")),
        Ev(2000, "observe.start", data: new JsonObject { ["states"] = new JsonObject { ["reception"] = "Home", ["display"] = "Empty", ["server"] = null } }),
        Oper(3000, "reception", "invoked", "btnNew", "Button"),
        Sym(3600, "reception", "Edit", ("btnBack.enabled", true)),
        Oper(5000, "reception", "value", "txtName", "Edit", "Tes"),
        Oper(5200, "reception", "value", "txtName", "Edit", "Test Taro"),
        Ev(6000, "mark", msg: "submit now"),
        Oper(7000, "reception", "invoked", "btnSubmit", "Button"),
        Sym(7400, "reception", "Done", ("lblNumber.value", "A0001")),
        Sym(8900, "display", "Board", ("lstWaiting.count", 1), ("lblStatus.text", "接続中")),
        Oper(10000, "reception", "invoked", "btnUnknown", "Button"),
        Sym(10300, "reception", "Other"),
        Ev(12000, "teardown.start"),
    ];

    [Fact]
    public void A_draft_has_the_operations_with_the_states_they_reached()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var r = Drafter.Draft(Record(), d, "my-draft");

        Assert.Empty(r.Notes);
        Assert.Equal(5, r.Operations);
        var lines = r.Yaml.Split('\n').Select(l => l.Trim()).ToList();
        Assert.Contains("scenario: my-draft", lines);
        Assert.Contains("reset: [reset-db]", lines);
        Assert.Contains("launch: [server, display, reception]", lines);
        Assert.Contains("- { on: display, reach: { state: Empty, within: 10s } }", lines);
        Assert.Contains("- { on: reception, reach: { state: Home, within: 10s } }", lines);
        Assert.Contains("- { on: reception, do: { click: btnNew }, reach: { state: Editing, within: 3s } }", lines);
        Assert.Contains("- { on: reception, do: { type: { txtName: \"Test Taro\" } } }", lines);
        Assert.Contains("# mark: submit now", lines);
        Assert.Contains("- { on: reception, do: { click: btnSubmit }, reach: { state: Sent, within: 3s } }", lines);
        Assert.Contains("- { reach: { terminal: display, state: Listing, within: 4s } }", lines);  // 1.9 秒後 → 2 倍を切り上げ
        Assert.Contains(lines, l => l.StartsWith("- { on: reception, do: { click: btnUnknown } }   # after this: screen 'Other' (no model state)", StringComparison.Ordinal));
        Assert.Equal(7, r.Steps);

        // 書き出した下書きは定義として読める(手順の数も同じ)
        var parsed = Yaml.Parse<ScenarioDef>(r.Yaml, "draft.yaml");
        Assert.Equal(7, parsed.Steps.Count);
        Assert.Equal("Test Taro", parsed.Steps[3].Do!.Type!["txtName"]);
    }

    [Fact]
    public void A_record_without_operations_gives_an_empty_draft_and_a_note()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var r = Drafter.Draft(Record().Where(e => e.Ev != "operation").ToList(), d);
        Assert.Equal("draft-20261212-100000", r.Scenario);
        Assert.Contains(r.Notes, n => n.StartsWith("no operations were recorded", StringComparison.Ordinal));
        Assert.Equal(2, r.Steps); // 最初の到達だけ
    }

    [Fact]
    public void The_draft_command_writes_the_draft_again_from_a_record()
    {
        var dir = Path.Combine(Path.GetTempPath(), "statescope-draft-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllLines(Path.Combine(dir, "events.jsonl"), Record().Select(RecordJson.Serialize));
            var o = new StringWriter();
            int code = StateScope.Host.Cli.Run(["draft", dir, "--defs", CliTests.SampleDefs(), "--name", "again"], o, new StringWriter());
            Assert.Equal(0, code);
            Assert.Contains("draft: 7 step(s) from 5 operation event(s)", o.ToString());
            Assert.Contains("scenario: again", File.ReadAllText(Path.Combine(dir, "draft.yaml")));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Theory]
    [InlineData(0, "3s")]
    [InlineData(1400, "3s")]
    [InlineData(1600, "4s")]
    [InlineData(4100, "9s")]
    public void Within_is_twice_the_measured_time_rounded_up_with_a_minimum(int ms, string expected) =>
        Assert.Equal(expected, Drafter.Within(TimeSpan.FromMilliseconds(ms)));

    [Fact]
    public void Names_and_values_are_quoted_for_yaml()
    {
        Assert.Equal("btnNew", Drafter.Key("btnNew"));
        Assert.Equal("\"yes\"", Drafter.Key("yes"));
        Assert.Equal("\"保存\"", Drafter.Key("保存"));
        Assert.Equal("\"a \\\"b\\\"\"", Drafter.Str("a \"b\""));
    }
}
