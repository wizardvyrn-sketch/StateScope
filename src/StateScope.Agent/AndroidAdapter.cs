using System.Text.Json.Nodes;
using StateScope.Core.Android;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// 1.62A(adapter: android、spec 03 §3.1.6、検討 docs/proposals/android-support-2026-12-19.md): エミュレータの上の対象アプリ。
/// 流れと判断は Core の <see cref="AndroidSession"/>(偽の adb・橋渡しで単体テスト)。ここは本物の adb・橋渡し・エミュレータをつなぐだけ。
/// 合成の入力は使わない(意味の操作だけ)。プローブ(A-4)・借りる(attach)・イベントでの起こしはまだ無い(ポーリングだけ)。
/// </summary>
sealed class AndroidAdapter : IAdapter
{
    private readonly TerminalConfig _config;
    private readonly AndroidDef _def;
    private readonly IReadOnlyList<string> _masks;
    private readonly EmulatorHost _emulator = new();
    private Adb? _adb;
    private BridgeClient? _bridge;
    private AndroidSession? _session;

    public event Action? Changed { add { } remove { } }
    public int? ProcessId => null;   // 端末の中の PID はこの PC のプロセスではない(プローブの対応付けに使わない)

    public AndroidAdapter(TerminalConfig config)
    {
        _config = config;
        _def = config.Android ?? throw new ArgumentException($"terminal '{config.Name}': android terminal needs android (package, serial or avd)");
        _masks = config.Screens.Masks ?? Masks.Default;
    }

    private async Task<AndroidSession> SessionAsync()
    {
        if (_session is not null) return _session;
        string serial = _def.Serial ?? await EmulatorHost.StartAsync(_def.Avd!, _emulator);
        _adb = new Adb(serial);
        _bridge = new BridgeClient(_adb, _def);
        var bridge = _bridge;
        return _session = new AndroidSession(_def, _config.Screens, _config.Watch, _adb, () => bridge, log: AgentLog.Info);
    }

    private AndroidSession? Ready => _session;

    public async Task<JsonNode?> LaunchAsync(LaunchDef? launch = null)
    {
        if (launch is not null) throw new InvalidOperationException("android terminals cannot override launch (launchWith)");
        return await (await SessionAsync()).LaunchAsync();
    }

    public Task<JsonNode?> AttachAsync() => throw new InvalidOperationException("attach is not supported on android terminals");

    public Task CloseAsync() => Ready?.CloseAsync() ?? Task.CompletedTask;
    public Task KillAsync() => Ready?.KillAsync() ?? Task.CompletedTask;

    private List<string> MasksOf(string key)
    {
        int i = key.LastIndexOf('.');
        var def = i > 0 ? _config.Screens.Elements.GetValueOrDefault(key[..i]) : null;
        return def?.Mask is { } m ? _masks.Concat(m).ToList() : _masks.ToList();
    }

    public Observation Observe(ProbeState probe)
    {
        if (Ready is not { } s) return new Observation(null, null, new Dictionary<string, JsonNode?> { ["process.state"] = "notStarted" });
        var o = s.Observe();
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (k, v) in o.Values) values[k] = k is "process.state" or "ui.blocked" ? v : TerminalRuntime.Mask(v, MasksOf(k));
        return new Observation(o.Screen, o.Dialog, values);
    }

    public async Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe)
    {
        if (Ready is not { } s) return new InspectResult { Process = "notStarted" };
        var r = await s.InspectAsync(request);
        return r with { Values = r.Values.ToDictionary(p => p.Key, p => TerminalRuntime.Mask(p.Value, MasksOf(p.Key))) };
    }

    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait) => ActAsync(action, key, text, wait, null);

    public async Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits)
    {
        var s = Ready ?? throw new InvalidOperationException("the app is not started");
        var r = await s.ActAsync(action, key, text, wait, dialogWaits);
        if (r.ViaAncestor is { } up) AgentLog.Info($"android: {action} {key} via ancestor {up}");
        return new ActResult(r.WaitedMs, FindMs: r.FindMs, CallMs: r.CallMs, ViaAncestor: r.ViaAncestor);
    }

    /// <summary>画面の画像(端末の画面全体。adb の screencap)。</summary>
    public async Task<JsonNode?> ScreenshotAsync()
    {
        var images = new JsonArray();
        if (_adb is not null && Ready?.State == "running")
        {
            var png = await _adb.BytesAsync(["exec-out", "screencap", "-p"], TimeSpan.FromSeconds(15));
            if (png.Length > 8) images.Add(new JsonObject { ["title"] = _def.Package, ["png"] = Convert.ToBase64String(png) });
        }
        return new JsonObject { ["images"] = images };
    }

    public async Task<JsonNode?> TreeAsync()
    {
        if (Ready is not { } s) return new JsonObject { ["error"] = "the app is not started" };
        try { return await s.TreeAsync(n => TerminalRuntime.Mask(n, _masks)?.ToString()); }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidOperationException) { return new JsonObject { ["error"] = e.Message }; }
    }

    public List<string> DrainTransientDialogs() => [];
    public List<LogLine> DrainLogs() => [];

    public void Dispose()
    {
        try { _session?.CloseAsync().Wait(5000); } catch (Exception) { }
        _bridge?.Dispose();
        _emulator.Dispose();
    }
}
