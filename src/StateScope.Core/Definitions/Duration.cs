using System.Globalization;
using System.Text.RegularExpressions;

namespace StateScope.Core.Definitions;

/// <summary>定義ファイルの時間の書き方("500ms", "3s", "1.5s", "2m")を読む。</summary>
public static partial class Duration
{
    [GeneratedRegex(@"^\s*(\d+(?:\.\d+)?)\s*(ms|s|m)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = default;
        if (text is null) return false;
        var m = Pattern().Match(text);
        if (!m.Success) return false;
        double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        value = m.Groups[2].Value switch
        {
            "ms" => TimeSpan.FromMilliseconds(n),
            "s" => TimeSpan.FromSeconds(n),
            _ => TimeSpan.FromMinutes(n),
        };
        return true;
    }

    public static TimeSpan Parse(string? text, TimeSpan fallback) =>
        text is null ? fallback : TryParse(text, out var v) ? v : throw new FormatException($"invalid duration: '{text}' (use e.g. 500ms, 3s, 2m)");
}
