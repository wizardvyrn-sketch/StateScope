using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Exploring;
using StateScope.Core.Judging;
using StateScope.Core.Records;

namespace StateScope.Host;

/// <summary>
/// レポート(concept §5.2): 1ファイルの HTML(判定、全端末のタイムライン、証拠画像を埋め込む)と、Markdown の要約。
/// triage.json があれば AI の分類も載せる。
/// </summary>
public static class Reporter
{
    /// <summary>
    /// レポートを書く。model は時系列の図の状態の名前と網羅の地図に使う(省略時は実行のフォルダの defs/ の写しから読む。読めなければ図は画面の名前だけ、地図は無し)。
    /// </summary>
    public static void Write(string runDir, IReadOnlyList<RunEvent> events, RunJudgement j, string systemName, ModelDef? model = null)
    {
        var triage = ReadTriage(runDir);
        model ??= SnapshotModel(runDir);
        // 1.47A(spec 06 §6.7): 既知の不具合と前の実行との違い(実行のときに書いた known.json / history.json)
        var known = NightlyRun.ReadKnown(runDir);
        var history = NightlyRun.ReadHistory(runDir);
        File.WriteAllText(Path.Combine(runDir, "report.html"), Html(runDir, events, j, systemName, triage, model, known, history), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(runDir, "summary.md"), Markdown(events, j, systemName, triage, known, history), new UTF8Encoding(false));
    }

    /// <summary>実行のときの定義の写し(runs/&lt;id&gt;/defs)のモデル。無い・読めないなら null。</summary>
    public static ModelDef? SnapshotModel(string runDir)
    {
        var dir = Path.Combine(runDir, "defs");
        if (!File.Exists(Path.Combine(dir, "system.yaml"))) return null;
        try { return DefinitionSet.Load(dir).Model; }
        catch (Exception e) when (e is DefinitionException or IOException or YamlDotNet.Core.YamlException) { return null; }
    }

    private static JsonArray? ReadTriage(string runDir)
    {
        var path = Path.Combine(runDir, "triage.json");
        if (!File.Exists(path)) return null;
        try { return JsonNode.Parse(File.ReadAllText(path))?["items"]?.AsArray(); } catch { return null; }
    }

    private static string V(Verdict? v) => v switch
    {
        Verdict.Pass => "pass",
        Verdict.Fail => "fail",
        Verdict.NeedsReview => "review",
        Verdict.Aborted => "aborted",
        _ => "not run",
    };

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>1.45A(D-1): シナリオの中で扱いの do が答えたダイアログ(端末・ID ごとの答えの回数、失敗の数、最初と最後の時刻)。</summary>
    public static List<(string Terminal, string Dialog, int Count, int Failed, DateTimeOffset First, DateTimeOffset Last)> AnsweredDialogs(IReadOnlyList<RunEvent> events, string scenario) =>
        events.Where(e => e.Ev == "action" && e.Scenario == scenario && e.Data?["handler"] is not null)
            .GroupBy(e => (Terminal: e.Terminal ?? "", Dialog: (string?)e.Data!["handler"] ?? ""))
            .Select(g => (g.Key.Terminal, g.Key.Dialog, g.Count(), g.Count(e => e.Ok == false), g.Min(e => e.Rt), g.Max(e => e.Rt)))
            .OrderBy(x => x.Item5).ToList();

    public static string Markdown(IReadOnlyList<RunEvent> events, RunJudgement j, string systemName, JsonArray? triage, KnownResult? known = null, HistoryResult? history = null)
    {
        var start = events.FirstOrDefault(e => e.Ev == "run.start");
        var sb = new StringBuilder();
        sb.AppendLine($"# StateScope run {j.RunId} — {V(j.Verdict)}");
        sb.AppendLine();
        sb.AppendLine($"- system: {systemName}, StateScope {start?.Data?["version"]}, model {j.ModelHash} (judged by {j.JudgedBy})");
        if (start?.Data?["labels"] is JsonObject labels && labels.Count > 0)
            sb.AppendLine("- labels: " + string.Join(", ", labels.Select(p => $"{p.Key}={p.Value}")));
        if (RunEnvironment.Of(events) is { Count: > 0 } env) sb.AppendLine($"- environment: {RunEnvironment.Show(env)}");
        if (j.Note is not null) sb.AppendLine($"- note: {j.Note}");
        foreach (var g in j.Scenarios.GroupBy(s => s.Verdict)) sb.Append($"- {V(g.Key)}: {g.Count()}  ");
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine("| scenario | result | findings |");
        sb.AppendLine("|---|---|---|");
        foreach (var s in j.Scenarios)
        {
            var f = s.Steps.SelectMany(x => x.Findings).Select(x => $"[{x.Kind}] {x.Message}").ToList();
            var text = f.Count == 0 ? "" : string.Join("<br>", f.Take(3).Select(x => x.Replace("|", "\\|"))) + (f.Count > 3 ? $"<br>… {f.Count - 3} more" : "");
            if (s.Steps.Sum(x => x.Tolerated?.Count ?? 0) is > 0 and var nt) // 1.66A
                text += (text.Length > 0 ? "<br>" : "") + $"tolerated: {nt} ({string.Join(", ", s.Steps.SelectMany(x => x.Tolerated ?? []).Select(t => t.Reason.Replace("|", "\\|")).Distinct())})";
            // 1.45A(D-1): 答えたダイアログ
            if (AnsweredDialogs(events, s.Id) is { Count: > 0 } answered)
                text += (text.Length > 0 ? "<br>" : "") + "answered: " + string.Join(", ", answered.Select(a => $"{a.Terminal} {a.Dialog} ×{a.Count}{(a.Failed > 0 ? $" ({a.Failed} failed)" : "")}"));
            sb.AppendLine($"| {s.Id} | {V(s.Verdict)}{(s.StoppedBy is not null ? " (stopped)" : s.Completed ? "" : " (aborted)")}{(known?.AllKnownScenarios.Contains(s.Id) == true ? " (known)" : "")} | {text} |");
        }
        if (history is not null)
        {
            sb.AppendLine();
            sb.AppendLine("## Compared with earlier runs");
            sb.AppendLine();
            sb.AppendLine("- " + history.Summary());
            if (history.EnvironmentLine() is { } changed) sb.AppendLine("- " + changed);
            foreach (var v in history.VerdictChanges) sb.AppendLine($"- changed: {v.Scenario}: {v.From} → {v.To}");
            foreach (var i in history.Items.Where(i => i.Class != "continuing"))
                sb.AppendLine($"- {i.Class}: {i.Scenario}: [{i.Kind}] {i.Message.Replace("|", "\\|")}{(i.Reason is not null ? $" — {i.Reason}" : "")}{(i.Class != "new" && i.Of > 0 ? $" (seen {i.Seen}/{i.Of} before)" : "")}");
        }
        if (known is { Expired.Count: > 0 })
            foreach (var e in known.Expired) sb.AppendLine($"- known issue expired: {e}");
        if (triage is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## AI triage of review items");
            foreach (var t in triage) sb.AppendLine($"- **{t?["category"]}** {t?["title"]}: {t?["reason"]}");
        }
        return sb.ToString();
    }

    private static string Html(string runDir, IReadOnlyList<RunEvent> events, RunJudgement j, string systemName, JsonArray? triage, ModelDef? model, KnownResult? known = null, HistoryResult? history = null)
    {
        var timelines = Timeline.Build(events, model, j).ToDictionary(t => t.Scenario, StringComparer.Ordinal);
        var start = events.FirstOrDefault(e => e.Ev == "run.start");
        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html><html lang="ja"><head><meta charset="utf-8"><title>StateScope {{E(j.RunId)}}</title>
            <style>
            body{font-family:"Segoe UI","Yu Gothic UI",sans-serif;margin:24px;color:#1b1b1b;background:#fff}
            h1{font-size:22px}h2{font-size:18px;margin-top:28px}h3{font-size:15px}
            table{border-collapse:collapse;margin:8px 0;font-size:13px}td,th{border:1px solid #ccc;padding:4px 8px;vertical-align:top;text-align:left}
            .v{font-weight:600;padding:1px 8px;border-radius:10px;font-size:12px}
            .pass{background:#d7f5dd;color:#0b5d1e}.fail{background:#fbd5d5;color:#8a1111}.review{background:#fff0c2;color:#6b4e00}.aborted{background:#e4e0f7;color:#3c2a8c}.notrun{background:#eee;color:#666}
            .muted{color:#666}.mono{font-family:Consolas,monospace;font-size:12px}
            details{margin:6px 0}summary{cursor:pointer}
            img{max-width:420px;border:1px solid #ccc;margin:4px}
            svg.tl,svg.cov{display:block;margin:6px 0;max-width:100%;height:auto}.legend{font-size:12px;color:#555}
            .legend i{display:inline-block;width:10px;height:10px;margin:0 3px 0 10px;vertical-align:middle}
            span:target{background:#fff3c4;outline:2px solid #e0b000}
            </style></head><body>
            <h1>StateScope run {{E(j.RunId)}} <span class="v {{V(j.Verdict)}}">{{V(j.Verdict)}}</span></h1>
            <p class="muted">system {{E(systemName)}} · StateScope {{E(start?.Data?["version"]?.ToString())}} · model {{E(j.ModelHash)}} (judged by {{E(j.JudgedBy)}})</p>
            """);
        if (j.Note is not null) sb.Append("<p><b>").Append(E(j.Note)).Append("</b></p>");
        if (start?.Data?["labels"] is JsonObject labels && labels.Count > 0)
            sb.Append("<p class=\"muted\">labels: ").Append(E(string.Join(", ", labels.Select(p => $"{p.Key}={p.Value}")))).Append("</p>");
        if (RunEnvironment.Of(events) is { Count: > 0 } env) sb.Append("<p class=\"muted\">environment: ").Append(E(RunEnvironment.Show(env))).Append("</p>");

        var clocks = events.Where(e => e.Ev == "clock").ToList();
        if (clocks.Count > 0)
            sb.Append("<p class=\"muted\">clock: ").Append(E(string.Join(", ", clocks.Select(c => $"{c.Data?["agent"]} rtt {c.Data?["rttMs"]}ms skew {c.Data?["skewMs"]}ms")))).Append("</p>");
        var cpu = events.Where(e => e.Ev == "cpu").Select(e => e.Data?["pct"]?.GetValue<double>() ?? 0).ToList();
        if (cpu.Count > 0) sb.Append($"<p class=\"muted\">agent CPU (1 core = 100%): avg {cpu.Average():0.0}%, max {cpu.Max():0.0}%</p>");

        sb.Append("<table><tr><th>scenario</th><th>result</th><th>time</th><th>findings</th></tr>");
        foreach (var s in j.Scenarios)
        {
            int n = s.Steps.Sum(x => x.Findings.Count);
            var secs = s.End is null ? "" : $"{(s.End.Value - s.Start).TotalSeconds:0.0}s";
            int nTol = s.Steps.Sum(x => x.Tolerated?.Count ?? 0);
            int nKnown = known?.Marks.Count(m => m.Scenario == s.Id) ?? 0;
            sb.Append($"<tr><td><a href=\"#{E(s.Id)}\">{E(s.Id)}</a> <span class=\"muted\">{E(s.Title)}</span></td><td><span class=\"v {V(s.Verdict)}\">{V(s.Verdict)}</span>{(s.StoppedBy is { } why ? $" <span class=\"muted\" title=\"{E(why)}\">stopped</span>" : s.Completed ? "" : " <span class=\"muted\">aborted</span>")}{(known?.AllKnownScenarios.Contains(s.Id) == true ? " <span class=\"muted\">known</span>" : "")}</td><td>{secs}</td><td>{n}{(nKnown > 0 ? $" <span class=\"muted\">({nKnown} known)</span>" : "")}{(nTol > 0 ? $" <span class=\"muted\">+ {nTol} tolerated</span>" : "")}</td></tr>");
        }
        sb.Append("</table>");
        // 1.47A: 前の実行との違い(新しい・再発・直った・既知)
        if (history is not null)
        {
            sb.Append($"<h2 id=\"history\">Compared with earlier runs</h2><p class=\"muted\">{E(history.Summary())}</p>");
            if (history.EnvironmentLine() is { } changed) sb.Append($"<p><b>{E(changed)}</b></p>");
            var rows = history.Items.Where(i => i.Class != "continuing").ToList();
            if (rows.Count > 0 || history.VerdictChanges.Count > 0)
            {
                sb.Append("<table><tr><th>class</th><th>scenario</th><th>finding</th><th>before</th></tr>");
                foreach (var v in history.VerdictChanges) sb.Append($"<tr><td>changed</td><td>{E(v.Scenario)}</td><td>{E(v.From)} → {E(v.To)}</td><td></td></tr>");
                foreach (var i in rows)
                    sb.Append($"<tr><td>{E(i.Class)}</td><td><a href=\"#{E(i.Scenario)}\">{E(i.Scenario)}</a></td><td>[{E(i.Kind)}] {E(i.Message)}{(i.Reason is not null ? $" <span class=\"muted\">— {E(i.Reason)}</span>" : "")}</td><td>{(i.Of > 0 ? $"{i.Seen}/{i.Of}" : "")}</td></tr>");
                sb.Append("</table>");
            }
        }
        if (known is { Expired.Count: > 0 })
            sb.Append("<p><b>known issue expired:</b> ").Append(E(string.Join("; ", known.Expired))).Append("</p>");

        if (model is not null && j.Scenarios.Count > 0) CoverageMap(sb, events, j, model, timelines.Values);

        if (triage is { Count: > 0 })
        {
            sb.Append("<h2>AI triage of review items</h2><table><tr><th>category</th><th>item</th><th>reason</th><th>suggestion</th></tr>");
            foreach (var t in triage)
                sb.Append($"<tr><td>{E(t?["category"]?.ToString())}</td><td>{E(t?["title"]?.ToString())}</td><td>{E(t?["reason"]?.ToString())}</td><td class=\"mono\">{E(t?["suggestion"]?.ToString())}</td></tr>");
            sb.Append("</table>");
        }

        foreach (var s in j.Scenarios)
        {
            sb.Append($"<h2 id=\"{E(s.Id)}\">{E(s.Id)} <span class=\"v {V(s.Verdict)}\">{V(s.Verdict)}</span></h2>");
            // 1.35A(U-2(A)): 止めたシナリオは理由と「後ろは試していない」ことを出す
            if (s.StoppedBy is { } stoppedBy) sb.Append($"<p class=\"muted\">stopped when a failure became certain: {E(stoppedBy)}. Later steps were not executed (stopOnFailure).</p>");
            if (timelines.TryGetValue(s.Id, out var tl) && tl.Terminals.Count > 0)
            {
                sb.Append(ReportDiagrams.TimelineSvg(tl));
                sb.Append("<div class=\"legend\">bands: state of each terminal (grey dashed = not a model state)")
                  .Append("<i style=\"background:#c62828;transform:rotate(45deg)\"></i>finding (click → row)")
                  .Append("<i style=\"background:#c62828;height:2px\"></i>constraint / agreement not kept")
                  .Append("<i style=\"background:#666;border-radius:5px\"></i>log")
                  .Append("<i style=\"background:#1f6fd1;border-radius:5px\"></i>probe")
                  .Append("<i style=\"background:#222\"></i>action")
                  .Append("<i style=\"background:#8aa4c8;width:2px\"></i>step</div>");
            }
            sb.Append("<table><tr><th>#</th><th>step</th><th>result</th><th>findings</th></tr>");
            foreach (var st in s.Steps)
            {
                var cls = st.Verdict is null ? "notrun" : V(st.Verdict);
                var f = string.Join("<br>", st.Findings.Select((x, n) => $"<span id=\"{E(ReportDiagrams.FindingId(s.Id, st.Index, n + 1))}\"><a href=\"#tl-{E(s.Id)}\" title=\"timeline\">⏱</a> <b>{E(x.Kind)}</b> +{x.Offset:0.00}s {E(x.Message)}{(x.Detail?["mark"] is { } mk ? $" <i>(after mark \"{E(mk.ToString())}\")</i>" : "")}</span>"));
                foreach (var t in st.Tolerated ?? []) // 1.66A: 判定に数えなかった指摘。理由と一緒に必ず出す
                    f += $"{(f.Length > 0 ? "<br>" : "")}<span class=\"muted\">tolerated: <b>{E(t.Finding.Kind)}</b> +{t.Finding.Offset:0.00}s {E(t.Finding.Message)} — {E(t.Reason)}</span>";
                var result = st.Verdict is null && s.StoppedBy is not null ? "not run (stopped)" : V(st.Verdict);
                sb.Append($"<tr><td>{st.Index}</td><td>{E(st.Label)}</td><td><span class=\"v {cls}\">{result}</span></td><td>{f}</td></tr>");
            }
            sb.Append("</table>");

            // 1.45A(D-1): 扱いの do で答えたダイアログ(お知らせが毎回出ているのに気づけるように)
            if (AnsweredDialogs(events, s.Id) is { Count: > 0 } answered)
            {
                sb.Append("<h3>Answered dialogs</h3><table><tr><th>terminal</th><th>dialog</th><th>answers</th><th>failed</th><th>first</th><th>last</th></tr>");
                foreach (var a in answered)
                    sb.Append($"<tr><td>{E(a.Terminal)}</td><td>{E(a.Dialog)}</td><td>{a.Count}</td><td>{a.Failed}</td><td>+{(a.First - s.Start).TotalSeconds:0.00}s</td><td>+{(a.Last - s.Start).TotalSeconds:0.00}s</td></tr>");
                sb.Append("</table>");
            }

            var evidence = events.Where(e => e.Ev == "evidence" && e.Scenario == s.Id && e.Ok != false).ToList();
            foreach (var ev in evidence)
            {
                sb.Append($"<div><span class=\"muted\">evidence: {E(ev.Terminal)} — {E(ev.Data?["reason"]?.ToString())}</span><br>");
                foreach (var file in ev.Data?["files"]?.AsArray() ?? [])
                {
                    var rel = file!.GetValue<string>();
                    var path = Path.Combine(runDir, rel);
                    if (rel.EndsWith(".png") && File.Exists(path))
                        sb.Append($"<img alt=\"{E(rel)}\" src=\"data:image/png;base64,{Convert.ToBase64String(File.ReadAllBytes(path))}\">");
                    else sb.Append($"<a href=\"{E(rel)}\">{E(Path.GetFileName(rel))}</a> ");
                }
                sb.Append("</div>");
            }

            sb.Append("<details><summary>timeline</summary><table class=\"mono\"><tr><th>+s</th><th>terminal</th><th>event</th></tr>");
            foreach (var e in events.Where(e => e.Scenario == s.Id && e.Ev is not ("cpu" or "scenario.start")))
                sb.Append($"<tr><td>{(e.Rt - s.Start).TotalSeconds:0.000}</td><td>{E(e.Terminal ?? e.Symbol?.Terminal)}</td><td>{E(Describe(e))}</td></tr>");
            sb.Append("</table></details>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>網羅の地図(1.21A、E-2): 端末ごとの状態遷移の図に、通った回数と、その状態のときに出た指摘の数を重ねる。</summary>
    private static void CoverageMap(StringBuilder sb, IReadOnlyList<RunEvent> events, RunJudgement j, ModelDef model, IEnumerable<TimelineData> timelines)
    {
        var cov = Coverage.Compute(events, model, j);
        if (cov.Terminals.Count == 0) return;
        var byState = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var f in timelines.SelectMany(t => t.Findings))
            if (f.Finding.Terminal is { } term && f.State is { } state)
            {
                if (!byState.TryGetValue(term, out var d)) byState[term] = d = new(StringComparer.Ordinal);
                d[state] = d.GetValueOrDefault(state) + 1;
            }
        sb.Append($"<h2 id=\"coverage\">Coverage map</h2><p class=\"muted\">{E(cov.Summary())}. Boxes: states (×visits; dashed = not visited), arrows: transitions (×count), red badge: findings while in that state.</p>");
        foreach (var (term, tc) in cov.Terminals)
        {
            int visited = tc.States.Count(p => p.Value > 0);
            sb.Append($"<details{(visited < tc.States.Count || byState.ContainsKey(term) ? " open" : "")}><summary>{E(term)} — {visited}/{tc.States.Count} states, {tc.Transitions.Count} transitions</summary>")
              .Append(ReportDiagrams.CoverageSvg(term, tc, byState.GetValueOrDefault(term) ?? new Dictionary<string, int>()))
              .Append("</details>");
        }
        var cold = cov.Constraints.Where(p => p.Value == 0).Select(p => p.Key).ToList();
        if (cold.Count > 0) sb.Append($"<p class=\"muted\">constraints never triggered: {E(string.Join(", ", cold))}</p>");
        var unused = cov.Actions.Where(p => p.Value == 0).Select(p => p.Key).ToList();
        if (cov.Actions.Values.Any(v => v > 0) && unused.Count > 0) sb.Append($"<p class=\"muted\">explore actions never chosen: {E(string.Join(", ", unused))}</p>");
    }

    public static string Describe(RunEvent e) => e.Ev switch
    {
        "symbol" when e.Symbol is { } s =>
            $"{(s.Kind == Core.Symbols.SymbolKind.Full ? "full" : "diff")} screen={s.Screen ?? "-"} dialog={s.Dialog ?? "-"} " +
            string.Join(" ", s.Values.Select(p => $"{p.Key}={p.Value?.ToJsonString() ?? "null"}")),
        "log" => $"log [{e.Level}] {e.Message}",
        "probe.event" => $"probe event {e.Message} {e.Data?["data"]?.ToJsonString() ?? ""}".TrimEnd(),
        "mark" => $"MARK {e.Message}",
        "action" => $"{e.Op} {e.Data?["key"]}{(e.Data?["text"] is { } t ? $"=\"{t}\"" : "")} {(e.Ok == true ? "ok" : "FAILED: " + e.Error)}",
        "step.start" => $"step {e.Step} start",
        "step.end" => $"step {e.Step} end: {e.Data?["outcome"]}",
        "launch" or "close" or "command" => $"{e.Ev} {(e.Ok == true ? "ok" : "FAILED: " + e.Error)} {e.Data?.ToJsonString()}",
        "check" => $"check {e.Data?["name"]} {e.Data?["result"]} ({e.Data?["tries"]} tries): {e.Data?["reason"]}{(e.Data?["last"] is { } last ? $" last line \"{last}\"" : "")}",
        _ => $"{e.Ev} {e.Error} {e.Data?.ToJsonString()}".Trim(),
    };
}
