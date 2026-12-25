using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

/// <summary>1.66A: 許容した指摘(<see cref="ToleratedFinding.Finding"/>)と、シナリオに書いた理由。</summary>
public sealed record ToleratedFinding(Finding Finding, string Reason);

/// <summary>
/// 1.66A([仮案-99]): シナリオで起きてよい異常(tolerate)。当てはまった指摘を判定から外し、許容として別に残す。
/// known.yaml(1.47A)は判定を変えない印で、こちらは判定を変える。外したことは記録・報告に必ず出す(黙って合格にしない)。
/// </summary>
public static class Tolerance
{
    /// <summary>書ける種類。シナリオの流れを止めないもの。</summary>
    public static readonly string[] Kinds = ["forbidden", "constraint", "constraint-open", "agreement", "dialog", "undefined"];

    /// <summary>continueOnFailure: true のステップにだけ書ける種類(ほかでは後ろの手順を行わずに終わるので、許すと何も確かめないまま合格になる)。</summary>
    public static readonly string[] StepKinds = ["unreached", "check-failed"];

    /// <summary>
    /// 指摘(ステップごと、時刻の順)を分ける。ステップの tolerate、シナリオの tolerate の順に最初に当てはまったものを使う。
    /// max は、その 1 件がシナリオの間に許す回数(超えた分は指摘のまま)。
    /// </summary>
    public sealed class Splitter(ScenarioDef scenario)
    {
        private readonly Dictionary<TolerateDef, int> _used = new(ReferenceEqualityComparer.Instance);

        public (List<Finding> Findings, List<ToleratedFinding> Tolerated) Split(IEnumerable<Finding> findings, StepDef? step)
        {
            List<Finding> keep = []; List<ToleratedFinding> ok = [];
            foreach (var f in findings)
            {
                var hit = (step?.Tolerate ?? []).Where(t => !StepKinds.Contains(t.Kind) || step!.ContinueOnFailure)
                    .Concat((scenario.Tolerate ?? []).Where(t => !StepKinds.Contains(t.Kind)))
                    .FirstOrDefault(t => Matches(t, f) && (t.Max is not { } max || _used.GetValueOrDefault(t) < max));
                if (hit is null) { keep.Add(f); continue; }
                _used[hit] = _used.GetValueOrDefault(hit) + 1;
                ok.Add(new(f, hit.Reason));
            }
            return (keep, ok);
        }
    }

    public static bool Matches(TolerateDef t, Finding f) =>
        t.Kind == f.Kind && (Kinds.Contains(t.Kind) || StepKinds.Contains(t.Kind))
        && (t.Terminal is null || t.Terminal == f.Terminal)
        && (!string.IsNullOrEmpty(t.Contains) || !string.IsNullOrEmpty(t.Pattern))
        && (string.IsNullOrEmpty(t.Contains) || f.Message.Contains(t.Contains, StringComparison.Ordinal))
        && (string.IsNullOrEmpty(t.Pattern) || Regex.IsMatch(f.Message, t.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
}
