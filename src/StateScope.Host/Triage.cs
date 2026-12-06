using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;

namespace StateScope.Host;

/// <summary>
/// 実行後の AI による分類(concept §7.3, 2.6-2)。「要確認」(未定義の状態)を、同じ状態ごとに1件にまとめ、
/// 記号のタイムラインの該当部分だけを添えて <c>claude -p</c> に渡し、「バグの疑い」と「モデルに追加する候補」に振り分けさせる。
/// 1回の実行あたりの上限は既定 5 万トークン(U-6)。トークン数は文字数から見積もる([仮案-13]: 文字数 ÷ 3)。超えた分は「未分類」。
/// 画像は渡さない(第一版。必要なら第2段階で)。
/// </summary>
public static class Triage
{
    public sealed record Group(string Id, string Terminal, string? Screen, string? Dialog, JsonObject State, List<(string Scenario, Finding Finding)> Occurrences);

    public static List<Group> GroupReviewItems(RunJudgement j)
    {
        var groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        foreach (var s in j.Scenarios)
            foreach (var f in s.Steps.SelectMany(x => x.Findings).Where(f => f.Kind == "undefined"))
            {
                // 試験者の印(1.7A)は状態ではないので外す(同じ状態を印ごとに分けない)
                var state = f.Detail?.DeepClone().AsObject() ?? new JsonObject();
                state.Remove("mark");
                var key = $"{f.Terminal}|{state.ToJsonString()}";
                if (!groups.TryGetValue(key, out var g))
                    groups[key] = g = new Group($"G{groups.Count + 1}", f.Terminal ?? "", state["screen"]?.ToString(), state["dialog"]?.ToString(), state, new());
                g.Occurrences.Add((s.Id, f));
            }
        return groups.Values.ToList();
    }

    public static int EstimateTokens(string text) => (text.Length + 2) / 3;

    /// <summary>プロンプトの1行の上限(状態記号やログの長い行を切る、1.22A)。</summary>
    public const int MaxLine = 300;

    /// <summary>[仮案-49] 内部の出来事の文脈(1.22A、E-3): 未定義の状態の前 10 秒〜後 5 秒のログ・プローブの出来事を、警告以上と近いものから最大 12 行、各 160 文字まで。</summary>
    public const int ContextBefore = 10, ContextAfter = 5, ContextLines = 12, ContextChars = 160;

    /// <summary>警告以上のログの段階か(書き方は対象ごとに違うので、大文字小文字と頭の文字で見る)。</summary>
    private static bool Serious(string? level) =>
        level is not null && new[] { "err", "fatal", "crit", "warn", "alert", "emerg" }.Any(p => level.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static (string Prompt, List<string> Included, List<string> Unclassified, int Tokens) BuildPrompt(
        string runDir, IReadOnlyList<RunEvent> events, List<Group> groups, string modelText, int maxTokens, ModelDef? model = null)
    {
        var head = new StringBuilder();
        head.AppendLine("""
            あなたはマルチ端末システムの回帰試験の結果を分類する担当です。
            StateScope は、各端末の画面を「状態記号」(画面 ID、ダイアログ、要素.属性 → 値)にして記録し、人がレビューした「あるべき状態モデル」で判定します。
            どの状態にも当てはまらなかった「未定義の状態」を、次のどちらかに分類してください。
            - bug-suspect: 対象システムのバグが疑われる(モデルは正しい)
            - model-candidate: 正常な状態だがモデルに無い。モデルに状態を追加すべき
            出力は JSON だけにしてください。形式:
            {"items":[{"id":"G1","category":"bug-suspect または model-candidate","title":"短い名前","reason":"根拠(タイムラインのどこを見たか)","suggestion":"model-candidate なら追加する状態の YAML。bug-suspect なら空文字"}]}

            ## あるべき状態モデル(model/*.yaml)
            """);
        head.AppendLine("```yaml").AppendLine(modelText.Trim()).AppendLine("```");
        head.AppendLine().AppendLine("## 未定義の状態(同じ状態は1件にまとめてある)");

        int tokens = EstimateTokens(head.ToString()) + 200;
        var body = new StringBuilder();
        var included = new List<string>();
        var unclassified = new List<string>();
        foreach (var g in groups)
        {
            var part = new StringBuilder();
            part.AppendLine($"### {g.Id}: 端末 {g.Terminal}、{g.Occurrences.Count} 回(シナリオ: {string.Join(", ", g.Occurrences.Select(o => o.Scenario).Distinct())})");
            part.AppendLine("状態: `" + g.State.ToJsonString() + "`");
            var (scenario, first) = g.Occurrences[0];
            part.AppendLine($"最初の出現の前後のタイムライン(シナリオ {scenario}、秒はシナリオの開始から):");
            part.AppendLine("```");
            var start = events.FirstOrDefault(e => e.Ev == "scenario.start" && e.Scenario == scenario)?.Rt ?? first.At;
            foreach (var e in events.Where(e => e.Scenario == scenario && e.Rt >= first.At.AddSeconds(-3) && e.Rt <= first.At.AddSeconds(2) && e.Ev is "symbol" or "log" or "probe.event" or "action" or "step.start").Take(40))
                part.AppendLine(Cut($"+{(e.Rt - start).TotalSeconds:0.000} {e.Terminal ?? e.Symbol?.Terminal} {Reporter.Describe(e)}", MaxLine));
            part.AppendLine("```");

            // 1.22A(E-3): そのときのほかの端末の状態と、少し広い範囲の内部の出来事(ログ・プローブ)
            var others = Timeline.StatesAt(events, model, first.At).Where(p => p.Key != g.Terminal).ToList();
            if (others.Count > 0)
                part.AppendLine("そのときのほかの端末の状態: " + string.Join(", ", others.Select(p => $"{p.Key}={p.Value}")));
            var context = events
                .Where(e => e.Scenario == scenario && e.Ev is "log" or "probe.event" && e.Rt >= first.At.AddSeconds(-ContextBefore) && e.Rt <= first.At.AddSeconds(ContextAfter))
                .OrderBy(e => Serious(e.Level) ? 0 : 1)
                .ThenBy(e => Math.Abs((e.Rt - first.At).TotalSeconds))
                .Take(ContextLines)
                .OrderBy(e => e.Rt)
                .ToList();
            if (context.Count > 0)
            {
                part.AppendLine($"内部の出来事(ログ・プローブ、前 {ContextBefore} 秒〜後 {ContextAfter} 秒、警告以上と近いものから {ContextLines} 行まで):");
                part.AppendLine("```");
                foreach (var e in context)
                    part.AppendLine(Cut($"{(e.Rt - first.At).TotalSeconds:+0.000;-0.000} {e.Terminal} {Reporter.Describe(e)}", ContextChars));
                part.AppendLine("```");
            }
            int t = EstimateTokens(part.ToString());
            if (tokens + t > maxTokens) { unclassified.Add(g.Id); continue; }
            tokens += t;
            body.Append(part);
            included.Add(g.Id);
        }
        return (head.ToString() + body, included, unclassified, tokens);
    }

    /// <summary>分類を実行して triage.json を書き、レポートを作り直す。</summary>
    public static int Run(string runDir, string command, int maxTokens, bool dryRun, TextWriter output, TextWriter error)
    {
        var j = Artifacts.ReadJudgement(runDir);
        if (j is null) { error.WriteLine($"{runDir}: verdicts.json not found"); return Cli.ExitUsage; }
        var events = RecordJson.ReadFile(Path.Combine(runDir, "events.jsonl"));
        var groups = GroupReviewItems(j);
        if (groups.Count == 0) { output.WriteLine("no review items to triage"); return Cli.ExitOk; }

        var modelDir = Path.Combine(runDir, "defs", "model");
        var modelText = Directory.Exists(modelDir) ? string.Join("\n", Directory.EnumerateFiles(modelDir, "*.y*ml").Order().Select(File.ReadAllText)) : "";
        var (prompt, included, unclassified, tokens) = BuildPrompt(runDir, events, groups, modelText, maxTokens, Reporter.SnapshotModel(runDir));
        File.WriteAllText(Path.Combine(runDir, "triage-prompt.md"), prompt, new UTF8Encoding(false));
        output.WriteLine($"triage: {groups.Count} group(s), {included.Count} sent, {unclassified.Count} unclassified, ~{tokens} tokens (prompt saved to triage-prompt.md)");
        if (dryRun) return Cli.ExitOk;

        string stdout;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command} -p --output-format text\"")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            p.StandardInput.Write(prompt);
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { p.Kill(true); error.WriteLine("triage: AI command timed out"); return Cli.ExitFailed; }
            stdout = outTask.Result;
            if (p.ExitCode != 0) { error.WriteLine($"triage: '{command}' exited with {p.ExitCode}: {errTask.Result.Trim()}"); return Cli.ExitFailed; }
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            error.WriteLine($"triage: cannot start '{command}': {e.Message}");
            return Cli.ExitFailed;
        }

        JsonArray items;
        try
        {
            int a = stdout.IndexOf('{'), b = stdout.LastIndexOf('}');
            items = (JsonNode.Parse(stdout[a..(b + 1)])?["items"]?.DeepClone() as JsonArray) ?? new JsonArray();
        }
        catch (Exception e) when (e is JsonException or ArgumentOutOfRangeException)
        {
            File.WriteAllText(Path.Combine(runDir, "triage-raw.txt"), stdout);
            error.WriteLine("triage: the AI answer was not JSON (saved to triage-raw.txt)");
            return Cli.ExitFailed;
        }
        foreach (var id in unclassified)
            items.Add(new JsonObject { ["id"] = id, ["category"] = "unclassified", ["title"] = id, ["reason"] = "over the token budget (U-6)", ["suggestion"] = "" });

        var result = new JsonObject
        {
            ["runId"] = j.RunId,
            ["command"] = command,
            ["estimatedTokens"] = tokens,
            ["maxTokens"] = maxTokens,
            ["groups"] = new JsonArray(groups.Select(g => (JsonNode)new JsonObject
            {
                ["id"] = g.Id,
                ["terminal"] = g.Terminal,
                ["count"] = g.Occurrences.Count,
                ["state"] = g.State.DeepClone(),
            }).ToArray()),
            ["items"] = items,
        };
        File.WriteAllText(Path.Combine(runDir, "triage.json"), result.ToJsonString(Artifacts.Pretty), new UTF8Encoding(false));
        Reporter.Write(runDir, events, j, events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["system"]?.ToString() ?? "");
        foreach (var it in items) output.WriteLine($"  {it?["id"]} {it?["category"]}: {it?["title"]}");
        return Cli.ExitOk;
    }
}
