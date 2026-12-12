using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

/// <summary>ダイアログが開いていた区間(端末ごと、受け取った時刻)。To が null なら終わりまで開いていた。</summary>
public sealed record DialogEpisode(string Id, DateTimeOffset From, DateTimeOffset? To);

/// <summary>
/// ダイアログの扱い(1.45A、D-1、spec 04 §4.3・05 §5.1.1)。実行(Runner)と判定(Judge)が同じ規則を使う純粋関数。
/// </summary>
public static class DialogHandles
{
    /// <summary>do のダイアログが 1 シナリオで出てよい回数の既定 [仮案-78]。</summary>
    public const int DefaultMax = 5;

    /// <summary>答えてから閉じるのを待つ時間。これを超えて開いていたら指摘 [仮案-78]。</summary>
    public static readonly TimeSpan AnswerClose = TimeSpan.FromSeconds(2);

    /// <summary>
    /// その時点で有効な扱い(ダイアログの ID → 扱い)。モデルの端末の dialogs に、シナリオの setup.dialogs、ステップの dialogs(ステップの on が
    /// この端末のとき)を順に重ねる(狭いほうが勝つ)。off は扱いを無くす。返す扱いに off は入らない。
    /// </summary>
    public static Dictionary<string, DialogHandleDef> Effective(ModelDef model, ScenarioDef? scenario, StepDef? step, string terminal)
    {
        var r = new Dictionary<string, DialogHandleDef>(StringComparer.Ordinal);
        void Layer(Dictionary<string, DialogHandleDef>? layer)
        {
            if (layer is null) return;
            foreach (var (id, h) in layer)
            {
                if (h.KindOf() is "off" or null) r.Remove(id);
                else r[id] = h;
            }
        }
        Layer(model.Terminals.GetValueOrDefault(terminal)?.Dialogs);
        Layer(scenario?.Setup.Dialogs?.GetValueOrDefault(terminal));
        if (step is not null && step.On == terminal) Layer(step.Dialogs);
        return r;
    }

    /// <summary>扱いのある(wait / do / allow)ダイアログか。</summary>
    public static bool Handled(Dictionary<string, DialogHandleDef> effective, string? dialog) =>
        dialog is not null && effective.ContainsKey(dialog);

    /// <summary>
    /// 状態の当てはめに使う見え方(1.45A、D-1)。扱いのあるダイアログが開いていて、モデルの状態のどれもそのダイアログを
    /// <c>dialog:</c> に書いていなければ、ダイアログが無いものとして当てはめる(ダイアログが開く前の状態が続く)。
    /// そうしないと、お知らせが閉じるたびに同じ状態に「入った」ことになり、状態に入ったことをきっかけにする制約が
    /// 何度も起きた(サンプルの notice-loop、2026-12-12)。そのダイアログを書いた状態があれば、今までどおり見える。
    /// 禁止状態は元の状態(ダイアログが見える)で見る。判定(Judge)と実行の到達の待ち(Runner)が同じものを使う。
    /// </summary>
    public static TermState MatchView(TerminalModel? model, Dictionary<string, DialogHandleDef> effective, TermState s) =>
        s.Dialog is { } d && model is not null && Handled(effective, d) && !model.States.Values.Any(st => st.Dialog == d)
            ? s.WithoutDialog()
            : s;

    /// <summary>wait の上限(書き方の誤りは検証で止まるので、読めなければ 0)。</summary>
    public static TimeSpan WaitOf(DialogHandleDef h) => Duration.Parse(h.Wait, TimeSpan.Zero);

    public static int MaxOf(DialogHandleDef h) => h.Max ?? DefaultMax;

    /// <summary>
    /// 状態の並びから、ダイアログが開いていた区間を作る(記号の dialog が null でない値に変わってから、別の値になるまで)。
    /// </summary>
    public static List<DialogEpisode> Episodes(IEnumerable<(DateTimeOffset Rt, string? Dialog)> seq)
    {
        var list = new List<DialogEpisode>();
        string? cur = null;
        DateTimeOffset from = default;
        foreach (var (rt, d) in seq)
        {
            if (d == cur) continue;
            if (cur is not null) list.Add(new DialogEpisode(cur, from, rt));
            cur = d;
            from = rt;
        }
        if (cur is not null) list.Add(new DialogEpisode(cur, from, null));
        return list;
    }

    /// <summary>
    /// 到達の期限を、wait の扱いのダイアログが開いていた時間だけ延ばす(1.45A、D-1)。期限が延びた分にまた開いていれば、それも足す。
    /// <paramref name="waitIntervals"/> は、その端末で wait の扱いのダイアログが開いていた区間。To が null の区間は <paramref name="openUntil"/> まで
    /// (実行は今、判定は記録の終わり)。
    /// </summary>
    public static DateTimeOffset ExtendedDeadline(DateTimeOffset from, TimeSpan within, IEnumerable<(DateTimeOffset From, DateTimeOffset? To)> waitIntervals, DateTimeOffset openUntil)
    {
        var ivs = waitIntervals.ToList();
        var deadline = from + within;
        for (int i = 0; i < 20; i++)
        {
            var extra = TimeSpan.Zero;
            foreach (var (a, b) in ivs)
            {
                var end = b ?? openUntil;
                var s = a > from ? a : from;
                var e = end < deadline ? end : deadline;
                if (e > s) extra += e - s;
            }
            var next = from + within + extra;
            if (next == deadline) break;
            deadline = next;
        }
        return deadline;
    }
}
