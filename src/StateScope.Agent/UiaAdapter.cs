using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Interop.UIAutomationClient;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// Windows UI Automation のアダプタ(WPF / WinForms)。UIA3 の COM を直接呼ぶ([仮案-06])。
/// S-1 の結果に従い、参照要素は一度見つけて保持し、値は GetCurrentPropertyValue で読む([仮案-04])。
/// 探し直すのは、ウィンドウのタイトル(画面)が変わったときと、見つかっていない要素があるとき(0.3 秒に1回まで)だけ([仮案-05])。
/// 一瞬だけ出るダイアログは、ウィンドウが開いたイベントで捕まえる(S-2 の代わりに実装で確かめる、[仮案-07])。
/// </summary>
sealed class UiaAdapter : IAdapter
{
    private const int PidProp = 30002, NameProp = 30005, AutomationIdProp = 30011, ControlTypeProp = 30003, ClassNameProp = 30012,
        EnabledProp = 30010, OffscreenProp = 30022, PasswordProp = 30019, ValueProp = 30045, ValueAvailableProp = 30043,
        ToggleStateProp = 30086, SelectedProp = 30079, NativeWindowHandleProp = 30020;
    private const int InvokePattern = 10000, SelectionItemPattern = 10010, ValuePattern = 10002, TogglePattern = 10015,
        ExpandCollapsePattern = 10005, LegacyPattern = 10018;
    private const int WindowOpenedEvent = 20016;

    private readonly TerminalConfig _config;
    private readonly CUIAutomation8 _uia = new();
    private readonly ProcessHost _host = new();
    private readonly IReadOnlyList<string> _masks;
    private readonly Dictionary<string, List<string>> _attrsByElement;
    private readonly Dictionary<string, IUIAutomationElement?> _elements = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _transient = new();
    private readonly object _lock = new();
    private IntPtr _main;
    private string? _resolvedTitle;
    private string? _resolvedScreen;
    private DateTime _lastResolve;
    private TimeSpan _resolveBackoff = TimeSpan.FromMilliseconds(300);
    private readonly HashSet<string> _probeElements = new(StringComparer.Ordinal);
    private WindowOpenedHandler? _handler;
    private readonly HashSet<IntPtr> _announced = new(); // 一瞬だけのダイアログとして知らせたウィンドウ(開いている間)
    private volatile bool _disposed;

    public event Action? Changed;

    public int? ProcessId => _host.Id;

    public UiaAdapter(TerminalConfig config)
    {
        _config = config;
        _masks = config.Screens.Masks ?? Masks.Default;
        _attrsByElement = config.Watch
            .Where(k => k.Contains('.'))
            .GroupBy(k => k[..k.LastIndexOf('.')], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(k => k[(k.LastIndexOf('.') + 1)..]).ToList(), StringComparer.Ordinal);
        try
        {
            _handler = new WindowOpenedHandler(OnWindowOpened);
            // イベントの発生時に UIA にプロパティを取らせておく(キャッシュ要求)。一瞬で閉じるダイアログは、
            // 受け手から Current* で読みに行く頃には消えていて読めないことがある(評価で取りこぼした)
            var cr = _uia.CreateCacheRequest();
            cr.AddProperty(PidProp);
            cr.AddProperty(NativeWindowHandleProp);
            // 持ち主のあるウィンドウ(Owner を指定したダイアログ)は、UIA のツリーでは持ち主の子になるので Subtree で受ける
            _uia.AddAutomationEventHandler(WindowOpenedEvent, _uia.GetRootElement(), TreeScope.TreeScope_Subtree, cr, _handler);
        }
        catch (Exception e)
        {
            AgentLog.Warn($"{config.Name}: cannot subscribe to window-opened events: {e.Message}");
            _handler = null;
        }
        new Thread(WatchDialogs) { IsBackground = true, Name = $"dialogs-{config.Name}" }.Start();
    }

    /// <summary>
    /// 対象プロセスのトップレベルのウィンドウを 25ms ごとに数え、新しく開いたダイアログを知らせる。
    /// UIA を通さない(EnumWindows だけ。対象アプリに負荷をかけない)ので、参照要素の探し直しでポーリングが遅れている間も見逃さない。
    /// UIA のウィンドウが開いたイベントは、WPF では届かないことがあった(第一版の評価、[仮案-07])。
    /// </summary>
    private void WatchDialogs()
    {
        while (!_disposed)
        {
            Thread.Sleep(25);
            try
            {
                int? pid = _host.Id;
                if (pid is null) { lock (_lock) _announced.Clear(); continue; }
                var wins = ProcessHost.Windows(pid.Value);
                IntPtr main;
                lock (_lock)
                {
                    main = _main;
                    _announced.RemoveWhere(h => !wins.Any(w => w.Handle == h));
                }
                if (main == IntPtr.Zero || !wins.Any(w => w.Handle == main)) continue; // 主ウィンドウが決まっていない・入れ替わり中
                foreach (var w in wins)
                    if (w.Handle != main) AnnounceDialog(w.Handle, w.Title);
            }
            catch (Exception e)
            {
                AgentLog.Warn($"{_config.Name}: dialog watch failed: {e.Message}");
            }
        }
    }

    private void AnnounceDialog(IntPtr hwnd, string title)
    {
        lock (_lock)
        {
            if (_main == IntPtr.Zero || hwnd == _main) return;
            if (!_announced.Add(hwnd)) return;
            _resolveBackoff = TimeSpan.FromMilliseconds(300);
        }
        var id = ScreenResolver.DialogId(_config.Screens.Dialogs, title);
        if (!string.IsNullOrEmpty(id))
        {
            _transient.Enqueue(id);
            bool named = _config.Screens.Dialogs.Any(d => d.Id == id); // 名前づけに当てはまらないタイトルは画面の値かもしれないので書かない
            AgentLog.Info($"{_config.Name}: dialog opened: {(named ? id : "(unnamed)")}");
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// 主ウィンドウを選ぶ(1.36A、X-2): screens の main の規則、無ければ持ち主の無い窓のうち題名のあるもの、無ければ題名の無いもの。
    /// 今の主ウィンドウ(current)は、規則に当てはまる・題名がある間は保つ(<see cref="ScreenResolver.MainWindow"/>)。選べなければ IntPtr.Zero。
    /// </summary>
    private IntPtr MainOf(List<ProcessHost.Win> wins, IntPtr current)
    {
        var infos = wins.Select(w => new WindowInfo(w.Title, w.ClassName, w.Owner != IntPtr.Zero)).ToList();
        int i = ScreenResolver.MainWindow(infos, _config.Screens.Main, wins.FindIndex(w => w.Handle == current));
        return i < 0 ? IntPtr.Zero : wins[i].Handle;
    }

    /// <summary>窓の一覧の短い説明(起動の時間切れの文に使う)。題名は先頭 40 文字。</summary>
    private static string Describe(List<ProcessHost.Win> wins) =>
        wins.Count == 0 ? "no window" : string.Join(", ", wins.Select(w => $"'{(w.Title.Length > 40 ? w.Title[..40] + "…" : w.Title)}' {w.ClassName}{(w.Owner != IntPtr.Zero ? " (owned)" : "")}"));

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var launch = overrideLaunch ?? _config.Launch ?? throw new InvalidOperationException("no launch settings");
        lock (_lock) { _elements.Clear(); _resolvedTitle = null; _main = IntPtr.Zero; }
        var p = _host.Start(launch, hidden: false);
        var limit = Duration.Parse(launch.Ready, TimeSpan.FromSeconds(30));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var wins = new List<ProcessHost.Win>();
        while (sw.Elapsed < limit)
        {
            if (p.HasExited) throw new InvalidOperationException($"process exited during start (code {p.ExitCode})");
            wins = ProcessHost.Windows(p.Id);
            // 1.36A(X-2): 題名を問わない(以前は題名のある窓だけを待ち、題名の無い主ウィンドウの対象は起動できなかった、S-8)
            var main = MainOf(wins, IntPtr.Zero);
            if (main != IntPtr.Zero)
            {
                lock (_lock) _main = main;
                return new JsonObject { ["pid"] = p.Id, ["startupMs"] = sw.ElapsedMilliseconds, ["title"] = ProcessHost.Title(main) };
            }
            await Task.Delay(100);
        }
        _host.Kill();
        throw new TimeoutException($"main window did not appear within {limit.TotalSeconds}s (open: {Describe(wins)})");
    }

    public Task<JsonNode?> AttachAsync()
    {
        var launch = _config.Launch ?? throw new InvalidOperationException("no launch settings");
        lock (_lock) { _elements.Clear(); _resolvedTitle = null; _main = IntPtr.Zero; }
        var p = _host.Adopt(launch);
        var main = MainOf(ProcessHost.Windows(p.Id), IntPtr.Zero);
        lock (_lock) _main = main;
        return Task.FromResult<JsonNode?>(new JsonObject { ["pid"] = p.Id, ["attached"] = true });
    }

    public Task CloseAsync() => _host.CloseAsync();

    public Task KillAsync() { _host.Crash(); return Task.CompletedTask; }

    /// <summary>
    /// 渡した定義で要素を探し、当たった数と値を返す(statescope check)。保持している参照要素は使わず、毎回ツリーから探す
    /// (1回きりの確認なので、対象アプリへの負荷は問題にならない)。
    /// </summary>
    public Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe) => Task.Run(() =>
    {
        var (probeScreen, probeValues) = probe.Snapshot();
        int? pid = _host.Id;
        if (pid is null) return new InspectResult { Process = _host.State };
        var wins = ProcessHost.Windows(pid.Value);
        IntPtr main;
        lock (_lock) main = MainOf(wins, _main);
        if (main == IntPtr.Zero)
            return wins.Count > 0
                ? new InspectResult { Process = _host.State, Dialog = ScreenResolver.DialogId(_config.Screens.Dialogs, wins[0].Title), ProbeScreen = probeScreen } // 主ウィンドウの規則に当たらない窓だけ
                : new InspectResult { Process = "starting", ProbeScreen = probeScreen };
        var title = ProcessHost.Title(main);
        var dialog = ScreenResolver.DialogId(_config.Screens.Dialogs, wins.FirstOrDefault(w => w.Handle != main)?.Title);
        var root = _uia.ElementFromHandle(main);
        var matches = new Dictionary<string, ElementMatch>(StringComparer.Ordinal);
        var found = new Dictionary<string, IUIAutomationElement?>(StringComparer.Ordinal);
        var allFound = new Dictionary<string, List<Hit>>(StringComparer.Ordinal);
        var probeElements = ProbeState.Elements(probeValues);
        foreach (var (name, def) in request.Elements)
        {
            if (probeElements.Contains(name)) continue; // プローブが申告する要素は探さない(実行と同じ、1.32A)
            try
            {
                if (def.All)
                {
                    var container = Container(root, def);
                    var hits = container is null ? [] : FindAllUnder(container, def, name);
                    allFound[name] = hits;
                    matches[name] = new ElementMatch { Count = hits.Count };
                    continue;
                }
                if (def.Path is { Count: > 0 } path)
                {
                    var e = ByPath(root, path, def.Id ?? name);
                    found[name] = e;
                    matches[name] = new ElementMatch { Count = e is null ? 0 : 1 };
                    continue;
                }
                var cond = def.Name is not null && def.Id is null
                    ? _uia.CreatePropertyCondition(NameProp, def.Name)
                    : _uia.CreatePropertyCondition(AutomationIdProp, def.Id ?? name);
                var arr = root.FindAll(TreeScope.TreeScope_Descendants, cond);
                found[name] = arr.Length > 0 ? arr.GetElement(0) : null;
                matches[name] = new ElementMatch { Count = arr.Length };
            }
            catch (COMException e)
            {
                found[name] = null;
                matches[name] = new ElementMatch { Error = e.Message };
            }
        }
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var key in request.Keys.Where(k => k.Contains('.')))
        {
            var name = key[..key.LastIndexOf('.')];
            var attr = key[(key.LastIndexOf('.') + 1)..];
            if (probeValues.TryGetValue(key, out var pv)) { values[key] = Mask(pv); continue; }
            try { values[key] = allFound.TryGetValue(name, out var hits) ? ReadAll(hits, attr, name) : Read(found.GetValueOrDefault(name), attr, name); }
            catch (COMException) { values[key] = null; }
        }
        return new InspectResult { Process = _host.State, Title = title, Dialog = dialog, ProbeScreen = probeScreen, Values = values, Matches = matches, ProbeElements = [.. probeElements.Order(StringComparer.Ordinal)] };
    });

    public Observation Observe(ProbeState probe)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["process.state"] = _host.State };
        var (probeScreen, probeValues) = probe.Snapshot();
        lock (_lock)
            foreach (var k in probeValues.Keys)
                if (k.Contains('.')) _probeElements.Add(k[..k.LastIndexOf('.')]); // プローブが申告する「要素」は UIA で探さない

        int? pid = _host.Id;
        if (pid is null) return new Observation(null, null, values);

        var wins = ProcessHost.Windows(pid.Value);
        IntPtr main;
        lock (_lock)
        {
            var picked = MainOf(wins, _main);
            if (picked != _main) { _elements.Clear(); _resolvedTitle = null; } // 1.36A: 題名の無い窓から題名のある窓へ乗り換えたときなど
            _main = picked;
            main = _main;
        }
        if (main == IntPtr.Zero)
        {
            if (wins.Count > 0)
            {
                // 1.36A(X-2): 主ウィンドウの規則(main)に当たらない窓だけがある(起動し直した後の確認窓など)。ダイアログとして記録し、何の窓か分かるようにする
                return new Observation(probeScreen, ScreenResolver.DialogId(_config.Screens.Dialogs, wins[0].Title), WithProbe(values, probeValues));
            }
            values["process.state"] = "starting"; // プロセスはあるがウィンドウがまだ無い
            return new Observation(probeScreen, null, WithProbe(values, probeValues));
        }

        var mainTitle = ProcessHost.Title(main);
        var dialogWin = wins.FirstOrDefault(w => w.Handle != main);
        string? dialog = ScreenResolver.DialogId(_config.Screens.Dialogs, dialogWin?.Title);

        IUIAutomationElement root;
        try { root = _uia.ElementFromHandle(main); }
        catch (COMException) { return new Observation(probeScreen, dialog, WithProbe(values, probeValues)); }

        EnsureResolved(root, mainTitle);
        foreach (var (name, attrs) in _attrsByElement)
        {
            lock (_lock) if (_probeElements.Contains(name)) continue;
            IUIAutomationElement? e;
            lock (_lock) e = _elements.GetValueOrDefault(name);
            if (_config.Screens.Elements.GetValueOrDefault(name) is { All: true } allDef)
            {
                // 1.26A: 保持しているのは入れ物。行の数が変わるので、読むたびに入れ物の下を探し直す [仮案-52]
                List<Hit> hits;
                try { hits = e is null ? [] : FindAllUnder(e, allDef, name); }
                catch (COMException)
                {
                    lock (_lock) _elements[name] = null; // 入れ物が消えた。次の周期で探し直す
                    hits = [];
                }
                foreach (var attr in attrs)
                {
                    try { values[$"{name}.{attr}"] = ReadAll(hits, attr, name); }
                    catch (COMException) { values[$"{name}.{attr}"] = attr == "exists" ? false : null; }
                }
                continue;
            }
            foreach (var attr in attrs)
            {
                try
                {
                    values[$"{name}.{attr}"] = Read(e, attr, name);
                }
                catch (COMException)
                {
                    lock (_lock) _elements[name] = null; // 要素が消えた。次の周期で探し直す
                    values[$"{name}.{attr}"] = attr == "exists" ? false : null;
                }
            }
        }

        WithProbe(values, probeValues);
        string? screen = probeScreen ?? ScreenResolver.Resolve(_config.Screens.Screens, mainTitle, null,
            k => values.TryGetValue(k + ".exists", out var v) && v?.GetValue<bool>() == true);
        lock (_lock)
        {
            // 1.12A: タイトルが同じまま画面(ページ)が変わったときも、次の周期で全部探し直す。タブやページを入れ替える画面では、
            // 前のページの要素(同じ ID のもの)を読み続けたり、新しいページの要素が 2 秒まで見つからなかったりした(自己試験で発見)
            if (screen != _resolvedScreen) { _resolvedScreen = screen; _resolvedTitle = null; }
        }
        return new Observation(screen, dialog, values);
    }

    private Dictionary<string, JsonNode?> WithProbe(Dictionary<string, JsonNode?> values, Dictionary<string, JsonNode?> probeValues)
    {
        foreach (var (k, v) in probeValues) if (_config.Watch.Contains(k)) values[k] = Mask(v);
        return values;
    }

    /// <summary>
    /// 参照要素を探す。画面(タイトル)が変わったら全部探し直す。見つからない要素は、0.3 秒から倍々で最大 2 秒の間隔で探し直す
    /// (探索は対象アプリに負荷をかけるため、S-1)。ウィンドウが開いたイベントで間隔を戻す。
    /// </summary>
    private void EnsureResolved(IUIAutomationElement root, string title)
    {
        List<string> todo;
        lock (_lock)
        {
            bool screenChanged = title != _resolvedTitle;
            if (screenChanged) { _elements.Clear(); _resolvedTitle = title; _resolveBackoff = TimeSpan.FromMilliseconds(300); }
            todo = _attrsByElement.Keys.Where(k => !_probeElements.Contains(k) && _elements.GetValueOrDefault(k) is null).ToList();
            if (todo.Count == 0) return;
            if (!screenChanged && DateTime.UtcNow - _lastResolve < _resolveBackoff) return;
            if (!screenChanged) _resolveBackoff = TimeSpan.FromMilliseconds(Math.Min(2000, _resolveBackoff.TotalMilliseconds * 2));
            _lastResolve = DateTime.UtcNow;
        }
        var found = Resolve(root, todo);
        lock (_lock) foreach (var k in todo) _elements[k] = found.GetValueOrDefault(k);
    }

    /// <summary>要素を探す。経路があればそれをたどり、無いものは OR 条件1回で探す([仮案-05])。</summary>
    private Dictionary<string, IUIAutomationElement?> Resolve(IUIAutomationElement root, List<string> names)
    {
        var result = new Dictionary<string, IUIAutomationElement?>(StringComparer.Ordinal);
        var plain = new List<(string Key, int Prop, string Value)>();
        foreach (var n in names)
        {
            var def = _config.Screens.Elements.GetValueOrDefault(n);
            if (def is { All: true })
            {
                result[n] = Container(root, def); // all の要素は入れ物を保持する(当たる要素は読むたびに探す)
                continue;
            }
            if (def?.Path is { Count: > 0 } path)
            {
                result[n] = ByPath(root, path, def.Id ?? n);
                continue;
            }
            if (def?.Name is not null && def.Id is null) plain.Add((n, NameProp, def.Name));
            else plain.Add((n, AutomationIdProp, def?.Id ?? n));
        }
        if (plain.Count == 0) return result;
        try
        {
            var conds = plain.Select(p => _uia.CreatePropertyCondition(p.Prop, p.Value)).ToArray();
            var cond = conds.Length == 1 ? conds[0] : _uia.CreateOrConditionFromArray(conds);
            var cache = _uia.CreateCacheRequest();
            cache.AddProperty(AutomationIdProp);
            cache.AddProperty(NameProp);
            var arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, cache);
            for (int i = 0; i < arr.Length; i++)
            {
                var e = arr.GetElement(i);
                string? aid = e.GetCachedPropertyValue(AutomationIdProp) as string;
                string? name = e.GetCachedPropertyValue(NameProp) as string;
                foreach (var p in plain)
                {
                    if (result.ContainsKey(p.Key)) continue;
                    if ((p.Prop == AutomationIdProp && p.Value == aid) || (p.Prop == NameProp && p.Value == name)) result[p.Key] = e;
                }
            }
        }
        catch (COMException)
        {
        }
        return result;
    }

    private IUIAutomationElement? ByPath(IUIAutomationElement root, List<string> path, string id)
    {
        try
        {
            var cur = root;
            foreach (var step in path.Append(id))
            {
                cur = cur.FindFirst(TreeScope.TreeScope_Children, _uia.CreatePropertyCondition(AutomationIdProp, step));
                if (cur is null) return null;
            }
            return cur;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>当たった要素と、探したときに一緒に取った Name・画面外かどうか。</summary>
    private sealed record Hit(IUIAutomationElement Element, string Name, bool Offscreen);

    /// <summary>
    /// all の要素の入れ物(1.26A)。path があれば各段を子孫として順にたどる(WPF の一覧は AutomationId の無い ScrollViewer などの下にあるため)。
    /// 無ければウィンドウ全体。
    /// </summary>
    private IUIAutomationElement? Container(IUIAutomationElement root, ElementDef def)
    {
        if (def.Path is not { Count: > 0 } path) return root;
        try
        {
            var cur = root;
            foreach (var step in path)
            {
                cur = cur.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(AutomationIdProp, step));
                if (cur is null) return null;
            }
            return cur;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>入れ物の下の、id(AutomationId)か name に当たるすべての子孫(ツリーの順)。1回の探索で Name と画面外かどうかも取る [仮案-52]。</summary>
    private List<Hit> FindAllUnder(IUIAutomationElement container, ElementDef def, string key)
    {
        var cond = def.Name is not null && def.Id is null
            ? _uia.CreatePropertyCondition(NameProp, def.Name)
            : _uia.CreatePropertyCondition(AutomationIdProp, def.Id ?? key);
        var cache = _uia.CreateCacheRequest();
        cache.AddProperty(NameProp);
        cache.AddProperty(OffscreenProp);
        var arr = container.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, cache);
        var list = new List<Hit>(arr?.Length ?? 0);
        for (int i = 0; i < (arr?.Length ?? 0); i++)
        {
            var e = arr!.GetElement(i);
            list.Add(new Hit(e, e.GetCachedPropertyValue(NameProp) as string ?? "", e.GetCachedPropertyValue(OffscreenProp) is true));
        }
        return list;
    }

    /// <summary>all の要素の属性: items = 各要素の Name、count = 数、exists = どれかが画面外でない。ほかは最初の要素(03 §3.1.2)。</summary>
    private JsonNode? ReadAll(List<Hit> hits, string attr, string name) => attr switch
    {
        "items" => new JsonArray(hits.Select(h => (JsonNode?)Mask(h.Name, name)).ToArray()),
        "count" => hits.Count,
        "exists" => hits.Any(h => !h.Offscreen),
        _ => Read(hits.FirstOrDefault()?.Element, attr, name),
    };

    private JsonNode? Read(IUIAutomationElement? e, string attr, string name)
    {
        if (attr == "exists") return e is not null && !(bool)e.GetCurrentPropertyValue(OffscreenProp);
        if (e is null) return null;
        switch (attr)
        {
            case "visible": return !(bool)e.GetCurrentPropertyValue(OffscreenProp);
            case "enabled": return (bool)e.GetCurrentPropertyValue(EnabledProp);
            case "text": return Mask(e.GetCurrentPropertyValue(NameProp) as string, name);
            case "value":
                if ((bool)e.GetCurrentPropertyValue(PasswordProp))
                    return string.IsNullOrEmpty(e.GetCurrentPropertyValue(ValueProp) as string) ? "empty" : "filled"; // 機密値は送らない(2.3-6)
                var v = (bool)e.GetCurrentPropertyValue(ValueAvailableProp) ? e.GetCurrentPropertyValue(ValueProp) as string : e.GetCurrentPropertyValue(NameProp) as string;
                return Mask(v, name);
            case "checked":
                var ts = e.GetCurrentPropertyValue(ToggleStateProp);
                return ts is int t ? t == 1 : null;
            case "count": return Items(e).Count;
            case "items": return new JsonArray(Items(e).Select(s => (JsonNode?)Mask(s, name)).ToArray());
            case "selected":
                var sel = Children(e).FirstOrDefault(c => c.GetCurrentPropertyValue(SelectedProp) is true);
                return sel is null ? null : Mask(sel.GetCurrentPropertyValue(NameProp) as string, name);
            default:
                return null;
        }
    }

    private List<IUIAutomationElement> Children(IUIAutomationElement e)
    {
        var cond = _uia.CreateOrConditionFromArray(new[]
        {
            _uia.CreatePropertyCondition(ControlTypeProp, 50007), // ListItem
            _uia.CreatePropertyCondition(ControlTypeProp, 50029), // DataItem
            _uia.CreatePropertyCondition(ControlTypeProp, 50024), // TreeItem
        });
        var arr = e.FindAll(TreeScope.TreeScope_Children, cond);
        var list = new List<IUIAutomationElement>(arr.Length);
        for (int i = 0; i < arr.Length; i++) list.Add(arr.GetElement(i));
        return list;
    }

    private List<string> Items(IUIAutomationElement e) => Children(e).Select(c => c.GetCurrentPropertyValue(NameProp) as string ?? "").ToList();

    private JsonNode? Mask(JsonNode? v) => TerminalRuntime.Mask(v, _masks);

    private JsonNode? Mask(string? v, string element)
    {
        if (v is null) return null;
        var masks = _config.Screens.Elements.GetValueOrDefault(element)?.Mask is { } m ? _masks.Concat(m).ToList() : _masks;
        return Masks.Apply(v, masks);
    }

    /// <summary>
    /// 操作する。1.36A(X-5、[仮案-59]): 要素が見つかり押せる(enabled)ようになるまで、wait まで 100ms ごとに探し直してから操作する
    /// (起動の直後など、窓は出たがまだ押せない間の操作で中断しない)。待った時間(ms)を返す(待たなければ 0)。
    /// </summary>
    public Task<int> ActAsync(string action, string key, string? text, TimeSpan wait) => Task.Run(async () =>
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int tries = 0;
        IUIAutomationElement e;
        while (true)
        {
            string why;
            int? pid = _host.Id;
            IntPtr main;
            lock (_lock) main = _main;
            if (pid is null) why = "application is not running";
            else if (main == IntPtr.Zero) why = "main window not found";
            else
            {
                IUIAutomationElement? found = null;
                int foundPid = 0;
                bool enabled = false;
                try
                {
                    var root = _uia.ElementFromHandle(main);
                    found = _config.Screens.Elements.GetValueOrDefault(key) is { All: true } allDef
                        ? (Container(root, allDef) is { } c ? FindAllUnder(c, allDef, key).FirstOrDefault()?.Element : null) // all の要素は最初の1つを操作する
                        : Resolve(root, [key]).GetValueOrDefault(key);
                    if (found is not null)
                    {
                        foundPid = (int)found.GetCurrentPropertyValue(PidProp);
                        enabled = (bool)found.GetCurrentPropertyValue(EnabledProp);
                    }
                }
                catch (COMException) { found = null; } // 窓や要素が入れ替わった最中。探し直す
                if (found is null) why = $"element not found: {key}";
                else if (foundPid != pid) throw new InvalidOperationException($"element {key} does not belong to the target application");
                else if (!enabled) why = $"element not enabled: {key}";
                else { e = found; break; }
            }
            if (sw.Elapsed >= wait) throw new InvalidOperationException(tries > 0 ? $"{why} (waited {sw.Elapsed.TotalSeconds:0.0}s)" : why);
            tries++;
            await Task.Delay(100);
        }
        int waited = tries > 0 ? (int)sw.ElapsedMilliseconds : 0;

        switch (action)
        {
            case "click":
                await Invoke(e, key);
                break;
            case "type":
                if (e.GetCurrentPattern(ValuePattern) is not IUIAutomationValuePattern vp) throw new InvalidOperationException($"element {key} does not accept text");
                vp.SetValue(text ?? "");
                break;
            case "select":
                if (e.GetCurrentPattern(ExpandCollapsePattern) is IUIAutomationExpandCollapsePattern ec) { try { ec.Expand(); } catch (COMException) { } }
                var item = e.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(NameProp, text ?? ""))
                    ?? throw new InvalidOperationException($"item '{text}' not found in {key}");
                if (item.GetCurrentPattern(SelectionItemPattern) is not IUIAutomationSelectionItemPattern sp) throw new InvalidOperationException($"item '{text}' cannot be selected");
                sp.Select();
                if (e.GetCurrentPattern(ExpandCollapsePattern) is IUIAutomationExpandCollapsePattern ec2) { try { ec2.Collapse(); } catch (COMException) { } }
                break;
            default:
                throw new ArgumentException($"unknown action '{action}'");
        }
        return waited;
    });

    /// <summary>
    /// 押す。WinForms のボタンがモーダルのダイアログを出すと Invoke が戻らないことがあるので、別のスレッドで呼び、
    /// 2 秒で戻らなければ押せたものとして進む。
    /// </summary>
    private static async Task Invoke(IUIAutomationElement e, string key)
    {
        Action act;
        if (e.GetCurrentPattern(InvokePattern) is IUIAutomationInvokePattern ip) act = ip.Invoke;
        else if (e.GetCurrentPattern(TogglePattern) is IUIAutomationTogglePattern tp) act = tp.Toggle;
        else if (e.GetCurrentPattern(SelectionItemPattern) is IUIAutomationSelectionItemPattern sp) act = sp.Select;
        else if (e.GetCurrentPattern(LegacyPattern) is IUIAutomationLegacyIAccessiblePattern lp) act = lp.DoDefaultAction;
        else throw new InvalidOperationException($"element {key} cannot be clicked");

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() => { try { act(); tcs.TrySetResult(); } catch (Exception ex) { tcs.TrySetException(ex); } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        await Task.WhenAny(tcs.Task, Task.Delay(2000));
        if (tcs.Task.IsFaulted) throw tcs.Task.Exception!.InnerException!;
    }

    private void OnWindowOpened(IUIAutomationElement sender)
    {
        try
        {
            int? pid = _host.Id;
            if (pid is null || sender.CachedProcessId != pid) return;
            IntPtr hwnd = sender.CachedNativeWindowHandle;
            if (hwnd == IntPtr.Zero) return; // ウィンドウそのものではない要素
            if (ProcessHost.IsHelper(hwnd)) return; // 疑似コンソールなどの補助ウィンドウ(1.28B、見張りと同じ一覧)
            // タイトルはウィンドウから読む(ポーリングと同じ)。UIA の Name は、WPF では中身の文字のことがある
            AnnounceDialog(hwnd, ProcessHost.Title(hwnd));
        }
        catch (Exception e)
        {
            AgentLog.Warn($"{_config.Name}: window-opened event dropped: {e.GetType().Name}: {e.Message}");
        }
    }

    public List<string> DrainTransientDialogs()
    {
        var list = new List<string>();
        while (_transient.TryDequeue(out var d)) list.Add(d);
        return list;
    }

    public List<LogLine> DrainLogs() => [];

    public Task<JsonNode?> ScreenshotAsync() => Task.Run<JsonNode?>(() =>
    {
        int? pid = _host.Id;
        var images = new JsonArray();
        if (pid is not null)
            foreach (var w in ProcessHost.Windows(pid.Value))
                if (Capture(w.Handle) is { } png) images.Add(new JsonObject { ["title"] = w.Title, ["png"] = Convert.ToBase64String(png) });
        return new JsonObject { ["images"] = images };
    });

    public Task<JsonNode?> TreeAsync() => Task.Run<JsonNode?>(() =>
    {
        int? pid = _host.Id;
        var windows = new JsonArray();
        if (pid is null) return new JsonObject { ["windows"] = windows };
        var cache = _uia.CreateCacheRequest();
        foreach (var p in new[] { ControlTypeProp, AutomationIdProp, NameProp, ClassNameProp, EnabledProp, OffscreenProp, PasswordProp, ValueProp, ValueAvailableProp })
            cache.AddProperty(p);
        cache.TreeScope = TreeScope.TreeScope_Subtree;
        cache.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
        foreach (var w in ProcessHost.Windows(pid.Value))
        {
            try { windows.Add(Node(_uia.ElementFromHandle(w.Handle).BuildUpdatedCache(cache))); }
            catch (COMException) { }
        }
        return new JsonObject { ["windows"] = windows };
    });

    private JsonObject Node(IUIAutomationElement e)
    {
        bool password = e.GetCachedPropertyValue(PasswordProp) is true;
        string? value = e.GetCachedPropertyValue(ValueAvailableProp) is true ? e.GetCachedPropertyValue(ValueProp) as string : null;
        if (password) value = string.IsNullOrEmpty(value) ? "empty" : "filled";
        var o = new JsonObject
        {
            ["type"] = ControlTypes.Name(e.GetCachedPropertyValue(ControlTypeProp) is int ct ? ct : 0),
            ["id"] = e.GetCachedPropertyValue(AutomationIdProp) as string,
            ["name"] = e.GetCachedPropertyValue(NameProp) is string n ? Masks.Apply(n, _masks) : null,
            ["class"] = e.GetCachedPropertyValue(ClassNameProp) as string,
            ["enabled"] = e.GetCachedPropertyValue(EnabledProp) is true,
            ["offscreen"] = e.GetCachedPropertyValue(OffscreenProp) is true,
        };
        if (value is not null) o["value"] = Masks.Apply(value, _masks);
        var kids = e.GetCachedChildren();
        if (kids is not null && kids.Length > 0)
        {
            var arr = new JsonArray();
            for (int i = 0; i < kids.Length; i++) arr.Add(Node(kids.GetElement(i)));
            o["children"] = arr;
        }
        return o;
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private static byte[]? Capture(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) return null;
        using var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try { PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */); }
            finally { g.ReleaseHdc(hdc); }
            // WPF(GPU 描画)のウィンドウは PrintWindow で中身が黒くなることがある。そのときは画面からその範囲を写す
            // (他のウィンドウに隠れていればそれも写る)
            if (AllBlack(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>タイトルバーより下の中身が、格子状に見た点ですべて黒か。</summary>
    private static bool AllBlack(Bitmap bmp)
    {
        for (int y = bmp.Height / 3; y < bmp.Height - 2; y += Math.Max(1, bmp.Height / 8))
            for (int x = 4; x < bmp.Width - 4; x += Math.Max(1, bmp.Width / 8))
            {
                var c = bmp.GetPixel(x, y);
                if (c.R > 8 || c.G > 8 || c.B > 8) return false;
            }
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        if (_handler is not null)
        {
            try { _uia.RemoveAutomationEventHandler(WindowOpenedEvent, _uia.GetRootElement(), _handler); } catch { }
        }
        _host.Dispose();
    }
}

/// <summary>ウィンドウが開いたイベントの受け手(UIA の COM から呼ばれる)。</summary>
[ComVisible(true)]
public sealed class WindowOpenedHandler(Action<IUIAutomationElement> callback) : IUIAutomationEventHandler
{
    public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) => callback(sender);
}

static class ControlTypes
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [50000] = "Button", [50001] = "Calendar", [50002] = "CheckBox", [50003] = "ComboBox", [50004] = "Edit", [50005] = "Hyperlink",
        [50006] = "Image", [50007] = "ListItem", [50008] = "List", [50009] = "Menu", [50010] = "MenuBar", [50011] = "MenuItem",
        [50012] = "ProgressBar", [50013] = "RadioButton", [50014] = "ScrollBar", [50015] = "Slider", [50016] = "Spinner",
        [50017] = "StatusBar", [50018] = "Tab", [50019] = "TabItem", [50020] = "Text", [50021] = "ToolBar", [50022] = "ToolTip",
        [50023] = "Tree", [50024] = "TreeItem", [50025] = "Custom", [50026] = "Group", [50027] = "Thumb", [50028] = "DataGrid",
        [50029] = "DataItem", [50030] = "Document", [50031] = "SplitButton", [50032] = "Window", [50033] = "Pane", [50034] = "Header",
        [50035] = "HeaderItem", [50036] = "Table", [50037] = "TitleBar", [50038] = "Separator",
    };

    public static string Name(int id) => Names.GetValueOrDefault(id, id.ToString());

    /// <summary>操作の対象になる種類(lint-ids で AutomationId が要る)。</summary>
    public static readonly HashSet<string> Interactive = ["Button", "CheckBox", "ComboBox", "Edit", "Hyperlink", "List", "RadioButton", "Slider", "Spinner", "Tab", "Tree", "DataGrid", "SplitButton", "MenuItem"];
}
