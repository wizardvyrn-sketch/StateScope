using System.Text.RegularExpressions;

namespace StateScope.Core.Definitions;

/// <summary>
/// 1.68A([仮案-101]): 一覧・コンボの項目や表の行を、入っている文字から選ぶ条件。完全一致(equal)・部分一致(contains)・正規表現(pattern)・今選ばれている行(selected)。
/// <see cref="Column"/> があれば、表のその列(見出しの文字か 0 からの番号)のセルの文字で見る。
/// </summary>
/// <remarks>
/// 記録・エージェントとのやりとり・操作のラベルでは <c>{column: 番号, contains: A00}</c> の 1 行の文字で持つ(前からある「項目の名前の文字」と同じ場所に入る。
/// 知らない古いエージェントは、その文字の項目を探して見つからないと言う。黙って別の項目を選ばない)。
/// </remarks>
public sealed partial record ItemPick(string Kind, string Value, string? Column = null)
{
    public static readonly string[] Kinds = ["equal", "contains", "pattern", "selected"];

    [GeneratedRegex(@"^\{(?:column: (?<c>.+?), )?(?<k>equal|contains|pattern|selected): (?<v>.*)\}$", RegexOptions.Singleline)] private static partial Regex Form();
    [GeneratedRegex(@"^(?<n>[^\[\]]+)\[(?<p>\{.*\})\]$", RegexOptions.Singleline)] private static partial Regex KeyForm();

    public override string ToString() => $"{{{(Column is null ? "" : $"column: {Column}, ")}{Kind}: {Value}}}";

    /// <summary>1 行の文字から。条件の形でなければ null(ふつうの項目の名前)。</summary>
    public static ItemPick? Parse(string? text) =>
        text is not null && Form().Match(text) is { Success: true } m ? new(m.Groups["k"].Value, m.Groups["v"].Value, m.Groups["c"].Success ? m.Groups["c"].Value : null) : null;

    /// <summary>項目の名前の文字か、条件。名前なら完全一致の条件にする。</summary>
    public static ItemPick Of(string text) => Parse(text) ?? new("equal", text);

    /// <summary>行を添えた要素のキー(<c>btnCancel[{column: 番号, equal: A1}]</c>)。</summary>
    public static string KeyWith(string key, ItemPick? row) => row is null ? key : $"{key}[{row}]";

    public static (string Name, ItemPick? Row) SplitKey(string key) =>
        KeyForm().Match(key) is { Success: true } m && Parse(m.Groups["p"].Value) is { } p ? (m.Groups["n"].Value, p) : (key, null);

    /// <summary>変数を埋める。正規表現の条件では、値を文字どおりに当てるため逃がす。</summary>
    public static string Fill(string raw, Func<string, bool, string> fill) => fill(raw, Parse(raw) is { Kind: "pattern" } || SplitKey(raw).Row is { Kind: "pattern" });

    public bool Matches(string? text) => text is not null && Kind switch
    {
        "equal" => text == Value,
        "contains" => text.Contains(Value, StringComparison.Ordinal),
        "pattern" => Regex.IsMatch(text, Value, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)),
        _ => false,
    };

    /// <summary>
    /// 並びの中から 1 つを選ぶ。当たらない・2 つ以上に当たるなら Index は -1 で、Error に理由(今ある文字を 5 つまで)。
    /// 完全一致だけは、前からの決まりのまま最初の 1 つ(<paramref name="strict"/> なら 2 つ以上は誤り)。
    /// </summary>
    public (int Index, string? Error) Pick(IReadOnlyList<string?> texts, string where, bool strict = false)
    {
        var hits = Enumerable.Range(0, texts.Count).Where(i => Matches(texts[i])).ToList();
        if (hits.Count == 1 || (hits.Count > 1 && Kind == "equal" && !strict)) return (hits[0], null);
        string List(IEnumerable<string?> xs, int n) => string.Join(", ", xs.Take(5).Select(x => $"'{x}'")) + (n > 5 ? ", …" : "");
        return hits.Count > 1
            ? (-1, $"{hits.Count} items match {this} in {where} (one is needed): {List(hits.Select(i => texts[i]), hits.Count)}")
            : (-1, $"no item matches {this} in {where}{(texts.Count == 0 ? " (it has no items)" : $"; items: {List(texts, texts.Count)}")}");
    }

    /// <summary>書き方の誤り。無ければ null。</summary>
    public string? Problem()
    {
        if (Kind == "selected") return Column is null ? null : "selected cannot be combined with column";
        if (Value.Length == 0) return $"{Kind} is empty (it would match anything)";
        if (Column is { } c && (c.Length == 0 || c.Contains(", ", StringComparison.Ordinal))) return $"column '{c}' cannot be used";
        if (Kind != "pattern") return null;
        try { _ = new Regex(Value.Contains("${", StringComparison.Ordinal) ? Regex.Replace(Value, @"\$\{[^}]*\}", "x") : Value); return null; }
        catch (ArgumentException e) { return $"invalid regex: {e.Message}"; }
    }

    /// <summary>YAML の対応表から。知らない項目・条件が 1 つでないものは理由つきの例外。</summary>
    public static ItemPick FromMap(IReadOnlyDictionary<string, string?> map)
    {
        foreach (var k in map.Keys) if (k != "column" && !Kinds.Contains(k)) throw new FormatException($"unknown field '{k}' (use column, equal, contains, pattern or selected)");
        var kinds = map.Keys.Where(k => k != "column").ToList();
        if (kinds.Count != 1) throw new FormatException("write exactly one of equal, contains, pattern or selected");
        if (kinds[0] == "selected" && map["selected"] != "true") throw new FormatException("write selected: true");
        return new(kinds[0], map[kinds[0]] ?? "", map.GetValueOrDefault("column"));
    }
}

/// <summary>1.68A: 選ぶ項目の表(要素 → 項目の名前か条件)。値は <see cref="ItemPick"/> の 1 行の文字。</summary>
public sealed class PickMap : Dictionary<string, string>;

/// <summary>1.68A: ステップの <c>row</c>(表のどの行か)。YAML では対応表で書く。</summary>
public sealed class RowDef
{
    public string? Column { get; set; }
    public string? Equal { get; set; }
    public string? Contains { get; set; }
    public string? Pattern { get; set; }
    public bool Selected { get; set; }

    /// <summary>条件。1 つでなければ null。</summary>
    public ItemPick? ToPick()
    {
        var c = new[] { ("equal", Equal), ("contains", Contains), ("pattern", Pattern), ("selected", Selected ? "true" : null) }.Where(x => x.Item2 is not null).ToList();
        return c.Count == 1 ? new(c[0].Item1, c[0].Item2!, Column) : null;
    }
}
