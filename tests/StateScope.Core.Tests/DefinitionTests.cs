using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;

namespace StateScope.Core.Tests;

public class ExpectValueTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void Scalar_is_exact_match_by_text(string expected, bool actual) =>
        Assert.True(ExpectValue.Exactly(expected).Matches(JsonValue.Create(actual)));

    [Fact]
    public void Pattern_range_contains_duplicates_empty()
    {
        Assert.True(new ExpectValue { Pattern = "^A\\d{4}$" }.Matches("A0042"));
        Assert.False(new ExpectValue { Pattern = "^A\\d{4}$" }.Matches("B0042"));
        Assert.False(new ExpectValue { Pattern = "x" }.Matches(null));
        Assert.True(new ExpectValue { Min = 1 }.Matches(new JsonArray("a")));
        Assert.False(new ExpectValue { Min = 1, Max = 2 }.Matches(3));
        Assert.True(new ExpectValue { Contains = "A1" }.Matches(new JsonArray("A1", "A2")));
        Assert.True(new ExpectValue { NotContains = "A3" }.Matches(new JsonArray("A1", "A2")));
        Assert.True(new ExpectValue { Duplicates = true }.Matches(new JsonArray("A1", "A1")));
        Assert.True(new ExpectValue { Empty = true }.Matches(new JsonArray()));
        Assert.True(new ExpectValue { Ignore = true }.Matches(null));
        Assert.True(new ExpectValue { IsNull = true }.Matches(null));
    }
}

public class YamlTests
{
    [Fact]
    public void Expect_accepts_scalar_and_mapping_forms()
    {
        var m = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              t:
                states:
                  A: { screen: S, expect: { a.enabled: true, b.value: { pattern: "^x", min: 1 }, c.value: ~ } }
            """, "m.yaml");

        var e = m.Terminals["t"].States["A"].Expect;
        Assert.Equal("true", e["a.enabled"].Equal);
        Assert.Equal("^x", e["b.value"].Pattern);
        Assert.Equal(1, e["b.value"].Min);
        Assert.True(e["c.value"].IsNull);
    }

    [Fact]
    public void Unknown_fields_are_errors_with_location()
    {
        var ex = Assert.Throws<DefinitionException>(() => Yaml.Parse<ScenarioDef>("schema: 1\nstesp: []\n", "scenarios/x.yaml"));
        Assert.StartsWith("scenarios/x.yaml:2:", ex.Message);
    }

    [Fact]
    public void Duration_parsing()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(500), Duration.Parse("500ms", default));
        Assert.Equal(TimeSpan.FromSeconds(1.5), Duration.Parse("1.5s", default));
        Assert.Equal(TimeSpan.FromMinutes(2), Duration.Parse("2m", default));
        Assert.False(Duration.TryParse("2 hours", out _));
    }
}

public class ScreenAndMaskTests
{
    [Fact]
    public void First_matching_rule_wins()
    {
        var rules = new List<ScreenRule>
        {
            new() { Id = "Edit", Title = "^受付 - 入力$" },
            new() { Id = "Home", Title = "^受付", Exists = ["btnNew"] },
        };
        Assert.Equal("Edit", ScreenResolver.Resolve(rules, "受付 - 入力", null, _ => true));
        Assert.Equal("Home", ScreenResolver.Resolve(rules, "受付 - ホーム", null, k => k == "btnNew"));
        Assert.Null(ScreenResolver.Resolve(rules, "受付 - ホーム", null, _ => false));
    }

    [Fact]
    public void Dialog_rules_map_titles()
    {
        var rules = new List<DialogRule> { new() { Id = "ErrorDialog", Title = "エラー" } };
        Assert.Equal("ErrorDialog", ScreenResolver.DialogId(rules, "エラー"));
        Assert.Equal("確認", ScreenResolver.DialogId(rules, "確認"));
        Assert.Null(ScreenResolver.DialogId(rules, null));
    }

    [Fact]
    public void Masks_replace_dates_and_guids()
    {
        Assert.Equal("受付 <datetime> id=<guid>",
            Masks.Apply("受付 2026-12-05 21:03:11 id=3f2504e0-4f89-11d3-9a0c-0305e82c3301", Masks.Default));
        Assert.Equal("更新 <datetime>", Masks.Apply("更新 09:15:02", Masks.Default));
        Assert.Equal("A####", Masks.Apply("A0042", ["digits"]));
    }
}
