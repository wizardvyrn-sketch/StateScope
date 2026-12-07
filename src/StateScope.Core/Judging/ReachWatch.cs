using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

public enum ReachStatus { Reached, Waiting, GaveUp }

/// <summary>
/// 到達の待ちの「早めにあきらめる」規則(1.35A、U-2(B)、D-2-2)。実行(Runner)がその場で使う純粋な関数。
/// あきらめる条件は、次をすべて満たして giveUpAfter の間続くこと:
/// (1) 端末の今の画面が目当ての状態の screen と同じ、(2) 状態の expect(と到達の expect)のどれかが外れている、
/// (3) その端末の読んでいる値(状態記号)が1つも変わっていない(端末全体で見る。外れていないキーが動いていれば、まだ処理の途中とみなす)。
/// 画面を持たない状態(screen を書いていない)では、あきらめる根拠が無いのであきらめない。
/// あきらめた時点は記録(reach.giveup)に残し、判定はその時点までで到達を判定する(rejudge でも同じ判定になる)。
/// </summary>
public static class ReachWatch
{
    /// <param name="quietSince">端末の状態が最後に変わった時点と、待ちを始めた時点の遅い方。</param>
    public static ReachStatus Evaluate(StateDef def, IReadOnlyDictionary<string, ExpectValue>? extra, TermState? current,
        DateTimeOffset quietSince, DateTimeOffset now, TimeSpan? giveUpAfter, out List<Mismatch> mismatches)
    {
        mismatches = [];
        if (current is null) return ReachStatus.Waiting;
        if (Evaluator.Matches(def, current, extra)) return ReachStatus.Reached;
        if (giveUpAfter is not { } g || def.Screen is null) return ReachStatus.Waiting;
        mismatches = Evaluator.Mismatches(def, current, extra);
        if (mismatches.Count == 0 || mismatches.Any(m => m.Kind == "screen")) return ReachStatus.Waiting;
        return now - quietSince >= g ? ReachStatus.GaveUp : ReachStatus.Waiting;
    }

    /// <summary>到達の giveUpAfter(書いていなければモデルの settings.reachGiveUpAfter)。どちらも無ければ null(within まで待つ)。</summary>
    public static (TimeSpan? Value, string? Text) GiveUpAfter(ReachDef reach, ModelSettings? settings)
    {
        var text = reach.GiveUpAfter ?? settings?.ReachGiveUpAfter;
        return text is not null && Duration.TryParse(text, out var v) && v > TimeSpan.Zero ? (v, text) : (null, null);
    }
}
