using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;

namespace StateScope.Host;

/// <summary>既知の不具合と履歴の結果(1.47A)。AllKnown: 合格でないシナリオの指摘がすべて既知(run の終了コードを 0 にする)。</summary>
public sealed record NightlyOutcome(KnownResult Known, HistoryResult History, bool AllKnown);

/// <summary>
/// 1.47A(spec 06 §6.7): 実行の後に、既知の不具合の印・前の実行との比較・通知を行う。計算は Core(<see cref="KnownIssues"/>、
/// <see cref="History"/>、<see cref="NightlySummary"/>)、ここはファイルの読み書きとコマンドの実行だけ。
/// </summary>
public static class NightlyRun
{
    public const string KnownFile = "known.json", HistoryFile = "history.json", NotifyFile = "notify.md";

    public static NightlyOutcome Compute(string runDir, DefinitionSet d, RunJudgement j, int historyCount, IReadOnlyDictionary<string, string>? environment = null)
    {
        var known = KnownIssues.Apply(j, d.Known, DateOnly.FromDateTime(DateTime.Now));
        // 今の実行の記録はまだ書き込み中なので、比べる鍵は定義から作る(run.start に書いたものと同じ値)
        var earlier = historyCount > 0 ? ReadEarlier(runDir, historyCount, Key(d.System.Name, d.System.Labels.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)), d.SystemFile)) : [];
        var history = History.Compare(j, earlier, known);
        // 1.69A: 直前の実行の記録と、環境の版を比べる
        if (earlier.Count > 0) history.EnvironmentChanges.AddRange(RunEnvironment.Compare(EnvironmentOf(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runDir))!, earlier[0].RunId)), environment ?? EnvironmentOf(runDir)));
        if (d.Known is not null) File.WriteAllText(Path.Combine(runDir, KnownFile), JsonSerializer.Serialize(known, NightlySummary.Json), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(runDir, HistoryFile), JsonSerializer.Serialize(history, NightlySummary.Json), new UTF8Encoding(false));
        return new NightlyOutcome(known, history, KnownIssues.AllNotPassedAreKnown(j, known));
    }

    /// <summary>
    /// 同じ記録のフォルダの、この実行より前の実行のうち、システム名と labels(run.start の値)が同じものの判定を新しい順に最大 max 件([仮案-82])。
    /// </summary>
    public static List<RunJudgement> ReadEarlier(string runDir, int max, string? key = null)
    {
        var result = new List<RunJudgement>();
        string? root = Path.GetDirectoryName(Path.GetFullPath(runDir));
        string id = Path.GetFileName(Path.GetFullPath(runDir));
        key ??= RunKey(runDir);
        if (root is null || key is null) return result;
        foreach (var dir in Directory.GetDirectories(root).Where(x => string.CompareOrdinal(Path.GetFileName(x), id) < 0).OrderByDescending(x => Path.GetFileName(x), StringComparer.Ordinal))
        {
            if (result.Count >= max) break;
            if (RunKey(dir) != key) continue;
            try { if (Artifacts.ReadJudgement(dir) is { } j) result.Add(j); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return result;
    }

    /// <summary>記録の実行の環境。読めない行があれば、そこまで(比べる相手の記録が途中で切れていても、今の実行は止めない)。</summary>
    private static IReadOnlyDictionary<string, string> EnvironmentOf(string dir)
    {
        var events = new List<RunEvent>();
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(dir, "events.jsonl")))
                if (line.StartsWith("{\"ev\":\"run.start\"", StringComparison.Ordinal) || line.StartsWith("{\"ev\":\"preflight\"", StringComparison.Ordinal) || line.StartsWith("{\"ev\":\"launch\"", StringComparison.Ordinal))
                    events.Add(RecordJson.Deserialize(line));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return RunEnvironment.Of(events);
    }

    /// <summary>記録の先頭の run.start の、システム名と labels。読めなければ null。</summary>
    private static string? RunKey(string dir)
    {
        try
        {
            string path = Path.Combine(dir, "events.jsonl");
            if (!File.Exists(path)) return null;
            using var r = new StreamReader(path);
            if (r.ReadLine() is not { } first || JsonNode.Parse(first) is not JsonObject o || (string?)o["ev"] != "run.start") return null;
            var data = o["data"];
            var labels = data?["labels"] is JsonObject l ? l.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value?.ToString())) : [];
            return Key(data?["system"]?.ToString() ?? "", labels, data?["systemFile"]?.ToString());
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>比べる相手を決める鍵: システム名と labels(名前の順)。1.69A: --system で別のファイルを使った実行は、別の環境として分ける。</summary>
    public static string Key(string system, IEnumerable<KeyValuePair<string, string?>> labels, string? systemFile = null) =>
        system + "\n" + (systemFile is null ? "" : $"system file: {systemFile}\n") + string.Join("\n", labels.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));

    public static void Print(NightlyOutcome o, TextWriter output)
    {
        output.WriteLine(o.History.Summary());
        if (o.History.EnvironmentLine() is { } env) output.WriteLine("  " + env);
        foreach (var i in o.History.Items.Where(i => i.Class is "new" or "again" or "fixed"))
            output.WriteLine($"  {i.Class}: {i.Scenario}: [{i.Kind}] {i.Message}{(i.Class != "new" ? $" (seen {i.Seen}/{i.Of} before)" : "")}");
        foreach (var v in o.History.VerdictChanges) output.WriteLine($"  changed: {v.Scenario}: {v.From} → {v.To}");
        if (o.Known.Marks.Count > 0) output.WriteLine($"known issues: {o.Known.Marks.Count} finding(s) in {o.Known.Marks.Select(m => m.Scenario).Distinct().Count()} scenario(s)");
        foreach (var e in o.Known.Expired) output.WriteLine($"known issue expired: {e}");
    }

    /// <summary>実行のフォルダの known.json(無ければ空)。report / JUnit を作り直すときに使う。</summary>
    public static KnownResult? ReadKnown(string runDir)
    {
        string path = Path.Combine(runDir, KnownFile);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<KnownResult>(File.ReadAllText(path), NightlySummary.Json); }
        catch (JsonException) { return null; }
    }

    public static HistoryResult? ReadHistory(string runDir)
    {
        string path = Path.Combine(runDir, HistoryFile);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<HistoryResult>(File.ReadAllText(path), NightlySummary.Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// 通知(spec 06 §6.7): system.yaml の notify があり when に当たれば、notify.md を書いて commands の 1 つを実行する。
    /// 失敗しても実行の結果は変えない。
    /// </summary>
    public static void Notify(DefinitionSet d, string runDir, RunJudgement j, NightlyOutcome o, int exitCode, TextWriter output)
    {
        if (d.System.Notify is not { } n || !NightlySummary.ShouldNotify(n.When, j, o.History)) return;
        if (!d.System.Commands.TryGetValue(n.Command, out var c)) { output.WriteLine($"notify: unknown command '{n.Command}'"); return; }
        string report = Path.Combine(runDir, "report.html"), summary = Path.Combine(runDir, NotifyFile);
        File.WriteAllText(summary, NightlySummary.Markdown(d.System.Name, j, o.Known, o.History, o.AllKnown, report), new UTF8Encoding(false));
        var env = new Dictionary<string, string>
        {
            ["STATESCOPE_SUMMARY"] = summary,
            ["STATESCOPE_VERDICT"] = j.Verdict.ToString().ToLowerInvariant(),
            ["STATESCOPE_EXIT"] = exitCode.ToString(CultureInfo.InvariantCulture),
            ["STATESCOPE_RUN_DIR"] = runDir,
            ["STATESCOPE_REPORT"] = report,
            ["STATESCOPE_NEW"] = o.History.Count("new").ToString(CultureInfo.InvariantCulture),
            ["STATESCOPE_AGAIN"] = o.History.Count("again").ToString(CultureInfo.InvariantCulture),
            ["STATESCOPE_FIXED"] = o.History.Count("fixed").ToString(CultureInfo.InvariantCulture),
            ["STATESCOPE_KNOWN"] = o.Known.Marks.Count.ToString(CultureInfo.InvariantCulture),
        };
        var sw = Stopwatch.StartNew();
        var (ok, error, result) = HostCommand.RunAsync(c.Run, c.Http, Duration.Parse(c.Timeout, TimeSpan.FromSeconds(30)), d.Root, env, CancellationToken.None).GetAwaiter().GetResult();
        string code = result["exitCode"]?.ToString() ?? result["status"]?.ToString() ?? "-";
        output.WriteLine($"notify: {n.Command} exit {code} ({sw.Elapsed.TotalSeconds:0.0}s){(ok ? "" : $" failed: {error}")}");
    }
}
