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
        new("validate", "<defs> [--system file]", "check definition files (schema and cross references). --system (also for export, run, observe, check and explore): use another file of the definitions folder in place of system.yaml, to run the same scenarios in another environment, for example system.web.yaml"),
        new("export", "<defs> --index [--system file] [--out file]", "write an index of the definitions as JSON (statescope-index/1: terminals, element selectors, states, actions, forbidden states, events, dialog handling, constraints, agreements and scenario steps; names only, no input values) for other tools such as a traceability ledger"),
        new("run", "<defs> [--system file] [--scenario id,...] [--attach term,...] [--watch] [--no-interim] [--stop-on-failure | --no-stop-on-failure] [--seed n] [--episodes n] [--shrink [runs]] [--out dir] [--triage] [--ai-command claude] [--junit file] [--history 10] [--no-notify]", "run scenarios against the agents and judge them (--junit: also write a JUnit XML file for CI; --history: compare with that many earlier runs with the same labels, 0 = off; system.yaml notify runs a command at the end unless --no-notify; exit 0 also when every finding is a known issue in known.yaml); findings that are already certain are printed while running (--watch: run again on every save; --seed / --episodes: explore scenarios; --shrink: cut a failing explore run down to a short replay; a scenario stops about 1 s after a failure becomes certain unless it says stopOnFailure: false or you pass --no-stop-on-failure)"),
        new("observe", "<defs> [--system file] [--seconds 60] [--reset cmd,...] [--launch term,...] [--attach term,...] [--settle 2s] [--no-interim] [--draft [name]] [--out dir]", "record and judge what people do, without a scenario (K-4 ③); defaults from system.yaml 'observe'; prints findings as they become certain; type a line + Enter to mark a test step; --draft: also record their operations (uia terminals, listen only) and write a scenario draft to the run folder (draft.yaml)"),
        new("draft", "<runDir> [--name id] [--defs dir] [--out file]", "write the scenario draft of an 'observe --draft' run again from its record (after changing the definitions)"),
        new("check", "<defs> [--system file] [--terminal name,...] [--launch | --attach] [--goto url-or-path]", "check the screens' element selectors and the model's states against what is on screen now (--goto: move web terminals there first)"),
        new("rejudge", "<runDir | runsDir> [--defs dir] [--write]", "judge a past run again with the current model and show the difference (a folder of runs: judge every run in it and list only those whose verdict or findings change)"),
        new("report", "<runDir> [--junit file]", "write the HTML report and Markdown summary of a run again (--junit: also a JUnit XML file)"),
        new("triage", "<runDir> [--ai-command claude] [--max-tokens 50000] [--dry-run]", "let AI sort 'needs review' items into bug suspects and model candidates"),
        new("explore", "<defs> [--system file] --terminal name [--launch] [--seconds 0] [--out dir]", "save each screen's full element tree (for drafting models)"),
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
                "validate" => Validate(a, stdout, stderr),
                "export" => Export(a, stdout, stderr),
                "run" => RunScenarios(a, stdout, stderr, observe: false),
                "observe" => RunScenarios(a, stdout, stderr, observe: true),
                "check" => Check.Run(a, stdout, stderr),
                "draft" => Draft(a.Positional(0, "runDir"), a.Option("--name"), a.Option("--defs"), a.Option("--out"), stdout),
                "rejudge" => RejudgeAny(a.Positional(0, "runDir"), a.Option("--defs"), a.Flag("--write"), stdout, stderr),
                "report" => Report(a.Positional(0, "runDir"), a.Option("--junit"), stdout),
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

    /// <summary>1.69A: 定義を読む。--system があれば、system.yaml の代わりにそのファイル。</summary>
    public static DefinitionSet LoadDefs(Args a)
    {
        if (a.Flag("--system") && string.IsNullOrWhiteSpace(a.Option("--system"))) throw new UsageException("--system needs a file in the definitions folder (for example system.web.yaml)");
        return DefinitionSet.Load(a.Positional(0, "defs"), system: a.Option("--system"));
    }

    /// <summary>
    /// 1.69A: 記録を読み直すときの定義。--defs があればそのフォルダ、無ければ流したときのフォルダと --system のファイル、それも無ければ記録の中の写し(system.yaml になっている)。
    /// </summary>
    private static DefinitionSet DefsOf(List<RunEvent> events, string runDir, string? defsDir, Dictionary<string, DefinitionSet>? loaded = null)
    {
        var start = events.FirstOrDefault(e => e.Ev == "run.start")?.Data;
        string? system = defsDir is null ? start?["systemFile"]?.GetValue<string>() : null;
        defsDir ??= start?["defsRoot"]?.GetValue<string>();
        if (defsDir is null) (defsDir, system) = (Path.Combine(runDir, "defs"), null);
        string key = Path.GetFullPath(defsDir) + "|" + system;
        if (loaded is not null && loaded.TryGetValue(key, out var hit)) return hit;
        var d = DefinitionSet.Load(defsDir, system: system);
        if (loaded is not null) loaded[key] = d;
        return d;
    }

    private static int Validate(Args a, TextWriter stdout, TextWriter stderr)
    {
        var d = LoadDefs(a);
        var errors = d.Validate();
        foreach (var e in errors) stderr.WriteLine(e);
        if (errors.Count > 0) return ExitUsage;
        stdout.WriteLine($"ok: {d.System.Terminals.Count} terminals, {d.Model.Terminals.Count} modeled, {d.Model.Constraints.Count} constraints, {d.Scenarios.Count} scenarios (model {d.ModelHash})");
        return ExitOk;
    }

    /// <summary>
    /// 1.50A: 定義の索引を書く(spec 04 §4.5.1)。検証の誤りがあれば書かない(索引は検証を通った定義だけ)。
    /// --out なしは標準出力に JSON だけ(ほかの道具へ渡しやすく)。--out は書いた先と件数を 1 行出す。
    /// </summary>
    private static int Export(Args a, TextWriter stdout, TextWriter stderr)
    {
        if (!a.Flag("--index")) throw new UsageException("say what to export: --index");
        var d = LoadDefs(a);
        var errors = d.Validate();
        if (errors.Count > 0)
        {
            foreach (var e in errors) stderr.WriteLine(e);
            return ExitUsage;
        }
        var doc = DefinitionIndex.Build(d);
        string json = DefinitionIndex.ToJson(doc);
        if (a.Option("--out") is { } outFile)
        {
            File.WriteAllText(outFile, json + "\n");
            stdout.WriteLine($"index: {outFile} ({doc.Terminals.Count} terminals, {doc.Terminals.Sum(t => t.States.Count)} states, " +
                $"{doc.Constraints.Count} constraints, {doc.Scenarios.Count} scenarios, model {doc.ModelHash})");
        }
        else stdout.WriteLine(json);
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
            HistoryCount = a.Option("--history") is { } h ? int.Parse(h, System.Globalization.CultureInfo.InvariantCulture) : 10,
            Draft = observe && a.Flag("--draft") ? a.Option("--draft") ?? "" : null,
        };
        if (a.Flag("--watch") && !observe)
        {
            using var wcts = new CancellationTokenSource();
            ConsoleCancelEventHandler onWatchCancel = (_, e) => { e.Cancel = true; wcts.Cancel(); };
            Console.CancelKeyPress += onWatchCancel;
            try { return Watch.Run(a.Positional(0, "defs"), a.Option("--system"), Options, stdout, stderr, wcts.Token); }
            finally { Console.CancelKeyPress -= onWatchCancel; }
        }
        var d = LoadDefs(a);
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
            if (a.Option("--junit") is { } junit) WriteJUnit(junit, j, runner.RunDir, d.System.Name, stdout);
            // 1.47A: 合格でないシナリオの指摘がすべて既知なら終了コード 0(spec 06 §6.7)
            int exit = j.Verdict == Verdict.Pass || runner.Nightly?.AllKnown == true ? ExitOk : ExitFailed;
            if (!observe && !a.Flag("--no-notify") && runner.Nightly is { } nightly) NightlyRun.Notify(d, runner.RunDir, j, nightly, exit, stdout);
            if (a.Flag("--triage") && j.AllFindings.Any(f => f.Kind == "undefined"))
                Triage.Run(runner.RunDir, a.Option("--ai-command") ?? "claude", int.Parse(a.Option("--max-tokens") ?? "50000"), false, stdout, stderr);
            return exit;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>1.48A(G-1、spec 06 §6.8): observe --draft の記録から下書きを作り直す。</summary>
    public static int Draft(string runDir, string? name, string? defsDir, string? outFile, TextWriter stdout)
    {
        runDir = Path.GetFullPath(runDir);
        var eventsPath = Path.Combine(runDir, "events.jsonl");
        if (!File.Exists(eventsPath)) throw new UsageException($"{eventsPath} not found");
        var events = RecordJson.ReadFile(eventsPath);
        bool gone = defsDir is null && !Directory.Exists(events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["defsRoot"]?.GetValue<string>());
        var d = DefsOf(events, runDir, gone ? Path.Combine(runDir, "defs") : defsDir);
        var r = StateScope.Core.Drafting.Drafter.Draft(events, d, name);
        var path = Path.GetFullPath(outFile ?? Path.Combine(runDir, "draft.yaml"));
        File.WriteAllText(path, r.Yaml, new System.Text.UTF8Encoding(false));
        foreach (var note in r.Notes) stdout.WriteLine($"draft: {note}");
        stdout.WriteLine($"draft: {r.Steps} step(s) from {r.Operations} operation event(s) -> {path}");
        return ExitOk;
    }

    /// <summary>過去の記録を今のモデルで判定し直し、結果の差を出す(2.8-3)。</summary>
    public static int Rejudge(string runDir, string? defsDir, bool write, TextWriter stdout, TextWriter stderr)
    {
        runDir = Path.GetFullPath(runDir);
        var eventsPath = Path.Combine(runDir, "events.jsonl");
        if (!File.Exists(eventsPath)) throw new UsageException($"{eventsPath} not found");
        var events = RecordJson.ReadFile(eventsPath);
        var d = DefsOf(events, runDir, defsDir);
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

    private static int Report(string runDir, string? junit, TextWriter stdout)
    {
        runDir = Path.GetFullPath(runDir);
        var events = RecordJson.ReadFile(Path.Combine(runDir, "events.jsonl"));
        var j = Artifacts.ReadJudgement(runDir) ?? throw new UsageException("verdicts.json not found (use rejudge first)");
        string system = events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["system"]?.ToString() ?? "";
        Reporter.Write(runDir, events, j, system);
        stdout.WriteLine(Path.Combine(runDir, "report.html"));
        if (junit is not null) WriteJUnit(junit, j, runDir, system, stdout);
        return ExitOk;
    }

    /// <summary>1.46A(F-3): JUnit の XML を書く(spec 06 §6.5)。</summary>
    private static void WriteJUnit(string path, RunJudgement j, string runDir, string system, TextWriter stdout)
    {
        path = Path.GetFullPath(path);
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JUnit.Build(j, system, Path.Combine(runDir, "report.html"), NightlyRun.ReadKnown(runDir)), new System.Text.UTF8Encoding(false));
        stdout.WriteLine($"junit: {path}");
    }

    /// <summary>
    /// 1.46A(G-3): 実行のフォルダならその 1 つ、実行を並べたフォルダ(直下に events.jsonl のあるフォルダ)ならまとめて再判定する(spec 06 §6.4)。
    /// </summary>
    public static int RejudgeAny(string dir, string? defsDir, bool write, TextWriter stdout, TextWriter stderr)
    {
        dir = Path.GetFullPath(dir);
        if (File.Exists(Path.Combine(dir, "events.jsonl")) || !Directory.Exists(dir)) return Rejudge(dir, defsDir, write, stdout, stderr);
        var runs = Directory.GetDirectories(dir).Where(x => File.Exists(Path.Combine(x, "events.jsonl"))).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (runs.Count == 0) throw new UsageException($"{Path.Combine(dir, "events.jsonl")} not found, and no run folder (with events.jsonl) under {dir}");
        return RejudgeAll(runs, defsDir, write, stdout, stderr);
    }

    private static int RejudgeAll(List<string> runs, string? defsDir, bool write, TextWriter stdout, TextWriter stderr)
    {
        int changed = 0, same = 0, skipped = 0;
        var loaded = new Dictionary<string, DefinitionSet>(StringComparer.OrdinalIgnoreCase);
        var hashes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var runDir in runs)
        {
            string id = Path.GetFileName(runDir);
            try
            {
                var events = RecordJson.ReadFile(Path.Combine(runDir, "events.jsonl"));
                var d = DefsOf(events, runDir, defsDir, loaded);
                hashes.Add(d.ModelHash);
                var before = Artifacts.ReadJudgement(runDir);
                var after = Judge.Run(events, d.Model, d.ModelHash);
                var lines = RejudgeDiff.Lines(before, after);
                if (lines.Count == 0) { same++; continue; }
                changed++;
                stdout.WriteLine($"* {id}: {Name(before?.Verdict)} → {Name(after.Verdict)}");
                foreach (var l in lines) stdout.WriteLine("    " + l);
                if (write)
                {
                    Artifacts.WriteJudgement(runDir, after, "verdicts.json");
                    Reporter.Write(runDir, events, after, d.System.Name, d.Model);
                }
            }
            catch (Exception e) when (e is IOException or DefinitionException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                skipped++;
                stderr.WriteLine($"  {id}: skipped ({e.GetType().Name}: {e.Message})");
            }
        }
        stdout.WriteLine($"rejudged {runs.Count} run(s) with model {string.Join(", ", hashes)}: {changed} changed, {same} unchanged, {skipped} skipped{(write && changed > 0 ? " (verdicts.json rewritten)" : "")}");
        return ExitOk;

        static string Name(Verdict? v) => v?.ToString().ToLowerInvariant() ?? "-";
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
                // 1.68A: 名前の文字か、条件の対応表
                JsonNode PickSchema() => new JsonObject { ["anyOf"] = new JsonArray(new JsonObject { ["type"] = new JsonArray("string", "number") }, new JsonObject
                {
                    ["type"] = "object", ["additionalProperties"] = false,
                    ["properties"] = new JsonObject { ["column"] = new JsonObject { ["type"] = new JsonArray("string", "integer") }, ["equal"] = new JsonObject(), ["contains"] = new JsonObject(), ["pattern"] = new JsonObject { ["type"] = "string" }, ["selected"] = new JsonObject { ["const"] = true } },
                }) };
                if (ctx.TypeInfo.Type == typeof(PickMap) && node is JsonObject pm) pm["additionalProperties"] = PickSchema();
                if (ctx.PropertyInfo is { Name: "row" } pi && pi.DeclaringType == typeof(CellDef)) return PickSchema();
                return node;
            },
        };
        foreach (var (name, type) in new (string, Type)[] { ("system", typeof(SystemDef)), ("screens", typeof(ScreensDef)), ("model", typeof(ModelDef)), ("scenario", typeof(ScenarioDef)), ("known", typeof(KnownDef)) })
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
