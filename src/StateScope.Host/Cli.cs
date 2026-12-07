using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;
using StateScope.Core.Records;

namespace StateScope.Host;

/// <summary>
/// CLI <c>statescope</c> の入口(concept §5.2, U-7)。テストから呼べるように、出力先を引数で受け取る。
/// 終了コード: 0 = 成功(run は全シナリオ合格)、1 = 使い方・定義の誤り、3 = 判定が合格でない / 実行に失敗。
/// </summary>
public static class Cli
{
    public const int ExitOk = 0;
    public const int ExitUsage = 1;
    public const int ExitFailed = 3;

    private sealed record Command(string Name, string Args, string Summary);

    private static readonly Command[] Commands =
    [
        new("validate", "<defs>", "check definition files (schema and cross references)"),
        new("run", "<defs> [--scenario id,...] [--attach term,...] [--watch] [--no-interim] [--stop-on-failure | --no-stop-on-failure] [--seed n] [--episodes n] [--shrink [runs]] [--out dir] [--triage] [--ai-command claude]", "run scenarios against the agents and judge them; findings that are already certain are printed while running (--watch: run again on every save; --seed / --episodes: explore scenarios; --shrink: cut a failing explore run down to a short replay; a scenario stops about 1 s after a failure becomes certain unless it says stopOnFailure: false or you pass --no-stop-on-failure)"),
        new("observe", "<defs> [--seconds 60] [--reset cmd,...] [--launch term,...] [--attach term,...] [--settle 2s] [--no-interim] [--out dir]", "record and judge what people do, without a scenario (K-4 ③); defaults from system.yaml 'observe'; prints findings as they become certain; type a line + Enter to mark a test step"),
        new("check", "<defs> [--terminal name,...] [--launch | --attach] [--goto url-or-path]", "check the screens' element selectors and the model's states against what is on screen now (--goto: move web terminals there first)"),
        new("rejudge", "<runDir> [--defs dir] [--write]", "judge a past run again with the current model and show the difference"),
        new("report", "<runDir>", "write the HTML report and Markdown summary of a run again"),
        new("triage", "<runDir> [--ai-command claude] [--max-tokens 50000] [--dry-run]", "let AI sort 'needs review' items into bug suspects and model candidates"),
        new("explore", "<defs> --terminal name [--launch] [--seconds 0] [--out dir]", "save each screen's full element tree (for drafting models)"),
        new("lint-ids", "<tree.json | dir>", "list elements without a stable AutomationId in saved element trees"),
        new("schema", "<outDir>", "write JSON Schemas of the definition files (for editor completion and AI drafts)"),
        new("token", "new <path>", "create a random shared token file for the agents"),
        new("mcp", "--defs <defs>", "serve the host as an MCP server (stdio)"),
    ];

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "help" or "-h" or "--help")
        {
            WriteUsage(stdout);
            return ExitOk;
        }
        if (args[0] is "version" or "--version")
        {
            stdout.WriteLine($"statescope {AppInfo.Version} (definition schema {AppInfo.DefinitionSchema})");
            return ExitOk;
        }
        if (Array.Find(Commands, c => c.Name == args[0]) is null)
        {
            stderr.WriteLine($"unknown command: {args[0]}");
            WriteUsage(stderr);
            return ExitUsage;
        }

        var a = new Args(args[1..]);
        try
        {
            return args[0] switch
            {
                "validate" => Validate(a.Positional(0, "defs"), stdout, stderr),
                "run" => RunScenarios(a, stdout, stderr, observe: false),
                "observe" => RunScenarios(a, stdout, stderr, observe: true),
                "check" => Check.Run(a, stdout, stderr),
                "rejudge" => Rejudge(a.Positional(0, "runDir"), a.Option("--defs"), a.Flag("--write"), stdout, stderr),
                "report" => Report(a.Positional(0, "runDir"), stdout),
                "triage" => Triage.Run(Path.GetFullPath(a.Positional(0, "runDir")), a.Option("--ai-command") ?? "claude", int.Parse(a.Option("--max-tokens") ?? "50000"), a.Flag("--dry-run"), stdout, stderr),
                "explore" => Explore.Run(a, stdout, stderr),
                "lint-ids" => Explore.LintIds(a.Positional(0, "tree.json or dir"), stdout),
                "schema" => Schema(a.Positional(0, "outDir"), stdout),
                "token" => Token(a, stdout),
                "mcp" => McpServer.RunAsync(a.Option("--defs") ?? a.Positional(0, "defs")).GetAwaiter().GetResult(),
                _ => ExitUsage,
            };
        }
        catch (UsageException e)
        {
            stderr.WriteLine($"statescope {args[0]}: {e.Message}");
            return ExitUsage;
        }
        catch (DefinitionException e)
        {
            stderr.WriteLine(e.Message);
            return ExitUsage;
        }
    }

    private static void WriteUsage(TextWriter w)
    {
        w.WriteLine($"statescope {AppInfo.Version}");
        w.WriteLine("usage: statescope <command> [options]");
        w.WriteLine();
        foreach (var c in Commands)
        {
            w.WriteLine($"  {c.Name,-9} {c.Summary}");
            w.WriteLine($"  {"",-9}   {c.Name} {c.Args}");
        }
        w.WriteLine($"  {"version",-9} print the version");
    }

    private static int Validate(string defs, TextWriter stdout, TextWriter stderr)
    {
        var d = DefinitionSet.Load(defs);
        var errors = d.Validate();
        foreach (var e in errors) stderr.WriteLine(e);
        if (errors.Count > 0) return ExitUsage;
        stdout.WriteLine($"ok: {d.System.Terminals.Count} terminals, {d.Model.Terminals.Count} modeled, {d.Model.Constraints.Count} constraints, {d.Scenarios.Count} scenarios (model {d.ModelHash})");
        return ExitOk;
    }

    /// <summary>1.35A(U-2(A)): --stop-on-failure / --no-stop-on-failure(シナリオの指定より優先)。どちらも無ければ null。</summary>
    public static bool? StopOnFailureOption(Args a)
    {
        if (a.Flag("--stop-on-failure") && a.Flag("--no-stop-on-failure")) throw new UsageException("use either --stop-on-failure or --no-stop-on-failure");
        return a.Flag("--stop-on-failure") ? true : a.Flag("--no-stop-on-failure") ? false : null;
    }

    private static int RunScenarios(Args a, TextWriter stdout, TextWriter stderr, bool observe)
    {
        RunOptions Options(DefinitionSet d) => new()
        {
            Defs = d,
            OutRoot = a.Option("--out") ?? Path.Combine(d.Root, "runs"),
            Only = a.List("--scenario"),
            Observe = observe ? TimeSpan.FromSeconds(double.Parse(a.Option("--seconds") ?? "60")) : null,
            // 観測の始め方: コマンド行の指定 > system.yaml の observe(P-2)
            ObserveLaunch = a.Flag("--launch") ? a.List("--launch") : d.System.Observe?.Launch ?? [],
            ObserveReset = a.Flag("--reset") ? a.List("--reset") : d.System.Observe?.Reset ?? [],
            ObserveSettle = Duration.Parse(a.Option("--settle") ?? d.System.Observe?.Settle, TimeSpan.FromSeconds(2)),
            Attach = a.List("--attach"),
            InterimEvery = a.Flag("--no-interim") ? null : TimeSpan.FromSeconds(1),
            StopOnFailure = StopOnFailureOption(a),
            // 試験者の印(1.7A): 観測の間、コンソールに打った行を印にする(入力が別のところから来るときは読まない)
            MarkInput = observe && !Console.IsInputRedirected ? Console.In : null,
            Bell = observe && !Console.IsOutputRedirected,
            Seed = a.Option("--seed") is { } seed ? int.Parse(seed, System.Globalization.CultureInfo.InvariantCulture) : null,
            Episodes = a.Option("--episodes") is { } ep ? int.Parse(ep, System.Globalization.CultureInfo.InvariantCulture) : 1,
        };
        if (a.Flag("--watch") && !observe)
        {
            using var wcts = new CancellationTokenSource();
            ConsoleCancelEventHandler onWatchCancel = (_, e) => { e.Cancel = true; wcts.Cancel(); };
            Console.CancelKeyPress += onWatchCancel;
            try { return Watch.Run(a.Positional(0, "defs"), Options, stdout, stderr, wcts.Token); }
            finally { Console.CancelKeyPress -= onWatchCancel; }
        }
        var d = DefinitionSet.Load(a.Positional(0, "defs"));
        var errors = d.Validate();
        if (errors.Count > 0)
        {
            foreach (var e in errors) stderr.WriteLine(e);
            return ExitUsage;
        }
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            var runner = new Runner(Options(d), stdout);
            RunJudgement j;
            try { j = runner.RunAsync(cts.Token).GetAwaiter().GetResult(); }
            finally { runner.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            if (a.Flag("--shrink"))
            {
                // 探索で不合格になった回の手順を縮める(1.8A)。縮める実行は記録のフォルダの shrink/ の下に置く
                int budget = a.Option("--shrink") is { } b ? int.Parse(b, System.Globalization.CultureInfo.InvariantCulture) : 12;
                foreach (var o in runner.Explored.Where(o => o.Verdict?.Verdict == Verdict.Fail))
                    Shrinker.RunAsync(d, o, Path.Combine(runner.RunDir, "shrink"), budget, stdout, cts.Token).GetAwaiter().GetResult();
            }
            if (a.Flag("--triage") && j.AllFindings.Any(f => f.Kind == "undefined"))
                Triage.Run(runner.RunDir, a.Option("--ai-command") ?? "claude", int.Parse(a.Option("--max-tokens") ?? "50000"), false, stdout, stderr);
            return j.Verdict == Verdict.Pass ? ExitOk : ExitFailed;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>過去の記録を今のモデルで判定し直し、結果の差を出す(2.8-3)。</summary>
    public static int Rejudge(string runDir, string? defsDir, bool write, TextWriter stdout, TextWriter stderr)
    {
        runDir = Path.GetFullPath(runDir);
        var eventsPath = Path.Combine(runDir, "events.jsonl");
        if (!File.Exists(eventsPath)) throw new UsageException($"{eventsPath} not found");
        var events = RecordJson.ReadFile(eventsPath);
        defsDir ??= events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["defsRoot"]?.GetValue<string>() ?? Path.Combine(runDir, "defs");
        var d = DefinitionSet.Load(defsDir);
        var before = Artifacts.ReadJudgement(runDir);
        var after = Judge.Run(events, d.Model, d.ModelHash);

        stdout.WriteLine($"rejudged with model {after.ModelHash} (was {before?.ModelHash ?? "-"}): {Name(before?.Verdict)} → {Name(after.Verdict)}");
        foreach (var s in after.Scenarios)
        {
            var old = before?.Scenarios.FirstOrDefault(x => x.Id == s.Id);
            string mark = old?.Verdict == s.Verdict ? " " : "*";
            stdout.WriteLine($" {mark} {s.Id}: {Name(old?.Verdict)} → {Name(s.Verdict)}");
            foreach (var st in s.Steps)
            {
                var o = old?.Steps.FirstOrDefault(x => x.Index == st.Index);
                if (o?.Verdict != st.Verdict || o?.Findings.Count != st.Findings.Count)
                    stdout.WriteLine($"     step {st.Index}: {Name(o?.Verdict)} ({o?.Findings.Count ?? 0} findings) → {Name(st.Verdict)} ({st.Findings.Count} findings)");
            }
        }
        string file = write ? "verdicts.json" : $"verdicts.rejudged-{DateTime.Now:yyyyMMdd-HHmmss}.json";
        Artifacts.WriteJudgement(runDir, after, file);
        if (write) Reporter.Write(runDir, events, after, d.System.Name, d.Model);
        stdout.WriteLine($"saved {file}");
        return ExitOk;

        static string Name(Verdict? v) => v?.ToString().ToLowerInvariant() ?? "-";
    }

    private static int Report(string runDir, TextWriter stdout)
    {
        runDir = Path.GetFullPath(runDir);
        var events = RecordJson.ReadFile(Path.Combine(runDir, "events.jsonl"));
        var j = Artifacts.ReadJudgement(runDir) ?? throw new UsageException("verdicts.json not found (use rejudge first)");
        Reporter.Write(runDir, events, j, events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["system"]?.ToString() ?? "");
        stdout.WriteLine(Path.Combine(runDir, "report.html"));
        return ExitOk;
    }

    /// <summary>定義ファイルの JSON Schema を C# の型から作る(U-2: 型が唯一の正)。</summary>
    private static int Schema(string outDir, TextWriter stdout)
    {
        Directory.CreateDirectory(outDir);
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (ctx, node) =>
            {
                if (ctx.TypeInfo.Type == typeof(ExpectValue) && ctx.PropertyInfo is null)
                    return new JsonObject { ["anyOf"] = new JsonArray(new JsonObject { ["type"] = new JsonArray("string", "number", "boolean", "null") }, node) };
                return node;
            },
        };
        foreach (var (name, type) in new (string, Type)[] { ("system", typeof(SystemDef)), ("screens", typeof(ScreensDef)), ("model", typeof(ModelDef)), ("scenario", typeof(ScenarioDef)) })
        {
            var schema = opts.GetJsonSchemaAsNode(type, exporter);
            schema["$schema"] = "https://json-schema.org/draft/2020-12/schema";
            schema["title"] = $"StateScope {name} definition (schema {AppInfo.DefinitionSchema})";
            var path = Path.Combine(outDir, $"{name}.schema.json");
            File.WriteAllText(path, schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            stdout.WriteLine(path);
        }
        return ExitOk;
    }

    private static int Token(Args a, TextWriter stdout)
    {
        if (a.Positional(0, "new") != "new") throw new UsageException("usage: token new <path>");
        var path = a.Positional(1, "path");
        if (File.Exists(path)) throw new UsageException($"{path} already exists (delete it first to make a new token)");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        stdout.WriteLine($"wrote {path} (give the same file to each agent with --token-file; never commit it)");
        return ExitOk;
    }
}

public sealed class UsageException(string message) : Exception(message);

/// <summary>コマンド行の引数: 位置引数、--name value、--flag。</summary>
public sealed class Args
{
    private readonly List<string> _positional = new();
    private readonly Dictionary<string, string?> _options = new(StringComparer.Ordinal);

    public Args(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                _options[args[i]] = hasValue ? args[++i] : null;
            }
            else _positional.Add(args[i]);
        }
    }

    public string Positional(int i, string name) => i < _positional.Count ? _positional[i] : throw new UsageException($"missing <{name}>");
    public string? Option(string name) => _options.GetValueOrDefault(name);
    public bool Flag(string name) => _options.ContainsKey(name);
    public List<string> List(string name) => Option(name)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];
}
