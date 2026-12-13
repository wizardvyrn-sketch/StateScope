namespace StateScope.Core.Protocol;

/// <summary>
/// 手で起動したアプリにプローブがつながらないときの案内(1.34A、U-1)。プローブは既定で、エージェントが起動したとき
/// (<c>STATESCOPE_PROBE_PIPE</c> があるとき)だけ有効になるので、<c>run --attach</c> / <c>check --attach</c> で借りるアプリは
/// <c>STATESCOPE_PROBE=1</c> で起動してもらう必要がある。エージェント(借りた端末)と check の両方がこの規則と文を使う。
/// </summary>
public static class ProbeHint
{
    /// <summary>借りてからこれだけ待ってもプローブから1行も来なければ案内する。</summary>
    public static readonly TimeSpan After = TimeSpan.FromSeconds(5);

    /// <summary>エージェントが自分で読む値の要素(プローブが無くても値がある)。1.44A: window(window.state)と ui(ui.blocked)。</summary>
    private static readonly HashSet<string> Builtin = new(StringComparer.Ordinal) { "process", "window", "ui" };

    /// <summary>
    /// この端末がプローブを待っていそうか(uia / log の端末だけ): プローブの出来事を参照している、または
    /// 画面の探し方が書かれていない要素(screens の elements に無い)の値が今も無い(画面でも見つからない)。
    /// 探し方を書かずに AutomationId で見つかる要素は値があるので数えない。
    /// </summary>
    public static bool Expected(TerminalConfig c, IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?> values) =>
        c.Adapter is "uia" or "atspi" or "log" &&
        (c.ProbeEvents.Count > 0 || c.Watch.Any(k => Element(k) is { } e && !Builtin.Contains(e) && !c.Screens.Elements.ContainsKey(e)
                                                    && values.GetValueOrDefault(k) is null));

    public static string Message(string terminal) =>
        $"no probe connected for '{terminal}'; an app started by hand needs STATESCOPE_PROBE=1";

    private static string? Element(string key) => key.Contains('.') ? key[..key.LastIndexOf('.')] : null;
}
