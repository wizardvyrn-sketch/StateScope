using System.Text.Json.Nodes;
using StateScope.Core;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

public class SymbolDiffTests
{
    private static Dictionary<string, JsonNode?> Values(params (string Key, JsonNode? Value)[] items) =>
        items.ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);

    [Fact]
    public void Unchanged_values_are_not_sent()
    {
        var prev = Values(("btnSubmit.enabled", true), ("lblOrderNo.value", "A0041"));
        var curr = Values(("btnSubmit.enabled", true), ("lblOrderNo.value", "A0041"));

        Assert.Empty(SymbolDiff.Compute(prev, curr));
    }

    [Fact]
    public void Changed_and_new_values_are_sent()
    {
        var prev = Values(("btnSubmit.enabled", true), ("lblOrderNo.value", "A0041"));
        var curr = Values(("btnSubmit.enabled", false), ("lblOrderNo.value", "A0041"), ("lstCalls.count", 1));

        var diff = SymbolDiff.Compute(prev, curr);

        Assert.Equal(2, diff.Count);
        Assert.False(diff["btnSubmit.enabled"]!.GetValue<bool>());
        Assert.Equal(1, diff["lstCalls.count"]!.GetValue<int>());
    }

    [Fact]
    public void Removed_value_is_sent_as_null()
    {
        var prev = Values(("dlgError.visible", true));
        var curr = Values();

        var diff = SymbolDiff.Compute(prev, curr);

        Assert.True(diff.ContainsKey("dlgError.visible"));
        Assert.Null(diff["dlgError.visible"]);
    }

    [Fact]
    public void Number_and_string_with_same_text_differ()
    {
        var prev = Values(("lstCalls.count", "1"));
        var curr = Values(("lstCalls.count", 1));

        Assert.Single(SymbolDiff.Compute(prev, curr));
    }
}

public class SequenceTrackerTests
{
    [Fact]
    public void Diff_before_any_full_needs_full()
    {
        var t = new SequenceTracker();
        Assert.Equal(SequenceCheck.NeedFull, t.Accept("reception", 1, SymbolKind.Diff));
    }

    [Fact]
    public void Consecutive_diffs_are_ok_and_a_gap_needs_full()
    {
        var t = new SequenceTracker();
        Assert.Equal(SequenceCheck.Ok, t.Accept("reception", 10, SymbolKind.Full));
        Assert.Equal(SequenceCheck.Ok, t.Accept("reception", 11, SymbolKind.Diff));
        Assert.Equal(SequenceCheck.Duplicate, t.Accept("reception", 11, SymbolKind.Diff));
        Assert.Equal(SequenceCheck.NeedFull, t.Accept("reception", 13, SymbolKind.Diff));

        // 全体を受け取れば、そこから続けられる
        Assert.Equal(SequenceCheck.Ok, t.Accept("reception", 14, SymbolKind.Full));
        Assert.Equal(SequenceCheck.Ok, t.Accept("reception", 15, SymbolKind.Diff));
    }

    [Fact]
    public void Terminals_are_tracked_separately()
    {
        var t = new SequenceTracker();
        t.Accept("reception", 1, SymbolKind.Full);
        Assert.Equal(SequenceCheck.NeedFull, t.Accept("display", 2, SymbolKind.Diff));
        Assert.Equal(SequenceCheck.Ok, t.Accept("reception", 2, SymbolKind.Diff));
    }
}

public class SymbolJsonTests
{
    [Fact]
    public void Round_trip_keeps_envelope_and_values()
    {
        var symbol = new StateSymbol
        {
            Kind = SymbolKind.Diff,
            Time = new DateTimeOffset(2026, 12, 5, 21, 3, 11, 204, TimeSpan.FromHours(9)),
            Terminal = "reception",
            Seq = 42,
            Screen = "OrderDone",
            Dialog = null,
            Values = new Dictionary<string, JsonNode?>
            {
                ["btnSubmit.enabled"] = false,
                ["lblOrderNo.value"] = "A0042",
            },
        };

        var json = SymbolJson.Serialize(symbol);
        var back = SymbolJson.Deserialize(json);

        Assert.Contains("\"kind\":\"diff\"", json);
        Assert.Contains("\"term\":\"reception\"", json);
        Assert.Equal(symbol.Time, back.Time);
        Assert.Equal(42, back.Seq);
        Assert.Equal("OrderDone", back.Screen);
        Assert.Null(back.Dialog);
        Assert.Equal("A0042", back.Values["lblOrderNo.value"]!.GetValue<string>());
        Assert.False(back.Values["btnSubmit.enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void Verdict_is_written_as_short_name()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Verdict.NeedsReview, SymbolJson.Options);
        Assert.Equal("\"review\"", json);
    }
}
