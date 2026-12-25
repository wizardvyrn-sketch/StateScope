using System.Text;
using StateScope.Core.Definitions;
using StateScope.Core.Logs;

namespace StateScope.Core.Tests;

/// <summary>1.67A [仮案-100]: ログの文字コード、日をまたぐ時刻、日付ごとに替わるファイル。</summary>
public sealed class LogReadingTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("statescope-log-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    string P(string name) => Path.Combine(_dir, name);
    void Append(string name, byte[] b) { using var f = new FileStream(P(name), FileMode.Append, FileAccess.Write, FileShare.ReadWrite); f.Write(b); }
    void Append(string name, string s, Encoding? e = null) => Append(name, (e ?? new UTF8Encoding(false)).GetBytes(s));
    static Encoding Enc(string? n) => LogEncodings.Find(n)!;

    [Theory]
    [InlineData(null)] [InlineData("shift_jis")] [InlineData("SJIS")] [InlineData("cp932")] [InlineData("euc-jp")] [InlineData("iso-2022-jp")] [InlineData("utf-16")] [InlineData("utf-16be")] [InlineData("gb18030")]
    public void Lines_are_read_in_the_given_encoding_even_when_a_read_ends_inside_a_character(string? name)
    {
        var enc = Enc(name);
        const string text = "表示エラー: 受付ソ能\r\n二行目\n";     // ソ・能・表 は Shift_JIS の 2 バイト目が \ (0x5C)
        Append("a.log", "前からある行\n", enc);
        var tail = new LogTail(P("a.log"), enc);
        var got = new List<string>();
        foreach (var b in enc.GetBytes(text)) { Append("a.log", [b]); got.AddRange(tail.Read()); }   // 1 バイトずつ書かれても
        Assert.Equal(["表示エラー: 受付ソ能", "二行目"], got);
        Assert.False(tail.SawBadCharacters);
    }

    [Fact]
    public void Machine_dependent_characters_and_wrong_encodings()
    {
        Assert.Equal("①髙橋㈱", Enc("windows-31j").GetString(Enc("shift_jis").GetBytes("①髙橋㈱")));
        var tail = new LogTail(P("a.log"), Enc(null));
        Append("a.log", "受付\n", Enc("shift_jis"));
        Assert.Single(tail.Read());
        Assert.True(tail.SawBadCharacters);     // 指定の誤りに気づける(エージェントが注意を出す)
        Assert.Null(LogEncodings.Find("no-such"));
    }

    [Fact]
    public void Dated_files_are_followed_over_midnight_and_a_bom_is_dropped()
    {
        Append("app-20261223.log", "昔の行\n");
        Append("other.log", "x\n");
        var tail = new LogTail(P("app-*.log"), Enc(null));
        Append("app-20261223.log", "23:59:59 a\n途中");
        Append("app-20261224.log", [0xEF, 0xBB, 0xBF]);
        Append("app-20261224.log", "00:00:00 b\n");
        Append("app-20261223.log", "まで\n");             // 替わった後に前のファイルへ書かれた残りも読む
        Assert.Equal(["23:59:59 a", "途中まで", "00:00:00 b"], tail.Read());
        Append("app-20261224.log", "c\n");
        Assert.Equal(["c"], tail.Read());
        Assert.Empty(tail.Read());
        Assert.Equal(["later"], ReadNew(new LogTail(P("none-*.log"), Enc(null)), "none-1.log", "later\n"));   // 始めた時点に 1 つも無くてもよい
    }

    List<string> ReadNew(LogTail t, string file, string text) { Append(file, text); return t.Read(); }

    [Fact]
    public void Recreated_and_renamed_files_are_neither_lost_nor_read_twice()
    {
        Append("app.log", "old\n");
        var one = new LogTail(P("app.log"), Enc(null)); var all = new LogTail(P("app.log*"), Enc(null));
        Append("app.log", "1\n2\n");
        Assert.Equal(["1", "2"], one.Read()); Assert.Equal(["1", "2"], all.Read());
        Append("app.log", "3\n");                         // 読む前に名前が変わる
        File.Move(P("app.log"), P("app.log.1"));
        Append("app.log", "4\n");
        Assert.Equal(["3", "4"], all.Read().Order());
        Assert.Equal(["4"], one.Read());                  // 1 つの名前だけを追うと、替わる直前の行は読めない(制限)
        File.Delete(P("app.log")); Assert.Empty(one.Read());
        Append("app.log", "5\n"); Assert.Equal(["5"], one.Read());
    }

    static readonly TimeSpan Jst = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 24));
    static DateTimeOffset At(string s) => new(DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture), Jst);

    [Theory]
    [InlineData("23:59:58", null, "2026-12-24 00:00:01", "2026-12-23 23:59:58")]          // 翌日になってから読んだ前の日の行
    [InlineData("00:00:01.250", null, "2026-12-23 23:59:59", "2026-12-24 00:00:01.250")]  // 時計が少し進んだ対象
    [InlineData("0:00:01,250", null, "2026-12-24 00:00:02", "2026-12-24 00:00:01.250")]
    [InlineData("12:00:00", null, "2026-12-23 13:00:00", "2026-12-23 12:00:00")]
    [InlineData("12:00", null, "2026-12-23 12:00:30", "2026-12-23 12:00:00")]
    [InlineData("235958.123", "HHmmss.fff", "2026-12-24 00:00:01", "2026-12-23 23:59:58.123")]
    [InlineData("2026年12月23日 23時59分58秒", "yyyy年MM月dd日 HH時mm分ss秒", "2026-12-24 00:00:01", "2026-12-23 23:59:58")]
    [InlineData("2026/12/23 23:59:58,500", "yyyy/MM/dd HH:mm:ss,fff", "2026-12-24 00:00:01", "2026-12-23 23:59:58.500")]
    [InlineData("12-31 23:59:58", "MM-dd HH:mm:ss", "2027-01-01 00:00:01", "2026-12-31 23:59:58")]   // 年の無い行の年またぎ
    [InlineData("Dec 31 23:59:58", "MMM d HH:mm:ss", "2027-01-01 00:00:01", "2026-12-31 23:59:58")]
    [InlineData("2026-12-23T23:59:58", null, "2026-12-24 00:00:01", "2026-12-23 23:59:58")]
    public void Times_without_a_date_get_the_nearest_day(string text, string? format, string now, string expected) =>
        Assert.Equal(At(expected), LogLineParser.Time(text, format, At(now)));

    [Fact]
    public void Offsets_epochs_and_unreadable_times()
    {
        var now = At("2026-12-24 00:00:01");
        Assert.Equal(DateTimeOffset.Parse("2026-12-23T14:59:58Z"), LogLineParser.Time("2026-12-23T14:59:58Z", null, now));
        Assert.Equal(DateTimeOffset.Parse("2026-12-23T14:59:58Z"), LogLineParser.Time("2026-12-23 14:59:58 +00:00", "yyyy-MM-dd HH:mm:ss zzz", now));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798037998), LogLineParser.Time("1798037998", null, now));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798037998123), LogLineParser.Time("1798037998123", null, now));
        Assert.Null(LogLineParser.Time("きのう", null, now));
        var p = new LogLineParser(new LogSourceDef { Format = "text", Pattern = @"^\[(?<time>[^\]]*)\] (?<level>\S+) (?<msg>.*)$" });
        Assert.Equal(new ParsedLine(At("2026-12-23 23:59:59"), "エラー", "失敗しました"), p.Parse("[23:59:59] エラー 失敗しました", now));
        Assert.Equal(new ParsedLine(now, "情報", "x", "??"), p.Parse("[??] 情報 x", now));      // 読めない時刻は、読んだ時刻と、気づくための印
        var j = new LogLineParser(new LogSourceDef());
        Assert.Equal(new ParsedLine(DateTimeOffset.FromUnixTimeMilliseconds(1798037998123), "Error", "m"), j.Parse("""{"time":1798037998123,"level":"Error","msg":"m"}""", now));   // 数の時刻(前は例外)
        Assert.Equal(new ParsedLine(now, null, "not json"), j.Parse("not json", now));
    }

    [Theory]
    [InlineData("エラー", 4)] [InlineData("警告", 3)] [InlineData("情報", 2)] [InlineData("致命的", 5)] [InlineData("ERROR", 4)] [InlineData("謎", -1)]
    public void Japanese_level_words_have_ranks(string level, int rank) => Assert.Equal(rank, LogLevels.Rank(level));

    [Fact]
    public void Settings_are_validated_and_survive_copies()
    {
        List<string> V(string log)
        {
            foreach (var d in new[] { "scenarios", "model", "secrets" }) Directory.CreateDirectory(P(d));
            File.WriteAllText(P("secrets/agent.token"), "test-token-not-secret");
            File.WriteAllText(P("model/m.yaml"), "schema: 1\n");
            File.WriteAllText(P("system.yaml"), $"schema: 1\nname: n\nagents: {{ a: {{ address: 'localhost:1' }} }}\nterminals: {{ s: {{ agent: a, adapter: log, log: {log} }} }}\n");
            return DefinitionSet.Load(_dir).Validate();
        }
        Assert.Empty(V("{ path: 'logs/app-*.log', encoding: Shift_JIS, format: text, timeFormat: 'HH:mm:ss.fff' }"));
        Assert.Contains(V("{ path: a, encoding: sjiss }"), e => e.Contains("unknown encoding 'sjiss'"));
        Assert.Contains(V("{ path: '*/a.log' }"), e => e.Contains("for the file name only"));
        foreach (var bad in new[] { "abc", "''", "'%Y-%m-%d'" }) Assert.Contains(V($"{{ path: a, timeFormat: {bad} }}"), e => e.Contains("not a usable time format"));

        var log = new LogSourceDef { Path = "a", Encoding = "euc-jp", TimeFormat = "HH:mm", Pattern = "p", Format = "text" };
        var c = log.WithPath("b");
        Assert.Equal(("b", "euc-jp", "HH:mm", "p", "text", "a"), (c.Path, c.Encoding, c.TimeFormat, c.Pattern, c.Format, log.Path));
        var kept = TerminalDef.KeepUnedited(new TerminalDef { Adapter = "log", Log = new LogSourceDef { Path = "b" } }, new TerminalDef { Adapter = "log", Log = log });
        Assert.Equal(("b", "euc-jp", "HH:mm"), (kept.Log!.Path, kept.Log.Encoding, kept.Log.TimeFormat));   // 画面で保存しても消えない
        kept = TerminalDef.KeepUnedited(new TerminalDef { Adapter = "log" }, new TerminalDef { Adapter = "log", Log = new LogSourceDef { Stdout = true, Encoding = "shift_jis" } });
        Assert.Equal((true, "shift_jis"), (kept.Log!.Stdout, kept.Log.Encoding));
    }
}
