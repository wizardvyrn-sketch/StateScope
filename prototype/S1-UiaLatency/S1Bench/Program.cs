// S-1: UIA 読み取りの遅延と、対象アプリへの負荷を測る(使い捨て)。
// 使い方: S1Bench [--ui wpf,winforms] [--counts 100,1000,5000] [--refs 10] [--iter 30] [--seconds 10] [--target path\S1Target.exe]
// 対象は自分で起動した S1Target だけ。読み取りだけで、操作(入力)は一切しない。
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FlaUI.Core;
using FlaUI.UIA3;
using UIA = Interop.UIAutomationClient;

const int NameProp = 30005, AutomationIdProp = 30011, ControlTypeProp = 30003, ValueProp = 30045;

string[] uis = Arg("--ui", "wpf,winforms").Split(',');
int[] counts = Arg("--counts", "100,1000,5000").Split(',').Select(int.Parse).ToArray();
int refCount = int.Parse(Arg("--refs", "10"));
int iter = int.Parse(Arg("--iter", "30"));
int seconds = int.Parse(Arg("--seconds", "10"));
string target = Arg("--target", Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
    @"..\..\..\..\S1Target\bin\Release\net10.0-windows\S1Target.exe")));

Console.WriteLine($"S-1 bench  target={target}");
Console.WriteLine($"cores={Environment.ProcessorCount}  os={Environment.OSVersion}  runtime={Environment.Version}");
Console.WriteLine($"apartment={Thread.CurrentThread.GetApartmentState()}");


var results = new List<Dictionary<string, object>>();
using var flaui = new UIA3Automation();
var uia = new UIA.CUIAutomation8();

if (args.Contains("--diag"))
{
    foreach (var dui in uis)
    using (var t = StartTarget(dui, counts[0], 0, null))
    {
        var r = uia.ElementFromHandle(t.Hwnd);
        var cc = uia.CreateCacheRequest();
        foreach (var p in new[] { NameProp, AutomationIdProp, ControlTypeProp }) cc.AddProperty(p);
        var tc = uia.CreateTrueCondition();
        var slow = new List<(double ms, string what, int kids)>();
        var q = new Queue<(UIA.IUIAutomationElement el, string path)>();
        q.Enqueue(((UIA.IUIAutomationElement)r, "root"));
        while (q.Count > 0)
        {
            var (el, path) = q.Dequeue();
            long t0 = Stopwatch.GetTimestamp();
            var arr = el.FindAllBuildCache(UIA.TreeScope.TreeScope_Children, tc, cc);
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            slow.Add((ms, path, arr.Length));
            for (int i = 0; i < arr.Length; i++)
            {
                var c = arr.GetElement(i);
                q.Enqueue((c, $"{path}/{c.GetCachedPropertyValue(ControlTypeProp)}:{c.GetCachedPropertyValue(AutomationIdProp)}:{c.GetCachedPropertyValue(NameProp)}"));
            }
        }
        Console.WriteLine($"{dui}: calls={slow.Count} total={slow.Sum(x => x.ms):F1} ms");
        foreach (var x in slow.OrderByDescending(x => x.ms).Take(8)) Console.WriteLine($"  {x.ms,8:F2} ms kids={x.kids} {x.what}");
    }
    return 0;
}


foreach (var ui in uis)
foreach (var count in counts)
{
    Console.WriteLine();
    Console.WriteLine($"=== {ui} count={count} ===");
    var row = new Dictionary<string, object> { ["ui"] = ui, ["count"] = count };
    results.Add(row);

    // ---- 1回目の起動: 読み取りの遅延と負荷(stamp は変化させない) ----
    using (var t = StartTarget(ui, count, 0, row))
    {
        var root = uia.ElementFromHandle(t.Hwnd);
        string[] refIds = Enumerable.Range(0, refCount).Select(i => $"e{(long)i * count / refCount}").ToArray();

        // (a) 参照要素の探索(AutomationId で1個ずつ FindFirst)。モデルの読み込み直後に1回だけ行う想定
        var found = Array.Empty<UIA.IUIAutomationElement>();
        row["find_refs_ms"] = Measure("find_refs_ms", 5, () =>
            found = refIds.Select(id => root.FindFirst(UIA.TreeScope.TreeScope_Descendants,
                uia.CreatePropertyCondition(AutomationIdProp, id))).ToArray());
        if (found.Any(e => e is null)) throw new Exception("ref element not found (AutomationId mismatch?)");

        // (b) 保持した参照要素の値を、キャッシュなしで1個ずつ読む(要素数ぶんのプロセス間呼び出し)
        row["refs_live_ms"] = Measure("refs_live_ms", iter, () => { foreach (var e in found) _ = e.GetCurrentPropertyValue(ValueProp); });

        // (b') 同じことを FlaUI の API で(ラッパーの上乗せ分を見る)
        var win = t.App.GetMainWindow(flaui)!;
        var flauiRefs = refIds.Select(id => win.FindFirstDescendant(cf => cf.ByAutomationId(id))!).ToArray();
        row["refs_live_flaui_ms"] = Measure("refs_live_flaui_ms", iter, () => { foreach (var e in flauiRefs) _ = e.Patterns.Value.Pattern.Value.Value; });

        // (c) 参照要素をキャッシュ要求で1回にまとめて読む(AutomationId の OR 条件で FindAllBuildCache)
        var refCond = uia.CreateOrConditionFromArray(refIds.Select(id => uia.CreatePropertyCondition(AutomationIdProp, id)).ToArray());
        var refCache = uia.CreateCacheRequest();
        refCache.AddProperty(AutomationIdProp);
        refCache.AddProperty(ValueProp);
        refCache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_None;
        int refHits = 0;
        row["refs_cached_ms"] = Measure("refs_cached_ms", iter, () =>
        {
            var arr = root.FindAllBuildCache(UIA.TreeScope.TreeScope_Descendants, refCond, refCache);
            refHits = arr.Length;
            for (int i = 0; i < arr.Length; i++) _ = arr.GetElement(i).GetCachedPropertyValue(ValueProp);
        });
        row["refs_cached_hits"] = refHits;

        // (c') 保持した参照要素ごとに BuildUpdatedCache(呼び出し回数は (b) と同じ)
        var oneCache = uia.CreateCacheRequest();
        oneCache.AddProperty(ValueProp);
        row["refs_updatedcache_ms"] = Measure("refs_updatedcache_ms", iter, () => { foreach (var e in found) _ = e.BuildUpdatedCache(oneCache).GetCachedPropertyValue(ValueProp); });

        // (d) 全ツリーをキャッシュなしで読む(要素ごとに4項目ずつ取りにいく)
        int fullCount = 0;
        row["full_live_ms"] = Measure("full_live_ms", Math.Max(2, iter / 10), () =>
        {
            var arr = root.FindAll(UIA.TreeScope.TreeScope_Descendants, uia.CreateTrueCondition());
            fullCount = arr.Length;
            for (int i = 0; i < arr.Length; i++)
            {
                var e = arr.GetElement(i);
                _ = e.GetCurrentPropertyValue(NameProp);
                _ = e.GetCurrentPropertyValue(AutomationIdProp);
                _ = e.GetCurrentPropertyValue(ControlTypeProp);
                _ = e.GetCurrentPropertyValue(ValueProp);
            }
        });
        row["full_elements"] = fullCount;

        // (e) 全ツリーをキャッシュ要求で1回に読む
        var fullCache = uia.CreateCacheRequest();
        foreach (var p in new[] { NameProp, AutomationIdProp, ControlTypeProp, ValueProp }) fullCache.AddProperty(p);
        fullCache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_None;
        var trueCond = uia.CreateTrueCondition();
        Action fullCached = () =>
        {
            var arr = root.FindAllBuildCache(UIA.TreeScope.TreeScope_Descendants, trueCond, fullCache);
            for (int i = 0; i < arr.Length; i++) _ = arr.GetElement(i).GetCachedPropertyValue(ValueProp);
        };
        row["full_cached_ms"] = Measure("full_cached_ms", Math.Max(3, iter / 5), fullCached);

        // (f) 全ツリーを1回の呼び出しで: ルートに TreeScope_Subtree のキャッシュ要求を付けて BuildUpdatedCache し、
        //     キャッシュ済みの子をたどる(条件による探索をしない)
        var subtreeCache = uia.CreateCacheRequest();
        foreach (var p in new[] { NameProp, AutomationIdProp, ControlTypeProp, ValueProp }) subtreeCache.AddProperty(p);
        subtreeCache.TreeScope = UIA.TreeScope.TreeScope_Subtree;
        subtreeCache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_None;
        int subtreeCount = 0;
        Action fullSubtree = () =>
        {
            var cached = root.BuildUpdatedCache(subtreeCache);
            subtreeCount = WalkCached(cached) - 1;
        };
        row["full_subtree_ms"] = Measure("full_subtree_ms", Math.Max(3, iter / 5), fullSubtree);
        row["full_subtree_elements"] = subtreeCount;

        // (g) 階層ごとに FindAllBuildCache(TreeScope_Children) でたどる(ノードの数だけ呼び出す)
        var childCache = uia.CreateCacheRequest();
        foreach (var p in new[] { NameProp, AutomationIdProp, ControlTypeProp, ValueProp }) childCache.AddProperty(p);
        int bfsCount = 0, bfsCalls = 0;
        row["full_children_bfs_ms"] = Measure("full_children_bfs_ms", Math.Max(2, iter / 10), () =>
        {
            bfsCount = 0; bfsCalls = 0;
            var queue = new Queue<UIA.IUIAutomationElement>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var arr = queue.Dequeue().FindAllBuildCache(UIA.TreeScope.TreeScope_Children, trueCond, childCache);
                bfsCalls++;
                for (int i = 0; i < arr.Length; i++) { bfsCount++; queue.Enqueue(arr.GetElement(i)); }
            }
        });
        row["full_children_bfs_elements"] = bfsCount;
        row["full_children_bfs_calls"] = bfsCalls;

        // ---- 負荷: 何もしない / 参照要素を 200ms ごと / 全ツリーを 200ms ごと(間に合わなければ連続) ----
        row["load_idle"] = Load("load_idle", t.Proc, seconds, 200, () => { });
        row["load_refs_live_200ms"] = Load("load_refs_live_200ms", t.Proc, seconds, 200, () => { foreach (var e in found) _ = e.GetCurrentPropertyValue(ValueProp); });
        row["load_refs_cached_200ms"] = Load("load_refs_cached_200ms", t.Proc, seconds, 200, () =>
        {
            var arr = root.FindAllBuildCache(UIA.TreeScope.TreeScope_Descendants, refCond, refCache);
            for (int i = 0; i < arr.Length; i++) _ = arr.GetElement(i).GetCachedPropertyValue(ValueProp);
        });
        row["load_refs_updatedcache_200ms"] = Load("load_refs_updatedcache_200ms", t.Proc, seconds, 200, () => { foreach (var e in found) _ = e.BuildUpdatedCache(oneCache).GetCachedPropertyValue(ValueProp); });
        row["load_full_cached_200ms"] = Load("load_full_cached_200ms", t.Proc, seconds, 200, fullCached);
        row["load_full_subtree_200ms"] = Load("load_full_subtree_200ms", t.Proc, seconds, 200, fullSubtree);
    }

    // ---- 2回目の起動: 変化から検出までの遅延(stamp に QPC を書かせ、ポーリングで読む) ----
    using (var t = StartTarget(ui, count, 137, null))
    {
        var root = uia.ElementFromHandle(t.Hwnd);
        var stamp = root.FindFirst(UIA.TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(AutomationIdProp, "stamp"));
        foreach (int poll in new[] { 100, 200 })
            row[$"detect_poll{poll}_ms"] = Detect(stamp, poll, seconds);
    }
}

Directory.CreateDirectory("runs");
string outPath = Path.GetFullPath($"runs/s1-{DateTime.Now:yyyyMMdd-HHmmss}.json");
File.WriteAllText(outPath, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine();
Console.WriteLine($"saved {outPath}");
return 0;

// ------------------------------------------------------------------

string Arg(string name, string fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

Target StartTarget(string ui, int count, int mutateMs, Dictionary<string, object>? row)
{
    var sw = Stopwatch.StartNew();
    var app = Application.Launch(new ProcessStartInfo(target, $"--ui {ui} --count {count} --mutate-ms {mutateMs}"));
    var proc = Process.GetProcessById(app.ProcessId);
    IntPtr hwnd = IntPtr.Zero;
    while (sw.Elapsed < TimeSpan.FromSeconds(120))
    {
        proc.Refresh();
        if (proc.MainWindowHandle != IntPtr.Zero && proc.MainWindowTitle.EndsWith(" ready")) { hwnd = proc.MainWindowHandle; break; }
        Thread.Sleep(50);
    }
    if (hwnd == IntPtr.Zero) { app.Kill(); throw new Exception("target did not become ready"); }
    Thread.Sleep(1000); // 起動直後の処理が落ち着くのを待つ
    if (row is not null) row["startup_ms"] = Math.Round(sw.Elapsed.TotalMilliseconds - 1000);
    Console.WriteLine($"  started pid={app.ProcessId} in {sw.ElapsedMilliseconds - 1000} ms");
    return new Target(app, proc, hwnd);
}

Dictionary<string, double> Measure(string label, int n, Action action)
{
    action(); // 1回目は捨てる(UIA のプロキシ作成などの初回コスト)
    var ms = new List<double>();
    var budget = Stopwatch.StartNew();
    for (int i = 0; i < n; i++)
    {
        if (ms.Count >= 2 && budget.Elapsed.TotalSeconds > 15) break; // 遅い計測は 15 秒で打ち切る(最低 2 回)
        long t0 = Stopwatch.GetTimestamp();
        action();
        ms.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
    }
    var s = Stats(ms);
    Console.WriteLine($"  {label,-24} median {s["median"],8:F2} ms   p95 {s["p95"],8:F2}   max {s["max"],8:F2}   (n={ms.Count})");
    return s;
}

Dictionary<string, double> Load(string label, Process proc, int secs, int periodMs, Action action)
{
    var self = Process.GetCurrentProcess();
    proc.Refresh(); self.Refresh();
    var cpuT0 = proc.TotalProcessorTime; var cpuS0 = self.TotalProcessorTime;
    var sw = Stopwatch.StartNew();
    int runs = 0; double busy = 0;
    while (sw.Elapsed.TotalSeconds < secs)
    {
        double start = sw.Elapsed.TotalMilliseconds;
        action(); runs++;
        double took = sw.Elapsed.TotalMilliseconds - start; busy += took;
        double wait = periodMs - took;
        if (wait > 0) Thread.Sleep((int)wait);
    }
    double wall = sw.Elapsed.TotalMilliseconds;
    proc.Refresh(); self.Refresh();
    var r = new Dictionary<string, double>
    {
        // 1コアを 100% とした CPU 使用率
        ["target_cpu_pct_of_core"] = Math.Round((proc.TotalProcessorTime - cpuT0).TotalMilliseconds / wall * 100, 2),
        ["bench_cpu_pct_of_core"] = Math.Round((self.TotalProcessorTime - cpuS0).TotalMilliseconds / wall * 100, 2),
        ["reads_per_sec"] = Math.Round(runs / (wall / 1000), 2),
        ["avg_read_ms"] = Math.Round(runs == 0 ? 0 : busy / runs, 2),
    };
    Console.WriteLine($"  {label,-24} target CPU {r["target_cpu_pct_of_core"],6:F2}% of core   bench CPU {r["bench_cpu_pct_of_core"],6:F2}%   {r["reads_per_sec"],6:F2} reads/s   avg {r["avg_read_ms"],7:F2} ms");
    return r;
}

Dictionary<string, double> Detect(UIA.IUIAutomationElement stamp, int pollMs, int secs)
{
    var lat = new List<double>();
    string last = "";
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed.TotalSeconds < secs)
    {
        double start = sw.Elapsed.TotalMilliseconds;
        string v = stamp.GetCurrentPropertyValue(ValueProp) as string ?? "";
        long now = Stopwatch.GetTimestamp();
        if (v != last && long.TryParse(v, out long ts) && ts > 0 && last != "")
            lat.Add((now - ts) * 1000.0 / Stopwatch.Frequency);
        last = v;
        double wait = pollMs - (sw.Elapsed.TotalMilliseconds - start);
        if (wait > 0) Thread.Sleep((int)wait);
    }
    var s = Stats(lat);
    Console.WriteLine($"  detect poll={pollMs}ms         median {s["median"],8:F2} ms   p95 {s["p95"],8:F2}   max {s["max"],8:F2}   (changes seen={lat.Count})");
    return s;
}

static int WalkCached(UIA.IUIAutomationElement e)
{
    int n = 1;
    _ = e.GetCachedPropertyValue(30045);
    var children = e.GetCachedChildren();
    if (children is null) return n;
    for (int i = 0; i < children.Length; i++) n += WalkCached(children.GetElement(i));
    return n;
}

static Dictionary<string, double> Stats(List<double> ms)
{
    if (ms.Count == 0) return new() { ["n"] = 0 };
    var o = ms.OrderBy(x => x).ToArray();
    return new()
    {
        ["n"] = o.Length,
        ["median"] = Math.Round(o[o.Length / 2], 3),
        ["p95"] = Math.Round(o[Math.Min(o.Length - 1, (int)Math.Ceiling(o.Length * 0.95) - 1)], 3),
        ["max"] = Math.Round(o[^1], 3),
        ["mean"] = Math.Round(o.Average(), 3),
    };
}

sealed record Target(Application App, Process Proc, IntPtr Hwnd) : IDisposable
{
    public void Dispose()
    {
        try { App.Close(); } catch { }
        if (!Proc.WaitForExit(5000)) { try { Proc.Kill(); } catch { } }
        App.Dispose();
    }
}

