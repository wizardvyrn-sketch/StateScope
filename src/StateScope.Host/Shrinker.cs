using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;

namespace StateScope.Host;

/// <summary>
/// 再現の手順を縮める(1.8A、ロードマップ C-1)。探索で不合格になった回の手順を、同じ不具合(<see cref="Judge.FindingSignature"/> が同じ指摘)が
/// 出る範囲で減らす(差分デバッグ ddmin の簡単な形)。1回ごとに準備(初期化・起動)から流し直すので、回数の上限(既定 12)で止める [仮案-42]。
/// 最初に、縮める前の手順をそのまま流して再現するか確かめる(画面の時間の違いで再現しないことがある)。
/// </summary>
public static class Shrinker
{
    public static async Task<ScenarioDef?> RunAsync(DefinitionSet defs, ExploreOutcome o, string outRoot, int budget, TextWriter output, CancellationToken ct)
    {
        var failing = o.Verdict?.Steps.SelectMany(s => s.Findings).FirstOrDefault(f => f.Kind is "forbidden" or "constraint" or "agreement" or "unreached");
        if (failing is null) return null;
        string target = Judge.FindingSignature(failing);
        var prefix = o.Repro.Steps.Take(o.PrefixCount).ToList();
        var wait = o.Repro.Steps[^1];
        var steps = o.Repro.Steps.Skip(o.PrefixCount).Take(o.Repro.Steps.Count - o.PrefixCount - 1).ToList();
        output.WriteLine($"shrink {o.Repro.Scenario}: {steps.Count} step(s), target [{failing.Kind}] {failing.Message}");

        int runs = 0;
        // 再現した回に onlyIn で飛ばされた手順(何もしていない)は、流し直さずに外す
        List<StepDef> Unskipped(List<StepDef> candidate, IReadOnlyList<Core.Records.RunEvent> events)
        {
            var skips = events.Where(e => e.Ev == "skip" && e.Step is not null).GroupBy(e => e.Step!.Value).ToDictionary(g => g.Key, g => g.Count());
            return candidate.Where((st, k) => skips.GetValueOrDefault(prefix.Count + k + 1) < (st.Parallel?.Count ?? 1)).ToList();
        }
        List<StepDef>? lastKept = null;
        async Task<bool> Reproduces(List<StepDef> candidate)
        {
            runs++;
            var sc = new ScenarioDef
            {
                Schema = 1,
                Scenario = $"{o.Repro.Scenario}-try{runs}",
                Title = o.Repro.Title,
                Setup = o.Repro.Setup,
                Steps = prefix.Concat(candidate).Append(wait).ToList(),
            };
            await using var r = new Runner(new RunOptions { Defs = defs, OutRoot = outRoot, Scenarios = [sc], InterimEvery = null, HistoryCount = 0 }, TextWriter.Null);
            var j = await r.RunAsync(ct);
            bool hit = j.AllFindings.Any(f => Judge.FindingSignature(f) == target);
            lastKept = hit ? Unskipped(candidate, r.Events) : null;
            output.WriteLine($"  try {runs}: {candidate.Count} step(s) -> {(hit ? "reproduced" : "not reproduced")}{(hit && lastKept!.Count < candidate.Count ? $" ({candidate.Count - lastKept.Count} skipped step(s) dropped)" : "")}");
            return hit;
        }

        if (!await Reproduces(steps))
        {
            output.WriteLine("  the replay did not reproduce the finding (timing-dependent?); keeping the full replay");
            return null;
        }
        steps = lastKept!;
        int n = 2;
        while (steps.Count >= 2 && runs < budget && !ct.IsCancellationRequested)
        {
            int chunk = (steps.Count + n - 1) / n;
            bool reduced = false;
            for (int i = 0; i < n && runs < budget; i++)
            {
                var candidate = steps.Where((_, k) => k / chunk != i).ToList();
                if (candidate.Count == 0 || candidate.Count == steps.Count) continue;
                if (await Reproduces(candidate)) { steps = lastKept!; n = Math.Max(n - 1, 2); reduced = true; break; }
            }
            if (!reduced)
            {
                if (n >= steps.Count) break;
                n = Math.Min(n * 2, steps.Count);
            }
        }

        var min = new ScenarioDef
        {
            Schema = 1,
            Scenario = o.Repro.Scenario.Replace("-repro", "") + "-min",
            Title = $"shortened replay of {o.Repro.Scenario} ({runs} run(s)): {failing.Kind} {Judge.FindingSignature(failing).Split('|')[^1]}",
            Setup = o.Repro.Setup,
            Steps = prefix.Concat(steps).Append(wait).ToList(),
        };
        var file = Path.Combine(Path.GetDirectoryName(o.ReproFile)!, Path.GetFileNameWithoutExtension(o.ReproFile) + "-min.yaml");
        File.WriteAllText(file, $"# {AppInfo.Version}: shortened by --shrink ({runs} run(s){(runs >= budget ? ", stopped at the limit" : "")}). Copy into scenarios/ to replay.\n" + Yaml.Serialize(min));
        output.WriteLine($"  shortest: {steps.Count} step(s) -> {file}");
        return min;
    }
}
