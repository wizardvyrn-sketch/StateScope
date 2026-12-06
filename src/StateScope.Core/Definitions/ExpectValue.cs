using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StateScope.Core.Definitions;

/// <summary>
/// 値の比較方法(2.3-5): 完全一致 / パターン / 無視 / 範囲、ほかに含む・含まない・重複・空。
/// YAML ではスカラーを書くと完全一致(<c>btnNew.enabled: true</c>)、対応を書くと各項目(<c>{ pattern: "^A\d{4}$" }</c>)。
/// 比較は文字列で行う(真偽は "true"/"false"、数は不変カルチャの表記)。リストに対する min / max は件数。
/// </summary>
public sealed class ExpectValue
{
    /// <summary>完全一致(文字列として)。</summary>
    public string? Equal { get; set; }

    /// <summary>値が null(要素が無い)であること。</summary>
    public bool IsNull { get; set; }

    public string? Pattern { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }

    /// <summary>何でもよい(比べない)。</summary>
    public bool Ignore { get; set; }

    /// <summary>リストがこの項目を含む / 文字列がこの部分を含む。</summary>
    public string? Contains { get; set; }

    public string? NotContains { get; set; }

    /// <summary>リストに重複が「ある」(true)/「ない」(false)。</summary>
    public bool? Duplicates { get; set; }

    /// <summary>空(null、空文字、空リスト)である(true)/ でない(false)。</summary>
    public bool? Empty { get; set; }

    /// <summary>
    /// リストの完全一致(1.15A、G-9): 項目と順序がこのとおり。YAML ではリストをそのまま書く(<c>lstWaiting.items: [A0001, A0002]</c>)。
    /// 空のリスト <c>[]</c> は「項目が無い」(null も空とみなす)。
    /// </summary>
    public List<string>? List { get; set; }

    public static ExpectValue Exactly(string? value) => value is null ? new() { IsNull = true } : new() { Equal = value };

    public bool Matches(JsonNode? actual)
    {
        if (Ignore) return true;
        if (IsNull && actual is not null) return false;
        if (Equal is not null && Text(actual) != Equal) return false;
        if (Pattern is not null)
        {
            var text = Text(actual);
            if (text is null || !Regex.IsMatch(text, Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) return false;
        }
        if (Min is not null || Max is not null)
        {
            var n = Number(actual);
            if (n is null) return false;
            if (Min is not null && n < Min) return false;
            if (Max is not null && n > Max) return false;
        }
        if (Contains is not null && !ContainsItem(actual, Contains)) return false;
        if (NotContains is not null && ContainsItem(actual, NotContains)) return false;
        if (Duplicates is not null)
        {
            var items = Items(actual);
            bool has = items.Count != items.Distinct(StringComparer.Ordinal).Count();
            if (has != Duplicates) return false;
        }
        if (Empty is not null && IsEmpty(actual) != Empty) return false;
        if (List is not null && !Items(actual).SequenceEqual(List, StringComparer.Ordinal)) return false;
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Ignore) parts.Add("any");
        if (IsNull) parts.Add("null");
        if (Equal is not null) parts.Add($"= {Equal}");
        if (Pattern is not null) parts.Add($"~ /{Pattern}/");
        if (Min is not null) parts.Add($">= {Min}");
        if (Max is not null) parts.Add($"<= {Max}");
        if (Contains is not null) parts.Add($"contains {Contains}");
        if (NotContains is not null) parts.Add($"not contains {NotContains}");
        if (Duplicates is not null) parts.Add(Duplicates.Value ? "has duplicates" : "no duplicates");
        if (Empty is not null) parts.Add(Empty.Value ? "empty" : "not empty");
        if (List is not null) parts.Add($"= [{string.Join(", ", List)}]");
        return string.Join(", ", parts);
    }

    /// <summary>値を比較用の文字列にする。null は null。リストは "," でつなぐ。</summary>
    public static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonArray a => string.Join(",", a.Select(Text)),
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString(CultureInfo.InvariantCulture),
        _ => node.ToJsonString(),
    };

    public static List<string> Items(JsonNode? node) => node switch
    {
        JsonArray a => a.Select(x => Text(x) ?? "").ToList(),
        null => new(),
        _ => new() { Text(node) ?? "" },
    };

    private static double? Number(JsonNode? node)
    {
        if (node is JsonArray a) return a.Count;
        var text = Text(node);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static bool ContainsItem(JsonNode? node, string item) => node switch
    {
        null => false,
        JsonArray a => a.Any(x => Text(x) == item),
        _ => (Text(node) ?? "").Contains(item, StringComparison.Ordinal),
    };

    private static bool IsEmpty(JsonNode? node) => node switch
    {
        null => true,
        JsonArray a => a.Count == 0,
        _ => string.IsNullOrEmpty(Text(node)),
    };
}
