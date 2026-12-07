using System.Text.RegularExpressions;
using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

/// <summary>トップレベルの窓1つ(主ウィンドウの選び方に使う形、1.36A)。Owned は持ち主(Owner)のある窓。</summary>
public sealed record WindowInfo(string Title, string ClassName, bool Owned);

/// <summary>画面判定ルールとダイアログの名前づけ(エージェントが使う純粋関数、2.3-2)。</summary>
public static class ScreenResolver
{
    /// <summary>上から順に調べ、最初に当てはまった画面 ID。無ければ null。</summary>
    public static string? Resolve(IReadOnlyList<ScreenRule> rules, string? title, string? url, Func<string, bool> exists)
    {
        foreach (var r in rules)
        {
            if (r.Title is not null && (title is null || !Regex.IsMatch(title, r.Title))) continue;
            if (r.Url is not null && (url is null || !Regex.IsMatch(url, r.Url))) continue;
            if (!r.Exists.All(exists)) continue;
            return r.Id;
        }
        return null;
    }

    /// <summary>
    /// 主ウィンドウを選ぶ(1.36A、X-2、[仮案-63])。<paramref name="wins"/> は対象のプロセスの表示中のトップレベルの窓(補助ウィンドウを除いたもの、
    /// EnumWindows の順)、<paramref name="current"/> は今の主ウィンドウの位置(無ければ -1)。返すのは位置、選べなければ -1。
    /// 規則があれば、当てはまる持ち主の無い窓だけ(今の主ウィンドウが当てはまる間はそれを保つ)。
    /// 規則が無ければ、持ち主の無い窓のうち題名のあるもの、無ければ題名の無いもの。今の主ウィンドウは、題名があるか、
    /// 題名のある候補が無い間は保つ(題名の無い窓で始まり、後から題名のある窓が出たら乗り換える。ほかの題名のある窓が手前に出ても乗り換えない)。
    /// </summary>
    public static int MainWindow(IReadOnlyList<WindowInfo> wins, MainWindowRule? rule, int current = -1)
    {
        bool Ok(int i) => !wins[i].Owned && (rule is null || Fits(rule, wins[i]));
        var candidates = Enumerable.Range(0, wins.Count).Where(Ok).ToList();
        if (current >= 0 && current < wins.Count && Ok(current))
        {
            if (rule is not null || wins[current].Title.Length > 0 || !candidates.Any(i => wins[i].Title.Length > 0)) return current;
        }
        if (rule is not null) return candidates.Count > 0 ? candidates[0] : -1;
        foreach (var i in candidates) if (wins[i].Title.Length > 0) return i;
        return candidates.Count > 0 ? candidates[0] : -1;
    }

    private static bool Fits(MainWindowRule r, WindowInfo w) =>
        (r.Title is null || Regex.IsMatch(w.Title, r.Title)) && (r.Class is null || Regex.IsMatch(w.ClassName, r.Class));

    /// <summary>ダイアログの ID。名前づけに当てはまらなければタイトルそのもの。</summary>
    public static string? DialogId(IReadOnlyList<DialogRule> rules, string? title)
    {
        if (title is null) return null;
        foreach (var d in rules)
            if (Regex.IsMatch(title, d.Title)) return d.Id;
        return title;
    }
}

/// <summary>値のマスク(2.3-5): 毎回変わる日時や GUID を固定の文字に置き換え、差分と判定を安定させる。</summary>
public static partial class Masks
{
    public static readonly IReadOnlyList<string> Default = ["datetime", "guid"];

    [GeneratedRegex(@"\b\d{4}[-/]\d{1,2}[-/]\d{1,2}([ T]\d{1,2}:\d{2}(:\d{2}(\.\d+)?)?([+-]\d{2}:?\d{2}|Z)?)?|\b\d{1,2}:\d{2}:\d{2}\b")]
    private static partial Regex DateTime();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex Guid();

    [GeneratedRegex(@"\d")]
    private static partial Regex Digit();

    public static string Apply(string value, IEnumerable<string> masks)
    {
        foreach (var m in masks)
        {
            value = m switch
            {
                "datetime" => DateTime().Replace(value, "<datetime>"),
                "guid" => Guid().Replace(value, "<guid>"),
                "digits" => Digit().Replace(value, "#"),
                _ => value,
            };
        }
        return value;
    }
}
