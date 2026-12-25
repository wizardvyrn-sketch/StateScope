using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;

namespace StateScope.Core.Tests;

/// <summary>1.68A [仮案-101]: 一覧・コンボの項目と表の行を、入っている文字から選ぶ条件。</summary>
public class ItemPickTests
{
    static readonly string?[] Cities = ["東京都", "東京", "大阪府", null, "京都府", "大阪府"];

    [Theory]
    [InlineData("東京", 1)]                                  // 名前の文字は完全一致(部分一致の東京都に当てない)
    [InlineData("大阪府", 2)]                                // 完全一致の重なりは、前からの決まりのまま最初
    [InlineData("{contains: 京都府}", 4)]
    [InlineData("{pattern: ^東京$}", 1)]
    [InlineData("{contains: 東京}", -1)]                      // 2 つに当たる → 誤り
    [InlineData("{pattern: 府$}", -1)]
    [InlineData("{contains: 名古屋}", -1)]
    [InlineData("{unknown: x}", -1)]                          // 条件の形でない → その文字の名前を探す
    public void One_item_is_picked_or_none(string text, int expected) => Assert.Equal(expected, ItemPick.Of(text).Pick(Cities, "cbo").Index);

    [Fact]
    public void Errors_say_what_is_there()
    {
        Assert.Equal("2 items match {contains: 東京} in cbo (one is needed): '東京都', '東京'", ItemPick.Of("{contains: 東京}").Pick(Cities, "cbo").Error);
        Assert.Equal("no item matches {equal: 名古屋} in cbo; items: '東京都', '東京', '大阪府', '', '京都府', …", ItemPick.Of("名古屋").Pick(Cities, "cbo").Error);
        Assert.Contains("it has no items", ItemPick.Of("x").Pick([], "cbo").Error);
        Assert.Equal(-1, new ItemPick("equal", "大阪府", "都市").Pick(Cities, "tbl", strict: true).Index);   // 表の列の値では、同じ値が 2 行あれば誤り
    }

    [Theory]
    [InlineData("equal", "A1", null)] [InlineData("contains", "a, b}: c", "番号")] [InlineData("pattern", @"^\{x\}, (y|z)$", "列 1")] [InlineData("selected", "true", null)] [InlineData("contains", "改\n行", null)]
    public void The_one_line_form_reads_back(string kind, string value, string? column)
    {
        var p = new ItemPick(kind, value, column);
        Assert.Equal(p, ItemPick.Parse(p.ToString()));
        Assert.Equal(("btn", p), ItemPick.SplitKey(ItemPick.KeyWith("btn", p)));
        Assert.Equal(("btn", null), ItemPick.SplitKey("btn"));
    }

    [Fact]
    public void Yaml_takes_names_and_conditions_and_the_record_keeps_them()
    {
        var s = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: s
            steps:
              - { on: a, do: { select: { cbo: { contains: 東京 }, lst: Two, tbl: { column: 番号, equal: 0012 } }, click: btnCancel, row: { column: 番号, pattern: "^${num}$" } } }
            """, "s.yaml");
        var d = s.Steps[0].Do!;
        Assert.Equal([("select", "cbo[{column: 番号, pattern: ^${num}$}]", "{contains: 東京}"), ("select", "lst[{column: 番号, pattern: ^${num}$}]", "Two"), ("select", "tbl[{column: 番号, pattern: ^${num}$}]", "{column: 番号, equal: 0012}"),
            ("click", "btnCancel[{column: 番号, pattern: ^${num}$}]", null)], d.Ordered());
        var back = RecordJson.FromNode<ScenarioDef>(JsonNode.Parse(RecordJson.ToObject(s).ToJsonString()))!;   // 記録の写し(再判定)
        Assert.Equal(d.Ordered(), back.Steps[0].Do!.Ordered());
        Assert.Contains("select cbo={contains: 東京}", Judge.Label(s.Steps[0]));
        var again = Yaml.Parse<ScenarioDef>(Yaml.Serialize(s), "again.yaml");
        Assert.Equal(d.Ordered(), again.Steps[0].Do!.Ordered());
        // 前の版の記録(名前だけ)も読める
        Assert.Equal("Two", RecordJson.FromNode<ActionDef>(JsonNode.Parse("""{"select":{"lst":"Two"}}"""))!.Select!["lst"]);
        foreach (var (bad, why) in new[] { ("{ contain: x }", "unknown field 'contain'"), ("{ contains: x, equal: y }", "exactly one"), ("{ column: c }", "exactly one"), ("{ contains: [a] }", "must be a single value") })
            Assert.Contains(why, Assert.Throws<DefinitionException>(() => Yaml.Parse<ScenarioDef>($"schema: 1\nsteps: [ {{ on: a, do: {{ select: {{ cbo: {bad} }} }} }} ]", "s.yaml")).Message);
    }

    [Fact]
    public void Variables_are_literal_inside_patterns()
    {
        string F(string raw) => ItemPick.Fill(raw, (t, esc) => t.Replace("${v}", esc ? System.Text.RegularExpressions.Regex.Escape("a.b(1)") : "a.b(1)"));
        Assert.Equal(1, ItemPick.Of(F("{pattern: ^${v}$}")).Pick(["aXb(1)", "a.b(1)"], "x").Index);
        Assert.Equal("{contains: a.b(1)}", F("{contains: ${v}}"));
        Assert.Equal(@"btn[{column: c, pattern: a\.b\(1\)}]", F("btn[{column: c, pattern: ${v}}]"));
    }

    static List<string> Validate(string adapter, string elements, string step)
    {
        var dir = Directory.CreateTempSubdirectory("statescope-pick-").FullName;
        try
        {
            foreach (var d in new[] { "scenarios", "model", "secrets", "screens" }) Directory.CreateDirectory(Path.Combine(dir, d));
            File.WriteAllText(Path.Combine(dir, "secrets", "agent.token"), "test-token-not-secret");
            var term = adapter switch { "web" => "launch: { url: 'http://x/' }", "android" => "android: { serial: emulator-5554, package: a.b }", _ => "launch: { path: app }" };
            File.WriteAllText(Path.Combine(dir, "system.yaml"), $"schema: 1\nname: n\nagents: {{ a: {{ address: 'localhost:1' }} }}\nterminals: {{ t: {{ agent: a, adapter: {adapter}, {term} }} }}\n");
            File.WriteAllText(Path.Combine(dir, "model", "m.yaml"), "schema: 1\nterminals: { t: { states: { A: { screen: S } } } }\n");
            File.WriteAllText(Path.Combine(dir, "screens", "t.yaml"), $"schema: 1\nterminal: t\nscreens: [ {{ id: S, exists: [x] }} ]\nelements: {{ {elements} }}\n");
            File.WriteAllText(Path.Combine(dir, "scenarios", "s.yaml"), $"schema: 1\nsteps:\n  - {{ on: t, do: {{ {step} }} }}\n");
            return DefinitionSet.Load(dir).Validate();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Validation_checks_conditions_rows_and_terminals()
    {
        const string El = "st: { css: table, cell: { row: { column: 番号, equal: A1 }, column: 状態 } }, btn: { css: table, cell: { column: 操作 } }";
        Assert.Empty(Validate("web", El, "select: { cbo: { contains: x } }"));
        Assert.Empty(Validate("web", El, "click: btn, row: { column: 番号, equal: '${num}' }"));
        Assert.Empty(Validate("web", El, "click: st, row: { selected: true }"));
        void Bad(string adapter, string el, string step, string why) => Assert.Contains(Validate(adapter, el, step), e => e.Contains(why, StringComparison.Ordinal));
        Bad("web", El, "click: btn", "has a cell without a row");
        Bad("web", El, "click: other, row: { equal: a }", "'other' has no cell");
        Bad("web", El, "click: btn, row: { equal: a, contains: b }", "exactly one of");
        Bad("web", El, "goto: /x, row: { equal: a }", "row needs an element action");
        Bad("web", El, "select: { cbo: { pattern: '(' } }", "invalid regex");
        Bad("web", El, "select: { cbo: { contains: '' } }", "is empty");
        Bad("web", El, "select: { tbl: { selected: true } }", "cannot be used to select");
        Bad("android", "x: { id: x }", "select: { cbo: { contains: x } }", "do not work on android");
        Bad("atspi", "x: { id: x }", "select: { cbo: { column: a, contains: x } }", "column works on uia and web");
        Bad("uia", "st: { css: table, cell: { row: 0, column: 0 } }", "click: x", "css is for web terminals");
        Bad("web", "st: { css: t, cell: { row: { pattern: '[' }, column: a } }", "click: x", "cell row: invalid regex");
        Bad("web", "st: { css: t, cell: { row: 1 } }", "click: x", "cell needs column");
    }
}
