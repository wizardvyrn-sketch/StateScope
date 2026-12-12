namespace StateScope.Core.Judging;

/// <summary>
/// 1.46A(G-3): 前の判定と、判定し直した結果の差(spec 06 §6.4)。シナリオの結果の変化と、増えた・消えた指摘。
/// 指摘は <see cref="Judge.FindingSignature"/>(時刻・番号を除いた同一性)で、数も含めて突き合わせる。差が無ければ空。
/// </summary>
public static class RejudgeDiff
{
    public static List<string> Lines(RunJudgement? before, RunJudgement after)
    {
        var lines = new List<string>();
        var ids = after.Scenarios.Select(s => s.Id).Concat(before?.Scenarios.Select(s => s.Id) ?? []).Distinct().ToList();
        foreach (var id in ids)
        {
            var o = before?.Scenarios.FirstOrDefault(x => x.Id == id);
            var n = after.Scenarios.FirstOrDefault(x => x.Id == id);
            var oldF = o?.Steps.SelectMany(x => x.Findings).ToList() ?? [];
            var newF = n?.Steps.SelectMany(x => x.Findings).ToList() ?? [];
            var added = Minus(newF, oldF);
            var removed = Minus(oldF, newF);
            if (o?.Verdict == n?.Verdict && added.Count == 0 && removed.Count == 0) continue;
            lines.Add($"{id}: {Name(o?.Verdict)} → {Name(n?.Verdict)}");
            lines.AddRange(added.Select(f => $"  + [{f.Kind}] {f.Message}"));
            lines.AddRange(removed.Select(f => $"  - [{f.Kind}] {f.Message}"));
        }
        return lines;
    }

    /// <summary>a にあって b に無い指摘(同じ署名は数で差し引く)。</summary>
    private static List<Finding> Minus(List<Finding> a, List<Finding> b)
    {
        var left = b.GroupBy(Judge.FindingSignature).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<Finding>();
        foreach (var f in a)
        {
            var sig = Judge.FindingSignature(f);
            if (left.TryGetValue(sig, out int c) && c > 0) left[sig] = c - 1;
            else result.Add(f);
        }
        return result;
    }

    private static string Name(Verdict? v) => v?.ToString().ToLowerInvariant() ?? "-";
}
