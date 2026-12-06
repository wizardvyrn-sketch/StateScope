using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;
using StateScope.Core.Records;

namespace StateScope.Host;

/// <summary>
/// MCP サーバー(K-6): Claude Code から、定義の検証、端末の現在の状態、シナリオ実行、記録の範囲取得、要確認の一覧、再判定を呼べるようにする。
/// 起動: <c>statescope mcp --defs &lt;定義フォルダ&gt;</c>(標準入出力)。
/// </summary>
public static class McpServer
{
    public static string DefsRoot { get; private set; } = ".";

    public static async Task<int> RunAsync(string defsRoot)
    {
        DefsRoot = Path.GetFullPath(defsRoot);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace); // 標準出力は MCP の通信に使う
        builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<StateScopeTools>();
        await builder.Build().RunAsync();
        return 0;
    }
}

[McpServerToolType]
public sealed class StateScopeTools
{
    private static DefinitionSet Defs() => DefinitionSet.Load(McpServer.DefsRoot);

    private static string RunsRoot => Path.Combine(McpServer.DefsRoot, "runs");

    private static string RunDir(string? runId)
    {
        if (string.IsNullOrEmpty(runId) || runId == "latest")
            return Directory.Exists(RunsRoot)
                ? Directory.EnumerateDirectories(RunsRoot).Where(d => File.Exists(Path.Combine(d, "events.jsonl"))).OrderDescending(StringComparer.Ordinal).FirstOrDefault()
                  ?? throw new InvalidOperationException("no runs yet")
                : throw new InvalidOperationException("no runs yet");
        var dir = Path.Combine(RunsRoot, Path.GetFileName(runId));
        return Directory.Exists(dir) ? dir : throw new InvalidOperationException($"run '{runId}' not found");
    }

    [McpServerTool(Name = "validate"), Description("Validate the definition files (system.yaml, screens, model, scenarios). Returns errors or 'ok'.")]
    public static string Validate()
    {
        try
        {
            var errors = Defs().Validate();
            return errors.Count == 0 ? "ok" : string.Join("\n", errors);
        }
        catch (DefinitionException e) { return e.Message; }
    }

    [McpServerTool(Name = "list_terminals"), Description("List the logical terminals in system.yaml with their adapter, agent and modeled states.")]
    public static string ListTerminals()
    {
        var d = Defs();
        var arr = new JsonArray();
        foreach (var (name, t) in d.System.Terminals)
            arr.Add(new JsonObject
            {
                ["name"] = name,
                ["adapter"] = t.Adapter,
                ["agent"] = t.Agent,
                ["role"] = t.Role,
                ["states"] = new JsonArray(d.Model.Terminals.GetValueOrDefault(name)?.States.Keys.Select(k => (JsonNode)k).ToArray() ?? []),
            });
        return arr.ToJsonString(Artifacts.Pretty);
    }

    [McpServerTool(Name = "current_state"), Description("Connect to the agents and return the current state symbol (screen, dialog, values) and matched model state of each terminal. Does not launch or operate anything.")]
    public static async Task<string> CurrentState(CancellationToken ct)
    {
        var d = Defs();
        var token = File.ReadAllText(d.Resolve(d.System.TokenFile)).Trim();
        var result = new JsonObject();
        foreach (var (agentName, agentDef) in d.System.Agents)
        {
            await using var client = new AgentClient(agentName, agentDef.Address);
            var states = new Dictionary<string, TermState>();
            client.Pushed += (_, m) => { if (m.Symbol is { } s) lock (states) { if (!states.TryGetValue(s.Terminal, out var st)) states[s.Terminal] = st = new TermState(); st.Apply(s); } };
            try
            {
                await client.ConnectAsync(token, ct);
                var status = await client.RequestAsync(Ops.Status, ct: ct);
                // 設定し直さず、エージェントが今持っている端末の全体を送らせる
                foreach (var term in status?["terminals"]?.AsArray().Select(x => x!.GetValue<string>()) ?? [])
                    await client.RequestAsync(Ops.Full, new JsonObject { ["term"] = term }, ct: ct);
                await Task.Delay(500, ct);
                lock (states)
                    foreach (var (term, st) in states)
                    {
                        var o = st.ToJson();
                        if (d.Model.Terminals.TryGetValue(term, out var tm)) o["matchedState"] = Evaluator.MatchState(tm, st);
                        result[term] = o;
                    }
            }
            catch (Exception e) when (e is AgentException or IOException or System.Net.WebSockets.WebSocketException)
            {
                result[$"agent:{agentName}"] = $"unreachable: {e.Message}";
            }
        }
        return result.ToJsonString(Artifacts.Pretty);
    }

    [McpServerTool(Name = "run_scenarios"), Description("Run scenarios (all non-skipped ones if none given) and return the judgement summary. Launches and operates the target applications through the agents.")]
    public static async Task<string> RunScenarios([Description("Scenario ids; empty for all")] string[]? scenarios, CancellationToken ct)
    {
        var d = Defs();
        var output = new StringWriter();
        await using var runner = new Runner(new RunOptions { Defs = d, OutRoot = RunsRoot, Only = scenarios ?? [] }, output);
        var j = await runner.RunAsync(ct);
        return output + "\n" + Reporter.Markdown(RecordJson.ReadFile(Path.Combine(runner.RunDir, "events.jsonl")), j, d.System.Name, null);
    }

    [McpServerTool(Name = "check_screen"), Description("Check the screens' element selectors and the model's states against what each terminal shows now (found / missing / several matches / invalid selector, and which condition of each state fails). Uses the current definition files. Does not launch or operate anything; use it after editing screens or model files.")]
    public static async Task<string> CheckScreen([Description("Terminals to check; empty for all UI and web terminals")] string[]? terminals, CancellationToken ct)
    {
        var d = Defs();
        var terms = terminals is { Length: > 0 } ? terminals.ToList() : d.System.Terminals.Where(t => t.Value.Adapter is "uia" or "web").Select(t => t.Key).ToList();
        var results = await Check.RunAsync(d, terms, Check.Start.None, ct);
        return string.Concat(results.Select(r => r.Text));
    }

    [McpServerTool(Name = "list_runs"), Description("List recorded runs (newest first) with their overall verdict.")]
    public static string ListRuns()
    {
        if (!Directory.Exists(RunsRoot)) return "[]";
        var arr = new JsonArray();
        foreach (var dir in Directory.EnumerateDirectories(RunsRoot).OrderDescending(StringComparer.Ordinal).Take(30))
        {
            var j = Artifacts.ReadJudgement(dir);
            arr.Add(new JsonObject { ["runId"] = Path.GetFileName(dir), ["verdict"] = j?.Verdict.ToString(), ["scenarios"] = j?.Scenarios.Count });
        }
        return arr.ToJsonString(Artifacts.Pretty);
    }

    [McpServerTool(Name = "get_summary"), Description("Markdown summary of a run (verdicts and findings).")]
    public static string GetSummary([Description("Run id, or 'latest'")] string? runId)
    {
        var dir = RunDir(runId);
        var md = Path.Combine(dir, "summary.md");
        return File.Exists(md) ? File.ReadAllText(md) : "no summary";
    }

    [McpServerTool(Name = "list_review_items"), Description("List the 'needs review' items of a run (undefined states), merged by identical state, with their state symbol.")]
    public static string ListReviewItems([Description("Run id, or 'latest'")] string? runId)
    {
        var j = Artifacts.ReadJudgement(RunDir(runId)) ?? throw new InvalidOperationException("no verdicts");
        var arr = new JsonArray();
        foreach (var g in Triage.GroupReviewItems(j))
            arr.Add(new JsonObject
            {
                ["id"] = g.Id,
                ["terminal"] = g.Terminal,
                ["count"] = g.Occurrences.Count,
                ["scenarios"] = new JsonArray(g.Occurrences.Select(o => (JsonNode)o.Scenario).Distinct().ToArray()),
                ["firstOffsetSeconds"] = g.Occurrences[0].Finding.Offset,
                ["state"] = g.State.DeepClone(),
            });
        return arr.ToJsonString(Artifacts.Pretty);
    }

    [McpServerTool(Name = "get_timeline"), Description("Compact timeline (state symbols, logs, actions) of one scenario of a run, optionally limited to a time window (seconds from the scenario start) and terminals.")]
    public static string GetTimeline(
        [Description("Run id, or 'latest'")] string? runId,
        [Description("Scenario id")] string scenario,
        [Description("Start of the window in seconds")] double? from,
        [Description("End of the window in seconds")] double? to,
        [Description("Terminals to include; empty for all")] string[]? terminals)
    {
        var events = RecordJson.ReadFile(Path.Combine(RunDir(runId), "events.jsonl"));
        var start = events.FirstOrDefault(e => e.Ev == "scenario.start" && e.Scenario == scenario)?.Rt ?? throw new InvalidOperationException($"scenario '{scenario}' not in the run");
        var lines = events
            .Where(e => e.Scenario == scenario && e.Ev is not "cpu")
            .Select(e => (Sec: (e.Rt - start).TotalSeconds, Term: e.Terminal ?? e.Symbol?.Terminal, E: e))
            .Where(x => (from is null || x.Sec >= from) && (to is null || x.Sec <= to))
            .Where(x => terminals is not { Length: > 0 } || x.Term is null || terminals.Contains(x.Term))
            .Take(400)
            .Select(x => $"+{x.Sec:0.000} {x.Term ?? "-"} {Reporter.Describe(x.E)}");
        return string.Join("\n", lines);
    }

    [McpServerTool(Name = "rejudge"), Description("Judge a past run again with the current model (no re-execution) and show the differences.")]
    public static string Rejudge([Description("Run id, or 'latest'")] string? runId)
    {
        var output = new StringWriter();
        Cli.Rejudge(RunDir(runId), McpServer.DefsRoot, write: false, output, output);
        return output.ToString();
    }
}
