using System.Diagnostics;
using System.Text.Json.Nodes;
using StateScope.Core.Accessibility;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// 1.52A(Linux 対応 L-2、spec 03 §3.1.5): Linux のデスクトップアプリ(初回は Qt)を AT-SPI で読み・操作するアダプタ。
/// 端末の書き方は uia と同じ(要素の id は accessible id。Qt は objectName の経路の最後の区切りで当てる)。
/// 合成の入力は使わない: 押すのは Action、入れるのは EditableText、選ぶのは Selection(S-13・S-14)。
/// 操作するのは、起動した(借りた)プロセスとその子孫の PID を持つ AT-SPI のアプリだけ(09 §9.2)。
/// 1.53A: プローブの画面・値を優先する。1.54A: ダイアログの扱い(dialogs:)。まだ無いもの: スクリーンショット、イベントでの起こし(ポーリングだけ)。
/// </summary>
sealed class AtspiAdapter : IAdapter
{
    private readonly TerminalConfig _config;
    private readonly ProcessHost _host = new();
    private readonly IReadOnlyList<string> _masks;
    private readonly Dictionary<string, List<string>> _attrsByElement = new(StringComparer.Ordinal);
    private AtspiBus? _bus;
    private string? _appRef;

    public event Action? Changed { add { } remove { } }

    public int? ProcessId => _host.Id;

    public AtspiAdapter(TerminalConfig config)
    {
        if (!OperatingSystem.IsLinux()) throw new ArgumentException("adapter 'atspi' needs a Linux agent");
        _config = config;
        _masks = config.Screens.Masks ?? Masks.Default;
        foreach (var key in config.Watch.Where(k => k.Contains('.')))
        {
            int i = key.LastIndexOf('.');
            string el = key[..i], attr = key[(i + 1)..];
            if (el is "process" or "window" or "ui") continue;
            if (!_attrsByElement.TryGetValue(el, out var list)) _attrsByElement[el] = list = [];
            list.Add(attr);
        }
    }

    private async Task<AtspiBus> BusAsync() => _bus ??= await AtspiBus.ConnectAsync();

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var src = overrideLaunch ?? _config.Launch ?? throw new InvalidOperationException("no launch settings");
        // Qt に AT-SPI の橋を常に開かせる(書いていなければ)。GTK は既定で開く
        var env = new Dictionary<string, string>(src.Env, StringComparer.Ordinal);
        env.TryAdd("QT_LINUX_ACCESSIBILITY_ALWAYS_ON", "1");
        env.TryAdd("QT_ACCESSIBILITY", "1");
        var launch = new LaunchDef { Path = src.Path, Args = src.Args, WorkDir = src.WorkDir, Env = env, Ready = src.Ready };
        _appRef = null;
        var bus = await BusAsync();
        var p = _host.Start(launch, hidden: false);
        var limit = Duration.Parse(launch.Ready, TimeSpan.FromSeconds(30));
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            if (p.HasExited) throw new InvalidOperationException($"process exited during start (code {p.ExitCode})");
            if (await AppAsync(bus) is { } app)
            {
                var tree = await bus.SnapshotAsync(app, 50);
                if (Ax.Windows(tree, _config.Screens.Main?.Title).Main is { } main)
                    return new JsonObject { ["pid"] = p.Id, ["startupMs"] = sw.ElapsedMilliseconds, ["title"] = main.Name };
            }
            await Task.Delay(100);
        }
        _host.Kill();
        throw new TimeoutException($"no accessible window within {limit.TotalSeconds}s (is accessibility on? Qt: QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1; GTK: GTK_MODULES=gail:atk-bridge)");
    }

    public async Task<JsonNode?> AttachAsync()
    {
        var launch = _config.Launch ?? throw new InvalidOperationException("no launch settings");
        var p = _host.Adopt(launch);
        _appRef = null;
        await BusAsync();
        return new JsonObject { ["pid"] = p.Id };
    }

    public Task CloseAsync() { _appRef = null; return _host.CloseAsync(); }
    public Task KillAsync() { _appRef = null; _host.Crash(); return Task.CompletedTask; }

    /// <summary>対象のプロセス(とその子孫)の AT-SPI のアプリ。</summary>
    private async Task<string?> AppAsync(AtspiBus bus)
    {
        if (_host.Id is not int pid) return null;
        if (_appRef is not null) return _appRef;
        foreach (var app in await bus.AppsAsync())
        {
            int appPid;
            try { appPid = await bus.PidOfAsync(app); } catch (Tmds.DBus.Protocol.DBusExceptionBase) { continue; }
            if (appPid == pid || ProcessHost.Ancestors(appPid).Contains(pid)) return _appRef = app;
        }
        return null;
    }

    private (AxNode? Tree, string? Error) Snapshot()
    {
        try
        {
            var bus = BusAsync().GetAwaiter().GetResult();
            var app = AppAsync(bus).GetAwaiter().GetResult();
            return app is null ? (null, null) : (bus.SnapshotAsync(app).GetAwaiter().GetResult(), null);
        }
        catch (Exception e) when (e is Tmds.DBus.Protocol.DBusExceptionBase or InvalidOperationException)
        {
            _appRef = null;   // アプリが閉じた・つなぎ直した。次の周期で探し直す
            return (null, e.Message);
        }
    }

    private string DialogId(AxNode d) =>
        ScreenResolver.DialogFor(_config.Screens.Dialogs, new DialogWindow(d.Name, "", () => Ax.BodyText(d)));

    /// <summary>
    /// 1.54A: 要素を探す。in があればそのダイアログの下だけ。無ければ主ウィンドウの下、見つからなければ開いているダイアログの下
    /// (ダイアログの扱いの do で押すボタンなど。uia の端末も AutomationId でダイアログの中の要素を見つける)。InDialog = ダイアログの中で見つけた。
    /// </summary>
    private (List<AxNode> Hits, bool InDialog) FindElement(string element, ElementDef? def, AxNode? main, List<AxNode> dialogs)
    {
        if (def?.In is { } dialogId)
            return (dialogs.FirstOrDefault(d => DialogId(d) == dialogId) is { } dlg ? Ax.Find(dlg, element, def) : [], true);
        var hits = main is null ? [] : Ax.Find(main, element, def);
        if (hits.Count > 0) return (hits, false);
        foreach (var d in dialogs)
        {
            var inDlg = Ax.Find(d, element, def);
            if (inDlg.Count > 0) return (inDlg, true);
        }
        return ([], false);
    }

    public Observation Observe(ProbeState probe)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["process.state"] = _host.State };
        // 1.53A: プローブ(Linux でもつながる)の画面と値が優先。プローブが申告する「要素」は AT-SPI で探さない(uia と同じ)
        var (probeScreen, probeValues) = probe.Snapshot();
        var probeElements = ProbeState.Elements(probeValues);
        foreach (var (k, v) in probeValues) if (_config.Watch.Contains(k)) values[k] = TerminalRuntime.Mask(v, _masks);
        if (_host.Id is null) return new Observation(null, null, values);
        var (tree, _) = Snapshot();
        if (tree is null)
        {
            values["process.state"] = _host.State == "running" ? "starting" : _host.State;   // プロセスはあるが、まだ AT-SPI に出ていない
            return new Observation(probeScreen, null, values);
        }
        var (main, dialogs) = Ax.Windows(tree, _config.Screens.Main?.Title);
        string? dialog = dialogs.Count > 0 ? DialogId(dialogs[0]) : null;
        foreach (var (name, attrs) in _attrsByElement)
        {
            if (probeElements.Contains(name)) continue;
            var def = _config.Screens.Elements.GetValueOrDefault(name);
            var (hits, _) = FindElement(name, def, main, dialogs);
            foreach (var attr in attrs)
            {
                var v = def?.All == true && attr is "items" or "count" or "exists"
                    ? attr switch { "count" => hits.Count, "exists" => hits.Count > 0, _ => new JsonArray(hits.Select(h => (JsonNode?)h.Name).ToArray()) }
                    : Ax.Read(hits.FirstOrDefault(), attr);
                values[$"{name}.{attr}"] = TerminalRuntime.Mask(v, def?.Mask is { } m ? _masks.Concat(m).ToList() : _masks);
            }
        }
        string? screen = probeScreen ?? ScreenResolver.Resolve(_config.Screens.Screens, main?.Name, null,
            k => values.TryGetValue(k + ".exists", out var e) ? e?.GetValue<bool>() == true : main is not null && Ax.Find(main, k, _config.Screens.Elements.GetValueOrDefault(k)).Count > 0);
        return new Observation(screen, dialog, values);
    }

    public async Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe)
    {
        var (tree, error) = Snapshot();
        if (tree is null) return new InspectResult { Process = error ?? _host.State };
        var (main, dialogs) = Ax.Windows(tree, _config.Screens.Main?.Title);
        var matches = new Dictionary<string, ElementMatch>(StringComparer.Ordinal);
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (name, def) in request.Elements)
        {
            var scope = def.In is { } d ? dialogs.FirstOrDefault(x => DialogId(x) == d) : main;
            matches[name] = new ElementMatch { Count = scope is null ? 0 : Ax.Find(scope, name, def).Count };
        }
        foreach (var key in request.Keys.Where(k => k.Contains('.')))
        {
            int i = key.LastIndexOf('.');
            string el = key[..i];
            var def = request.Elements.GetValueOrDefault(el);
            var scope = def?.In is { } d ? dialogs.FirstOrDefault(x => DialogId(x) == d) : main;
            values[key] = TerminalRuntime.Mask(Ax.Read(scope is null ? null : Ax.Find(scope, el, def).FirstOrDefault(), key[(i + 1)..]), _masks);
        }
        await Task.CompletedTask;
        return new InspectResult
        {
            Process = _host.State,
            Title = main?.Name,
            Dialog = dialogs.Count > 0 ? DialogId(dialogs[0]) : null,
            Values = values,
            Matches = matches,
        };
    }

    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait) => ActAsync(action, key, text, wait, null);

    /// <summary>
    /// 1.54A(D-1 の atspi 版): dialogWaits(ダイアログの ID → 上限)のダイアログが開いている間は、待ちの期限を「最初に見た時刻 + 上限」まで延ばす。
    /// </summary>
    public async Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits)
    {
        var sw = Stopwatch.StartNew();
        var deadline = wait;
        var bus = await BusAsync();
        var def = _config.Screens.Elements.GetValueOrDefault(key);
        string? lastWhy = null;
        while (true)
        {
            var (tree, error) = Snapshot();
            AxNode? target = null;
            if (tree is not null)
            {
                var (main, dialogs) = Ax.Windows(tree, _config.Screens.Main?.Title);
                if (dialogWaits is not null)
                    foreach (var d in dialogs)
                        if (dialogWaits.TryGetValue(DialogId(d), out var extra) && sw.Elapsed + extra > deadline) deadline = sw.Elapsed + extra;
                var (hits, inDialog) = FindElement(key, def, main, dialogs);
                // モーダルのダイアログが開いている間は、主ウィンドウの要素を押さない(1.44A の D-0 と同じ考え方)。ダイアログの中の要素は押せる
                if (!inDialog && dialogs.Any(d => d.Has(AxState.Modal) || d.Role is AxRole.Alert or AxRole.Dialog))
                    lastWhy = $"blocked by dialog {DialogId(dialogs[0])}";
                else
                {
                    target = hits.FirstOrDefault();
                    lastWhy = target is null ? $"element {key} not found" : !target.Sensitive ? $"element {key} is not enabled" : null;
                }
            }
            else lastWhy = error ?? "no accessible window";
            if (target is not null && lastWhy is null)
            {
                int findMs = (int)sw.ElapsedMilliseconds;
                var call = Stopwatch.StartNew();
                await DoAsync(bus, target, action, key, text);
                return new ActResult((int)sw.ElapsedMilliseconds - (int)call.ElapsedMilliseconds, FindMs: findMs, CallMs: (int)call.ElapsedMilliseconds);
            }
            if (sw.Elapsed >= deadline) throw new InvalidOperationException($"{action} {key}: {lastWhy}");
            await Task.Delay(100);
        }
    }

    private static async Task DoAsync(AtspiBus bus, AxNode target, string action, string key, string? text)
    {
        switch (action)
        {
            case "click":
            {
                var names = await bus.ActionNamesAsync(target.Ref);
                int i = Ax.ClickActionIndex(names);
                if (i < 0) throw new InvalidOperationException($"click {key}: the element has no click action (actions: {string.Join(", ", names)})");
                if (!await bus.DoActionAsync(target.Ref, i)) throw new InvalidOperationException($"click {key}: the action was refused");
                break;
            }
            case "type":
                if (!await bus.SetTextAsync(target.Ref, text ?? "")) throw new InvalidOperationException($"type {key}: the element does not accept text");
                break;
            case "select":
            {
                // 項目を名前で探し、その親(一覧)の Selection で選ぶ(Qt のコンボは子の一覧)
                var all = Ax.Items(target).ToList();
                var (at, whyNot) = ItemPick.Of(text ?? "").Pick([.. all.Select(i => i.Name)], key); // 1.68A: 部分一致・正規表現も
                if (at < 0) throw new InvalidOperationException($"select {key}: {whyNot}");
                var item = all[at];
                var parent = FindParent(target, item) ?? throw new InvalidOperationException($"select {key}: item without parent");
                int index = parent.Children.ToList().IndexOf(item);
                if (!await bus.SelectChildAsync(parent.Ref, index)) throw new InvalidOperationException($"select {key}: the list refused the selection");
                break;
            }
            default:
                throw new InvalidOperationException($"action '{action}' is not supported on atspi terminals (click, type, select)");
        }
    }

    private static AxNode? FindParent(AxNode root, AxNode child)
    {
        if (root.Children.Contains(child)) return root;
        foreach (var c in root.Children) if (FindParent(c, child) is { } p) return p;
        return null;
    }

    /// <summary>
    /// 1.56A(試作 S-15): X11 の上の対象のプロセス(とその子孫)の窓を撮る(ダイアログ・開いた一覧も別の画像に)。
    /// Wayland のそのままの窓・表示の無い環境では画像なし(Linux の検討 L-4)。
    /// </summary>
    public Task<JsonNode?> ScreenshotAsync() => Task.Run<JsonNode?>(() =>
    {
        var images = new JsonArray();
        if (_host.Id is int pid)
            foreach (var shot in X11Capture.Capture(p => p == pid || ProcessHost.Ancestors(p).Contains(pid)))
                images.Add(new JsonObject { ["title"] = shot.Title, ["png"] = Convert.ToBase64String(shot.Png) });
        return new JsonObject { ["images"] = images };
    });

    public Task<JsonNode?> TreeAsync()
    {
        var (tree, error) = Snapshot();
        if (tree is null) return Task.FromResult<JsonNode?>(new JsonObject { ["error"] = error ?? "no accessible application" });
        JsonObject Node(AxNode n) => new()
        {
            ["role"] = n.Role,
            ["name"] = TerminalRuntime.Mask(n.Name, _masks)?.ToString(),
            ["id"] = n.Id,
            ["showing"] = n.Showing,
            ["enabled"] = n.Sensitive,
            ["children"] = new JsonArray(n.Children.Select(c => (JsonNode?)Node(c)).ToArray()),
        };
        return Task.FromResult<JsonNode?>(Node(tree));
    }

    public List<string> DrainTransientDialogs() => [];
    public List<LogLine> DrainLogs() => [];

    public void Dispose()
    {
        _host.Dispose();
        _bus?.DisposeAsync().AsTask().Wait(1000);
    }
}
