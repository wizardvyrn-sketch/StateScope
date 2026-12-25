using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;

namespace StateScope.Core.Logs;

/// <summary>1.67A: ログの文字コードの名前(log.encoding)。日本語でよく使う別名を足し、ほかは .NET の名前。</summary>
public static class LogEncodings
{
    static LogEncodings() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // Shift_JIS・EUC-JP は .NET の既定に入っていない

    /// <summary>名前から文字コード。省略は UTF-8。知らない名前は null。</summary>
    public static Encoding? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return new UTF8Encoding(false);
        switch (name.Trim().ToLowerInvariant().Replace('_', '-'))
        {
            case "utf-8" or "utf8": return new UTF8Encoding(false);
            // 932: Windows の Shift_JIS(①・髙 などの機種依存文字を含む)
            case "shift-jis" or "sjis" or "cp932" or "ms932" or "windows-31j": return Encoding.GetEncoding(932);
            case "euc-jp" or "eucjp": return Encoding.GetEncoding(51932);
            case "iso-2022-jp" or "jis": return Encoding.GetEncoding(50220);
            case "utf-16" or "utf-16le" or "unicode": return new UnicodeEncoding(false, false);
            case "utf-16be": return new UnicodeEncoding(true, false);
        }
        try { return Encoding.GetEncoding(name.Trim()); } catch (ArgumentException) { return null; }
    }
}

/// <summary>読んだ 1 行の中身。TimeText は、時刻の欄があったのに読めなかったときの文字(注意を出すため)。</summary>
public sealed record ParsedLine(DateTimeOffset Time, string? Level, string Message, string? UnreadTime = null);

/// <summary>1.67A: ログの 1 行を時刻・重さ・文に分ける(純粋。今の時刻は呼ぶ側が渡す)。</summary>
public sealed partial class LogLineParser(LogSourceDef log)
{
    private readonly Regex? _pattern = log.Format == "text" ? new Regex(log.Pattern ?? @"^(?<msg>.*)$") : null;

    public ParsedLine Parse(string line, DateTimeOffset now)
    {
        string? time = null, level = null, msg = line;
        if (log.Format == "json")
        {
            try
            {
                if (JsonNode.Parse(line) is JsonObject o)
                {
                    time = o[log.TimeField]?.ToString();
                    level = o[log.LevelField]?.ToString();
                    msg = o[log.MessageField]?.ToString() ?? line;
                }
            }
            catch (JsonException) { }
        }
        else if (_pattern!.Match(line) is { Success: true } m)
        {
            if (m.Groups["time"].Success) time = m.Groups["time"].Value;
            if (m.Groups["level"].Success) level = m.Groups["level"].Value;
            if (m.Groups["msg"].Success) msg = m.Groups["msg"].Value;
        }
        if (string.IsNullOrWhiteSpace(time)) return new(now, level, msg);
        return Time(time.Trim(), log.TimeFormat, now) is { } t ? new(t, level, msg) : new(now, level, msg, time);
    }

    [GeneratedRegex(@"^\d{1,2}:\d{2}(:\d{2}([.,]\d+)?)?$")] private static partial Regex OnlyTime();
    [GeneratedRegex(@"^\d{10}(\.\d+)?$|^\d{13}$")] private static partial Regex Epoch();

    /// <summary>
    /// 時刻の文字を読む。日付の無いもの(23:59:58)は、読んだ時刻 <paramref name="now"/> に一番近い日の時刻にする([仮案-100])。追っているログは書かれてすぐ読むので、
    /// 日をまたいでも(23:59:58 を翌日の 0 時に読んでも)正しい日になる。年の無いもの(12-31 23:59)も同じに、一番近い年。
    /// <paramref name="format"/>(log.timeFormat)は .NET の書式。書かなければ .NET が読める形と、1970 年からの秒・ミリ秒。
    /// </summary>
    public static DateTimeOffset? Time(string text, string? format, DateTimeOffset now)
    {
        const DateTimeStyles style = DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal;
        var inv = CultureInfo.InvariantCulture;
        if (format is null)
        {
            if (OnlyTime().IsMatch(text)) return DateTime.TryParse(text.Replace(',', '.'), inv, DateTimeStyles.NoCurrentDateDefault, out var tod) ? NearestDay(tod.TimeOfDay, now) : null;
            if (Epoch().IsMatch(text) && double.TryParse(text, inv, out var n)) return DateTimeOffset.UnixEpoch.AddMilliseconds(text.Length == 13 ? n : n * 1000).ToLocalTime();
            return DateTimeOffset.TryParse(text, out var any) || DateTimeOffset.TryParse(text, inv, out any) ? any : null;
        }
        var (hasDay, hasYear, hasOffset) = Parts(format);
        if (!hasDay) return DateTime.TryParseExact(text, format, inv, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AllowWhiteSpaces, out var tod2) ? NearestDay(tod2.TimeOfDay, now) : null;
        if (hasYear) return DateTimeOffset.TryParseExact(text, format, inv, style, out var full) ? full : null;
        // 年が無い: 前後の年で試して一番近いもの(うるう日は読める年だけ)
        DateTimeOffset? best = null;
        for (int y = now.Year - 1; y <= now.Year + 1; y++)
            if (DateTimeOffset.TryParseExact($"{y:0000} {text}", "yyyy " + format, inv, style, out var c) && (best is null || (c - now).Duration() < (best.Value - now).Duration())) best = c;
        return best is { } b && !hasOffset ? new DateTimeOffset(b.DateTime, TimeZoneInfo.Local.GetUtcOffset(b.DateTime)) : best;
    }

    /// <summary>書式に日・年・時差があるか(引用符と \ の中は除く)。</summary>
    internal static (bool Day, bool Year, bool Offset) Parts(string format)
    {
        var bare = Regex.Replace(format, @"\\.|'[^']*'|""[^""]*""", "");
        return (bare.Contains('d'), bare.Contains('y'), bare.Contains('z') || bare.Contains('K'));
    }

    private static DateTimeOffset NearestDay(TimeSpan tod, DateTimeOffset now)
    {
        var c = new DateTimeOffset(now.Date + tod, now.Offset);
        return c - now > TimeSpan.FromHours(12) ? c.AddDays(-1) : now - c > TimeSpan.FromHours(12) ? c.AddDays(1) : c;
    }
}
