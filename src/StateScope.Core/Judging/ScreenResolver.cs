using System.Text.RegularExpressions;
using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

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
