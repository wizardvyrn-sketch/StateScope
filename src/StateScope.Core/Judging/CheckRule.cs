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
    public static string? LastLine(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        var line = stdout.Replace("\r", "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        return line is null ? null : line.Length <= 200 ? line : line[..200] + "…";
    }
}
