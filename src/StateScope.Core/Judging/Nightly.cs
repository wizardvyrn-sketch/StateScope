using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

// 1.47A(spec 06 §6.7): 夜間の運用。どれも判定(verdicts.json)を変えず、判定の結果の上に足す純粋な計算。

/// <summary>既知の印 1 件: シナリオと指摘の署名(<see cref="Judge.FindingSignature"/>)に、理由を付ける。</summary>
public sealed record KnownMark(string Scenario, string Signature, string Kind, string Message, string Reason);

/// <summary>known.yaml を当てはめた結果(known.json)。</summary>
public sealed record KnownResult
{
    public List<KnownMark> Marks { get; init; } = new();

    /// <summary>期限(until)を過ぎて当てはめなかった項目: "理由 (until yyyy-MM-dd)"。</summary>
    public List<string> Expired { get; init; } = new();

    /// <summary>どの指摘にも当てはまらなかった項目の理由(直ったかもしれない)。</summary>
    public List<string> Unused { get; init; } = new();

    /// <summary>合格でなく、指摘がすべて既知のシナリオ。</summary>
    public List<string> AllKnownScenarios { get; init; } = new();

    public string? ReasonFor(string scenario, Finding f)
    {
        string sig = Judge.FindingSignature(f);
        return Marks.FirstOrDefault(m => m.Scenario == scenario && m.Signature == sig)?.Reason;
    }
}

public static class KnownIssues
{
    /// <summary>指摘の種類(spec 05 の表)。known.yaml の kind の検証に使う。</summary>
    public static readonly string[] Kinds = ["action-failed", "agent-lost", "unreached", "forbidden", "constraint", "constraint-open", "unknown-state", "dialog", "undefined", "at-start", "agreement", "check-failed"];

    public static KnownResult Apply(RunJudgement j, KnownDef? known, DateOnly today)
    {
        var result = new KnownResult();
        if (known is null || known.Known.Count == 0) return result;
        var live = new List<(KnownIssueDef Def, Regex? Re)>();
        foreach (var k in known.Known)
        {
            if (k.Until is { } u && DateOnly.TryParseExact(u, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) && today > until)
            {
                result.Expired.Add($"{k.Reason} (until {u})");
                continue;
            }
            live.Add((k, k.Pattern is { Length: > 0 } p ? new Regex(p, RegexOptions.CultureInvariant) : null));
        }
        var used = new HashSet<KnownIssueDef>();
        foreach (var s in j.Scenarios)
        {
            var findings = s.Steps.SelectMany(x => x.Findings).ToList();
            int marked = 0;
            foreach (var f in findings)
            {
                var hit = live.FirstOrDefault(x => Matches(x.Def, x.Re, s.Id, f));
                if (hit.Def is null) continue;
                used.Add(hit.Def);
                marked++;
                string sig = Judge.FindingSignature(f);
                if (!result.Marks.Any(m => m.Scenario == s.Id && m.Signature == sig))
                    result.Marks.Add(new KnownMark(s.Id, sig, f.Kind, f.Message, hit.Def.Reason));
            }
            if (s.Verdict != Verdict.Pass && findings.Count > 0 && marked == findings.Count) result.AllKnownScenarios.Add(s.Id);
        }
        result.Unused.AddRange(live.Where(x => !used.Contains(x.Def)).Select(x => x.Def.Reason));
        return result;
    }

    private static bool Matches(KnownIssueDef k, Regex? re, string scenario, Finding f) =>
        (k.Scenario is null || k.Scenario == scenario)
        && (k.Kind is null || k.Kind == f.Kind)
        && (k.Terminal is null || k.Terminal == f.Terminal)
        && (string.IsNullOrEmpty(k.Contains) || f.Message.Contains(k.Contains, StringComparison.Ordinal))
        && (re is null || re.IsMatch(f.Message))
        && (!string.IsNullOrEmpty(k.Contains) || re is not null);

    /// <summary>合格でないシナリオの指摘がすべて既知なら true(run の終了コードを 0 にする、spec 06 §6.7)。</summary>
    /// <remarks>合格でないシナリオが 1 つも無いのに合格でない実行(エージェントにつながらず何も流さなかったなど)は false。</remarks>
    public static bool AllNotPassedAreKnown(RunJudgement j, KnownResult known)
    {
        var notPassed = j.Scenarios.Where(s => s.Verdict != Verdict.Pass).ToList();
        return j.Verdict != Verdict.Pass && notPassed.Count > 0 && notPassed.All(s => known.AllKnownScenarios.Contains(s.Id));
    }
}

/// <summary>前の実行と比べた指摘 1 件。Class: new / again / continuing / fixed / known。Seen: 比べた過去の実行のうち出た回数、Of: そのシナリオを流した過去の実行の数。</summary>
public sealed record HistoryItem(string Scenario, string Class, string Kind, string? Terminal, string Message, int Seen, int Of, string? Reason = null);

public sealed record VerdictChange(string Scenario, string From, string To);

/// <summary>履歴との比較の結果(history.json)。</summary>
public sealed record HistoryResult
{
    /// <summary>比べた過去の実行の ID(新しい順)。</summary>
    public List<string> Compared { get; init; } = new();
    public List<HistoryItem> Items { get; init; } = new();
    public List<VerdictChange> VerdictChanges { get; init; } = new();
    /// <summary>1.69A: 直前の実行から版が変わった環境(OS・ブラウザーなど、<see cref="Records.RunEnvironment"/>)。</summary>
    public List<Records.EnvironmentChange> EnvironmentChanges { get; init; } = new();

    public string? EnvironmentLine() => EnvironmentChanges.Count == 0 ? null
        : "environment changed since the last run: " + string.Join(", ", EnvironmentChanges.Select(c => $"{c.Name}: {c.From} → {c.To}"));

    public int Count(string cls) => Items.Count(i => i.Class == cls);

    /// <summary>通知の when: changed に当たるか(新しい・再発・直った指摘か、結果の変化があるか。比べる実行が無いときも true)。</summary>
    [JsonIgnore] public bool Changed => Compared.Count == 0 || VerdictChanges.Count > 0 || Items.Any(i => i.Class is "new" or "again" or "fixed");

    public string Summary() => Compared.Count == 0
        ? "history: no earlier run with the same labels"
        : $"history: {Count("new")} new, {Count("again")} again, {Count("continuing")} continuing, {Count("fixed")} fixed{(Count("known") > 0 ? $", {Count("known")} known" : "")} (vs. {Compared.Count} earlier run(s) with the same labels)";
}

public static class History
{
    /// <summary>
    /// 今の判定を、過去の判定(新しい順、システム名とラベルが同じもの)と比べる。指摘は <see cref="Judge.FindingSignature"/> で突き合わせる。
    /// 比べる相手はそのシナリオを流した実行だけ。既知の指摘は new / again に数えず known にする。
    /// </summary>
    public static HistoryResult Compare(RunJudgement current, IReadOnlyList<RunJudgement> earlier, KnownResult? known = null)
    {
        var result = new HistoryResult { Compared = earlier.Select(e => e.RunId).ToList() };
        if (earlier.Count == 0) return result;
        foreach (var s in current.Scenarios)
        {
            var past = earlier.Select(e => e.Scenarios.FirstOrDefault(x => x.Id == s.Id)).Where(x => x is not null).Cast<ScenarioVerdict>().ToList();
            if (past.Count == 0) continue; // 初めて流したシナリオ: 比べない
            var prev = past[0];
            var prevSigs = Sigs(prev);
            var pastSigs = past.Select(Sigs).ToList();
            if (prev.Verdict != s.Verdict) result.VerdictChanges.Add(new VerdictChange(s.Id, Name(prev.Verdict), Name(s.Verdict)));
            var nowSigs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in s.Steps.SelectMany(x => x.Findings))
            {
                string sig = Judge.FindingSignature(f);
                if (!nowSigs.Add(sig)) continue;
                int seen = pastSigs.Count(p => p.Contains(sig));
                string? reason = known?.ReasonFor(s.Id, f);
                string cls = reason is not null ? "known" : prevSigs.Contains(sig) ? "continuing" : seen > 0 ? "again" : "new";
                result.Items.Add(new HistoryItem(s.Id, cls, f.Kind, f.Terminal, f.Message, seen, past.Count, reason));
            }
            if (!s.Completed) continue; // 中断したシナリオは、出なかった指摘を「直った」と言えない
            foreach (var f in prev.Steps.SelectMany(x => x.Findings).GroupBy(Judge.FindingSignature).Select(g => g.First()))
                if (!nowSigs.Contains(Judge.FindingSignature(f)))
                    result.Items.Add(new HistoryItem(s.Id, "fixed", f.Kind, f.Terminal, f.Message, pastSigs.Count(p => p.Contains(Judge.FindingSignature(f))), past.Count));
        }
        return result;

        static HashSet<string> Sigs(ScenarioVerdict v) => v.Steps.SelectMany(x => x.Findings).Select(Judge.FindingSignature).ToHashSet(StringComparer.Ordinal);
    }

    private static string Name(Verdict v) => v.ToString().ToLowerInvariant();
}

/// <summary>通知に渡す要約(notify.md)と、通知するかの判断。</summary>
public static class NightlySummary
{
    public static bool ShouldNotify(string when, RunJudgement j, HistoryResult history) => when switch
    {
        "notPassed" => j.Verdict != Verdict.Pass,
        "changed" => history.Changed,
        _ => true,
    };

    public static string Markdown(string system, RunJudgement j, KnownResult known, HistoryResult history, bool allKnown, string? reportPath)
    {
        var sb = new StringBuilder();
        string verdict = j.Verdict.ToString().ToLowerInvariant();
        sb.AppendLine($"# StateScope {system}: {verdict}{(allKnown ? " (all findings are known issues)" : "")}");
        sb.AppendLine();
        sb.AppendLine($"- run: {j.RunId}");
        sb.AppendLine($"- scenarios: {string.Join(", ", j.Scenarios.GroupBy(s => s.Verdict).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}"))}");
        sb.AppendLine($"- {history.Summary()}");
        if (history.EnvironmentLine() is { } env) sb.AppendLine($"- {env}");
        if (reportPath is not null) sb.AppendLine($"- report: {reportPath}");
        foreach (var (cls, title) in new[] { ("new", "New"), ("again", "Again"), ("fixed", "Fixed"), ("known", "Known issues"), ("continuing", "Continuing") })
        {
            var items = history.Items.Where(i => i.Class == cls).ToList();
            if (items.Count == 0) continue;
            sb.AppendLine();
            sb.AppendLine($"## {title} ({items.Count})");
            foreach (var i in items)
                sb.AppendLine($"- {i.Scenario}: [{i.Kind}] {i.Message}{(i.Reason is not null ? $" — {i.Reason}" : "")}{(i.Of > 0 && cls != "new" ? $" (seen {i.Seen}/{i.Of} before)" : "")}");
        }
        if (history.Compared.Count == 0)
        {
            // 比べる実行が無いときは、合格でないシナリオの指摘をそのまま並べる
            var notPassed = j.Scenarios.Where(s => s.Verdict != Verdict.Pass).ToList();
            if (notPassed.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## Not passed");
                foreach (var s in notPassed)
                    foreach (var f in s.Steps.SelectMany(x => x.Findings))
                        sb.AppendLine($"- {s.Id}: [{f.Kind}] {f.Message}{(known.ReasonFor(s.Id, f) is { } r ? $" — known: {r}" : "")}");
            }
        }
        if (known.Expired.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Expired known issues");
            foreach (var e in known.Expired) sb.AppendLine($"- {e}");
        }
        return sb.ToString();
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
}
