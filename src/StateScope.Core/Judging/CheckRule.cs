namespace StateScope.Core.Judging;

/// <summary>1 回の確認の結果(1.61A)。<see cref="Result"/> は pass / fail / error。</summary>
public sealed record CheckTry(string Result, int? ExitCode, string? Last, string Reason);

/// <summary>
/// 1.61A: ステップの確認(04 §4.4 の check)の 1 回の実行を合否に分ける規則(純粋)。実行はホスト(Runner)、判定は記録から(Judge)。
/// </summary>
public static class CheckRule
{
    public const string Exit0 = "exit0";
    public const string True = "true";
    /// <summary>capture の取り出し方(コマンド): 標準出力の最後の行。</summary>
    public const string Last = "last";
    /// <summary>1.69A: 取れる値の長さの上限(記録に残る。標準出力は末尾の 2000 字だけ持つので、長い行は途中から切れていることがある)。</summary>
    public const int MaxValue = 1000;

    /// <summary>約束の名前として正しいか(省略は exit0)。</summary>
    public static bool IsValidPass(string? pass) => pass is null or Exit0 or True;

    /// <summary>
    /// 1 回の実行を分ける。<paramref name="exitCode"/> が null なら、コマンドが起動できなかったか時間切れ(<paramref name="error"/> に理由)。
    /// exit0: 0 = pass、1 = fail、ほか = error。true: 標準出力の最後の空でない行が True = pass、False = fail、ほか = error(終了コードは問わない)。
    /// </summary>
    public static CheckTry Classify(string? pass, int? exitCode, string? stdout, string? error)
    {
        var last = LastLine(stdout);
        if (exitCode is null) return new("error", null, last, error ?? "the command did not finish");
        if ((pass ?? Exit0) == True)
        {
            if (string.Equals(last, "true", StringComparison.OrdinalIgnoreCase)) return new("pass", exitCode, last, "printed True");
            if (string.Equals(last, "false", StringComparison.OrdinalIgnoreCase)) return new("fail", exitCode, last, "printed False");
            return new("error", exitCode, last, last is null
                ? $"printed nothing (exit code {exitCode}); expected True or False on the last line"
                : $"the last line is not True or False (exit code {exitCode})");
        }
        return exitCode switch
        {
            0 => new("pass", 0, last, "exit code 0"),
            1 => new("fail", 1, last, "exit code 1"),
            _ => new("error", exitCode, last, $"exit code {exitCode} (0 = pass, 1 = fail)"),
        };
    }

    /// <summary>標準出力の最後の空でない行(前後の空白を除き、200 字まで)。無ければ null。</summary>
    public static string? LastLine(string? stdout) => FullLastLine(stdout) is { } line ? line.Length <= 200 ? line : line[..200] + "…" : null;

    static string? FullLastLine(string? stdout) =>
        string.IsNullOrWhiteSpace(stdout) ? null : stdout.Replace("\r", "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);

    /// <summary>1.69A([仮案-103]): 合格した回の値を取る。取れないものがあれば、その理由(黙って空の値にしない)。</summary>
    public static (Dictionary<string, string> Values, string? Error) Capture(Definitions.CheckDef c, string? stdout, string? body)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        System.Text.Json.Nodes.JsonNode? json = null;
        if (c.Http is not null)
            try { json = System.Text.Json.Nodes.JsonNode.Parse(body ?? ""); }
            catch (System.Text.Json.JsonException) { return (values, "capture: the response is not JSON"); }
        foreach (var (name, from) in c.Capture ?? new())
        {
            if (c.Http is null)
            {
                if (FullLastLine(stdout) is not { } line) return (values, $"capture {name}: the command printed nothing");
                if (line.Length > MaxValue) return (values, $"capture {name}: the last line is longer than {MaxValue} characters");
                values[name] = line;
                continue;
            }
            var v = Symbols.HttpValues.Extract(json, new Definitions.HttpValueDef { Path = from });
            if (v is null) return (values, $"capture {name}: '{from}' is not in the response");
            if (v is not System.Text.Json.Nodes.JsonValue || Definitions.ExpectValue.Text(v) is not { } text) return (values, $"capture {name}: '{from}' is not a single value");
            if (text.Length > MaxValue) return (values, $"capture {name}: '{from}' is longer than {MaxValue} characters");
            values[name] = text;
        }
        return (values, null);
    }
}
