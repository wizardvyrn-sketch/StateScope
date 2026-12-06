using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Protocol;

namespace StateScope.Host;

/// <summary>
/// 事前セットアップの補助(concept §5.1): 画面の実物の採取(explore)と、AutomationId 未付与の一覧(lint-ids)。
/// explore は、画面が変わるたびに要素ツリー全体を保存する(人かシナリオが画面をたどる間)。AI が下書きする入力になる。
/// </summary>
public static class Explore
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(Args a, TextWriter stdout, TextWriter stderr)
    {
        var d = DefinitionSet.Load(a.Positional(0, "defs"));
        var term = a.Option("--terminal") ?? throw new UsageException("--terminal is required");
        if (!d.System.Terminals.TryGetValue(term, out var tdef)) throw new UsageException($"unknown terminal '{term}'");
        var outDir = Path.GetFullPath(a.Option("--out") ?? Path.Combine(d.Root, "runs", "explore"));
        Directory.CreateDirectory(outDir);
        double seconds = double.Parse(a.Option("--seconds") ?? "0");
        return RunAsync(d, term, tdef, outDir, a.Flag("--launch"), seconds, stdout, stderr).GetAwaiter().GetResult();
    }

    private static async Task<int> RunAsync(DefinitionSet d, string term, TerminalDef tdef, string outDir, bool launch, double seconds, TextWriter stdout, TextWriter stderr)
    {
        var token = File.ReadAllText(d.Resolve(d.System.TokenFile)).Trim();
        var agentDef = d.System.Agents[tdef.Agent];
        await using var client = new AgentClient(tdef.Agent, agentDef.Address);
        string? lastScreen = "\0";
        var screenChanged = new SemaphoreSlim(0);
        client.Pushed += (_, m) =>
        {
            if (m.Symbol is { } s && s.Terminal == term && s.Screen != lastScreen) { lastScreen = s.Screen; screenChanged.Release(); }
        };
        await client.ConnectAsync(token, CancellationToken.None);
        var runner = new Runner(new RunOptions { Defs = d, OutRoot = outDir }, TextWriter.Null);
        var config = runner.TerminalConfigFor(term, tdef);
        await client.RequestAsync(Ops.Configure, new JsonObject { ["terminals"] = JsonSerializer.SerializeToNode(new[] { config }, WireJson.Options) });
        if (launch)
        {
            await client.RequestAsync(Ops.Launch, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(90));
            await Task.Delay(1000);
        }

        int saved = 0;
        var until = DateTime.UtcNow.AddSeconds(seconds);
        do
        {
            var tree = await client.RequestAsync(Ops.Tree, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(60));
            var file = Path.Combine(outDir, $"{term}-{Safe(lastScreen == "\0" ? null : lastScreen)}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            var doc = new JsonObject { ["terminal"] = term, ["adapter"] = tdef.Adapter, ["screen"] = lastScreen == "\0" ? null : lastScreen, ["tree"] = tree?.DeepClone() };
            await File.WriteAllTextAsync(file, doc.ToJsonString(Pretty));
            stdout.WriteLine($"saved {file}");
            saved++;
            if (DateTime.UtcNow >= until) break;
            var left = until - DateTime.UtcNow;
            if (!await screenChanged.WaitAsync(left)) break;
            await Task.Delay(500); // 画面の描画が落ち着くまで
        } while (true);

        if (launch) await client.RequestAsync(Ops.Close, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(15));
        stdout.WriteLine($"{saved} tree(s) saved. These files may contain real screen values: keep them out of Git (runs/ is ignored).");
        return Cli.ExitOk;
    }

    private static string Safe(string? s) => string.IsNullOrEmpty(s) ? "unknown" : string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// <summary>保存した要素ツリーから、操作の対象になる種類で AutomationId の無い要素を挙げる(R-2)。</summary>
    public static int LintIds(string path, TextWriter stdout)
    {
        var files = Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.json").Order().ToList() : [path];
        int total = 0;
        foreach (var f in files)
        {
            var doc = JsonNode.Parse(File.ReadAllText(f));
            var windows = doc?["tree"]?["windows"]?.AsArray();
            if (windows is null) { stdout.WriteLine($"{Path.GetFileName(f)}: not a UIA tree (web pages: use data-testid), skipped"); continue; }
            var missing = new List<string>();
            foreach (var w in windows) Walk(w, "", missing);
            total += missing.Count;
            stdout.WriteLine($"{Path.GetFileName(f)}: {missing.Count} element(s) without AutomationId");
            foreach (var m in missing) stdout.WriteLine("  " + m);
        }
        return total == 0 ? Cli.ExitOk : Cli.ExitFailed;
    }

    private static readonly HashSet<string> Interactive = ["Button", "CheckBox", "ComboBox", "Edit", "Hyperlink", "List", "RadioButton", "Slider", "Spinner", "Tab", "Tree", "DataGrid", "SplitButton", "MenuItem", "Text"];

    private static void Walk(JsonNode? n, string path, List<string> missing)
    {
        if (n is null) return;
        var type = n["type"]?.ToString() ?? "?";
        var id = n["id"]?.ToString();
        var name = n["name"]?.ToString();
        var here = $"{path}/{type}{(string.IsNullOrEmpty(id) ? "" : "#" + id)}";
        // 子を持たない Text は値の表示にだけ使われていることが多いので、名前がある場合だけ挙げる
        bool skipText = type == "Text" && string.IsNullOrEmpty(name);
        if (Interactive.Contains(type) && string.IsNullOrEmpty(id) && !skipText && !IsChrome(path))
            missing.Add($"{here} name=\"{name}\"");
        foreach (var c in n["children"]?.AsArray() ?? []) Walk(c, here, missing);
    }

    /// <summary>タイトルバーやスクロールバーなど、ウィンドウの枠の部品は除く。</summary>
    private static bool IsChrome(string path) => path.Contains("/TitleBar") || path.Contains("/ScrollBar") || path.Contains("/MenuBar");
}
