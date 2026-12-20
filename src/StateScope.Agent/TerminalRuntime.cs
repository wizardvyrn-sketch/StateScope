using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;
using StateScope.Core.Symbols;

namespace StateScope.Agent;

/// <summary>アダプタが読んだ、ある時点の端末の様子。</summary>
sealed record Observation(string? Screen, string? Dialog, Dictionary<string, JsonNode?> Values);

/// <summary>
/// 操作の結果(1.37A)。WaitedMs = 押せるまで待った時間(1.36A)。Pending = UIA の呼び出しが戻らないまま返した(X-8、03 §3.1.4)、
/// Window = その間に開いた窓の記述。Method = "win32"(標準のダイアログのボタンを WM_COMMAND で押した、X-10)。
/// 1.41A(N-1): FindMs = 要素を探し押せると分かるまで(UIA、待ちを含む)、CallMs = 呼び出しの時間(03 の act)。
/// </summary>
sealed record ActResult(int WaitedMs, bool Pending = false, string? Window = null, string? Method = null, int? FindMs = null, int? CallMs = null, bool Reused = false, int? ViaAncestor = null);

/// <summary>
/// 1.43A(N-3): 準備した操作。要素を探し押せると確かめたところまで(FindMs / WaitedMs / Reused)。Call で呼ぶ。
/// </summary>
sealed record PreparedAct(int WaitedMs, int? FindMs, bool Reused, Func<Task<ActResult>> Call);

/// <summary>プラットフォームアダプタ(2.9-2)。UIA / Web / ログ転送 / データ源(http、1.6A)。</summary>
interface IAdapter : IDisposable
{
    /// <summary>起動中のプロセス(プローブの申告を端末に結びつける)。</summary>
    int? ProcessId { get; }

    /// <param name="launch">この起動だけの設定(1.30A、シナリオの launchWith。null なら端末の設定どおり)。</param>
    Task<JsonNode?> LaunchAsync(LaunchDef? launch = null);

    /// <summary>起動済みの同じ実行ファイルのプロセスを借りる(1.4A、run --attach)。閉じるときは手放すだけ。</summary>
    Task<JsonNode?> AttachAsync();

    Task CloseAsync();

    /// <summary>故障の注入(1.8A): 強制終了する。プロセスを持たないアダプタは閉じるだけ。</summary>
    Task KillAsync() => CloseAsync();

    /// <summary>渡した定義で要素を探し、当たった数と値を返す(1.4A、statescope check)。</summary>
    Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe);
    Observation Observe(ProbeState probe);
    /// <summary>操作する。wait は要素が見つかり押せるようになるまで待つ上限(1.36A、X-5)。</summary>
    Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait);

    /// <summary>
    /// 1.43A(N-3): 操作の準備(探して押せると確かめるところまで)。呼び出しは返した Call で行う。
    /// 既定は準備をせず、Call で操作の全体を行う(Web: Playwright は探すと呼ぶを分けない)。
    /// </summary>
    Task<PreparedAct> PrepareAsync(string action, string key, string? text, TimeSpan wait) =>
        Task.FromResult(new PreparedAct(0, null, false, () => ActAsync(action, key, text, wait)));

    /// <summary>
    /// 1.45A(D-1): wait の扱いのダイアログ(ID → 上限)つきの操作。そのダイアログが開いている間は、待ちの期限を「開いた時刻 + 上限」まで延ばす。
    /// 既定はダイアログを見ない(UIA の端末だけが延ばす)。
    /// </summary>
    Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits) =>
        ActAsync(action, key, text, wait);

    Task<PreparedAct> PrepareAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits) =>
        PrepareAsync(action, key, text, wait);

    /// <summary>pending で返した操作の呼び出しが後で戻った(1.37A、X-8)。data: action, key, ms, timedOut?, error?</summary>
    event Action<JsonObject>? ActionDone { add { } remove { } }
    Task<JsonNode?> ScreenshotAsync();
    Task<JsonNode?> TreeAsync();

    /// <summary>変化のきざし(イベント)。届いたらすぐに読み直す。</summary>
    event Action? Changed;

    /// <summary>ポーリングの間に開いて閉じたダイアログ(イベントで捕まえたもの、S-2)。</summary>
    List<string> DrainTransientDialogs();

    /// <summary>ログ転送の新しい行(ログの端末だけ)。</summary>
    List<LogLine> DrainLogs();

    /// <summary>アダプタが自分で受けたプローブの出来事(JS 版のプローブ。1.5A)。C# 版は TerminalRuntime が受ける。</summary>
    List<(DateTimeOffset Time, string Name, JsonObject? Data)> DrainProbeEvents() => [];
}

/// <summary>プローブから申告された画面と値、出来事(1.5A)。</summary>
sealed class ProbeState
{
    private const int MaxEvents = 1000;
    private readonly object _lock = new();
    private string? _screen;
    private readonly Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);
    private readonly Queue<(DateTimeOffset, string, JsonObject?)> _events = new();

    public void Apply(JsonObject msg)
    {
        lock (_lock)
        {
            if (msg.ContainsKey("screen")) _screen = msg["screen"]?.GetValue<string>();
            if (msg["key"]?.GetValue<string>() is { } key) _values[key] = msg["value"]?.DeepClone();
            if (msg["event"]?.GetValue<string>() is { Length: > 0 } name)
            {
                if (_events.Count >= MaxEvents) _events.Dequeue(); // 送られないまま溜まったら古いものから捨てる
                _events.Enqueue((DateTimeOffset.Now, name, msg["data"] as JsonObject is { } d ? d.DeepClone().AsObject() : null));
            }
        }
    }

    public List<(DateTimeOffset Time, string Name, JsonObject? Data)> DrainEvents()
    {
        lock (_lock)
        {
            var list = _events.ToList();
            _events.Clear();
            return list;
        }
    }

    public void Clear()
    {
        lock (_lock) { _screen = null; _values.Clear(); _events.Clear(); }
    }

    public (string? Screen, Dictionary<string, JsonNode?> Values) Snapshot()
    {
        lock (_lock) return (_screen, _values.ToDictionary(p => p.Key, p => p.Value?.DeepClone(), StringComparer.Ordinal));
    }

    /// <summary>申告された値のキー(要素.属性)の要素の部分。画面では探さない要素(1.32A、check)。</summary>
    public static HashSet<string> Elements(IEnumerable<string> keys) =>
        new(keys.Where(k => k.Contains('.')).Select(k => k[..k.LastIndexOf('.')]), StringComparer.Ordinal);

    public static HashSet<string> Elements(Dictionary<string, JsonNode?> values) => Elements(values.Keys);
}

/// <summary>
/// 論理端末1つ: アダプタを持ち、参照要素をポーリングして、変化があれば差分の状態記号を送る(2.3-4)。
/// 周期の既定は 100ms([仮案-04])。イベントが来たら周期を待たずに読む。
/// </summary>
sealed class TerminalRuntime : IDisposable
{
    private readonly TerminalConfig _config;
    private readonly IAdapter _adapter;
    private readonly ProbeState _probe = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    private long _seq;
    private string? _lastScreen, _lastDialog;
    private Dictionary<string, JsonNode?> _last = new(StringComparer.Ordinal);
    private volatile bool _fullRequested = true;
#if WINDOWS
    private OperationRecorder? _recorder; // 1.48A(G-1): observe --draft のとき、人の操作を聞く
#endif
    private readonly System.Collections.Concurrent.ConcurrentQueue<OperationLine> _operations = new();

    public Action<WireMessage>? Sender { get; set; }

    public int? ProcessId => _adapter.ProcessId;
    public string Name => _config.Name;

    public TerminalRuntime(TerminalConfig config)
    {
        _config = config;
        _adapter = config.Adapter switch
        {
#if WINDOWS
            "uia" => new UiaAdapter(config),
#else
            "uia" => throw new ArgumentException("adapter 'uia' needs a Windows agent (this agent runs on " + System.Runtime.InteropServices.RuntimeInformation.OSDescription + ")"),
#endif
            "web" => new WebAdapter(config),
            "android" => new AndroidAdapter(config),   // 1.62A(Windows・Linux の両方)
#if WINDOWS
            "atspi" => throw new ArgumentException("adapter 'atspi' needs a Linux agent"),
#else
            "atspi" => new AtspiAdapter(config),   // 1.52A(Linux 対応 L-2)
#endif
            "log" => new LogAdapter(config),
            "http" => new HttpAdapter(config),
            _ => throw new ArgumentException($"unknown adapter '{config.Adapter}'"),
        };
        _adapter.Changed += () => _wake.Set();
        // 1.37A(X-8): 戻らなかった操作の呼び出しが後で戻ったら、ホストに知らせる(記録の action.done)
        _adapter.ActionDone += data =>
        {
            data["term"] = _config.Name;
            Sender?.Invoke(new WireMessage { Type = "action", Data = data });
            _wake.Set();
        };
    }

    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = $"term:{_config.Name}" };
        if (OperatingSystem.IsWindows()) _thread.SetApartmentState(ApartmentState.MTA);   // 1.51A: アパートメントは Windows だけ(ほかの OS は呼ぶと例外)
        _thread.Start();
    }

    public void ApplyProbe(JsonObject msg)
    {
        _probeSeen = true;
        _probe.Apply(msg);
        _wake.Set();
    }

    // 1.34A(U-1): 借りた(attach)端末にプローブが来ないときの案内。借りた時点から測り、1 回だけ出す
    private volatile bool _probeSeen;
    private DateTimeOffset? _attachedAt;
    private bool _hinted;

    private void HintIfNoProbe()
    {
        if (_attachedAt is not { } at || _hinted || _probeSeen || DateTimeOffset.Now - at < ProbeHint.After) return;
        _hinted = true;
        if (ProbeHint.Expected(_config, _last)) AgentLog.Warn(ProbeHint.Message(_config.Name));
    }

    /// <summary>
    /// 起動する。1.30A(T-3): ホストが args / env を送ってきたら、この起動だけ端末の設定の args / env の代わりに使う
    /// (設定は変えない)。実行ファイル・作業フォルダ・URL は変えさせない。uia / log 以外の端末では断る。
    /// </summary>
    public async Task<JsonNode?> LaunchAsync(string? args = null, Dictionary<string, string>? env = null, bool overridden = false)
    {
        LaunchDef? launch = null;
        if (overridden)
        {
            if (_config.Adapter is not ("uia" or "log") || _config.Launch?.Path is null)
                throw new InvalidOperationException($"terminal '{_config.Name}': launch overrides are only for uia / log terminals with launch.path");
            launch = _config.Launch.With(args, env ?? new());
            AgentLog.Info($"{_config.Name}: launching with the scenario's args / env ({launch.Env.Count} variable(s))");
        }
        _probe.Clear();
        _attachedAt = null; // 起動したアプリにはエージェントがパイプの名前を渡すので、プローブは auto で有効(案内は要らない)
        var r = await _adapter.LaunchAsync(launch);
        _wake.Set();
        return r;
    }

    public async Task<JsonNode?> AttachAsync()
    {
        _probe.Clear();
        var r = await _adapter.AttachAsync();
        _probeSeen = false;
        _hinted = false;
        _attachedAt = DateTimeOffset.Now; // 1.34A: プローブが来なければ案内する(HintIfNoProbe)
        _wake.Set();
        return r;
    }

    public Task<InspectResult> InspectAsync(InspectRequest request) => _adapter.InspectAsync(request, _probe);

    public async Task<JsonNode?> CloseAsync()
    {
        await _adapter.CloseAsync();
        _wake.Set();
        return null;
    }

    /// <summary>故障の注入(1.8A)。設定の faults に kill が無ければ断る。</summary>
    public async Task<JsonNode?> KillAsync()
    {
        if (!_config.Faults.Contains("kill")) throw new InvalidOperationException($"kill is not allowed for terminal '{_config.Name}' (system.yaml faults)");
        await _adapter.KillAsync();
        _wake.Set();
        return null;
    }

    /// <summary>プローブへ命令を送る口(1.31A、Agent が ProbeServer につなぐ)。送れた接続の数を返す。</summary>
    public Func<TerminalRuntime, string, Task<int>>? ProbeCommands { get; set; }

    private int _commandId;

    /// <summary>直前の読み取り(Observe)1 回にかかった時間。まだ読んでいなければ -1(1.41A、N-1)。</summary>
    private volatile int _lastReadMs = -1;

    public async Task<JsonNode?> ActAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits = null)
    {
        if (action == "probe")
        {
            await SendProbeCommandAsync(text ?? "");
            _wake.Set();
            return null;
        }
        var r = await _adapter.ActAsync(action, key, text, wait, dialogWaits);
        _wake.Set();
        return ResultJson(r);
    }

    private PreparedAct? _prepared;

    /// <summary>
    /// 1.43A(N-3、03 の prepare): 操作を準備して保持する(前に準備したものは捨てる)。要素への操作だけ。
    /// 応答は { waitedMs, findMs?, reused?, readMs? }。
    /// </summary>
    public async Task<JsonNode?> PrepareAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits = null)
    {
        if (action is "probe" or "goto" or "reload" or "back") throw new InvalidOperationException($"{action} cannot be prepared (sync works only for element actions)");
        Interlocked.Exchange(ref _prepared, null);
        var p = await _adapter.PrepareAsync(action, key, text, wait, dialogWaits);
        Interlocked.Exchange(ref _prepared, p);
        var res = new JsonObject { ["waitedMs"] = p.WaitedMs };
        if (p.FindMs is { } findMs) res["findMs"] = findMs;
        if (p.Reused) res["reused"] = true;
        if (_lastReadMs >= 0) res["readMs"] = _lastReadMs;
        return res;
    }

    /// <summary>
    /// 1.43A(N-3、03 の fire): 準備した操作を、この機械の時計で時刻 at に呼ぶ。最後の 20 ms は回して待つ(S-10: Task.Delay だけでは
    /// −1〜+7 ms ずれた)。応答は act と同じに lateMs(呼び始めた時刻 − at。負にはならない)を足したもの。
    /// </summary>
    public async Task<JsonNode?> FireAsync(DateTimeOffset at)
    {
        var p = Interlocked.Exchange(ref _prepared, null) ?? throw new InvalidOperationException("nothing is prepared on this terminal");
        var remaining = at - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.FromSeconds(5)) throw new InvalidOperationException($"fire time is {remaining.TotalSeconds:0.0}s ahead (clock skew?)");
        await TimedWait.UntilAsync(remaining);
        int late = (int)Math.Round((DateTimeOffset.UtcNow - at).TotalMilliseconds);
        var r = await p.Call();
        _wake.Set();
        var res = ResultJson(r with { WaitedMs = Math.Max(p.WaitedMs, r.WaitedMs), FindMs = p.FindMs ?? r.FindMs, Reused = p.Reused || r.Reused });
        res["lateMs"] = Math.Max(0, late);
        return res;
    }

    private JsonObject ResultJson(ActResult r)
    {
        var res = new JsonObject { ["waitedMs"] = r.WaitedMs };
        // 1.41A(N-1): 時間の内訳。readMs は直前の読み取り 1 回の時間(読み取りと操作は対象の同じ UI スレッドに問い合わせる)
        if (r.FindMs is { } findMs) res["findMs"] = findMs;
        if (r.CallMs is { } callMs) res["callMs"] = callMs;
        if (r.Reused) res["reused"] = true; // 1.42A(N-2): 保持していた要素を使った
        if (_lastReadMs >= 0) res["readMs"] = _lastReadMs;
        if (r.Pending) res["pending"] = true;
        if (r.Window is not null) res["window"] = r.Window;
        if (r.Method is not null) res["method"] = r.Method;
        if (r.ViaAncestor is { } via) res["viaAncestor"] = via;   // 1.62A(android、検討 Q-8): 押せる祖先へ上って押した段数
        return res;
    }

    /// <summary>
    /// 1.31A(運用試行の改善案 T-2): 命令用のパイプでこの端末のプローブへ1行送る。アダプタに依らない(uia / log の端末)。
    /// 接続が無ければ、起動の直後のことがあるので 3 秒まで待つ。書けたら成功(対象がどう扱ったかはシナリオの reach で確かめる、[仮案-58])。
    /// </summary>
    private async Task SendProbeCommandAsync(string text)
    {
        if (_config.Adapter is not ("uia" or "log"))
            throw new InvalidOperationException($"probe commands work only on uia / log terminals ('{_config.Name}' is {_config.Adapter})");
        if (ProbeCommands is null) throw new InvalidOperationException("probe commands are not available");
        var line = new JsonObject { ["cmd"] = text, ["id"] = Interlocked.Increment(ref _commandId) }.ToJsonString();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            int sent = await ProbeCommands(this, line);
            if (sent > 0)
            {
                AgentLog.Info($"{_config.Name}: probe command sent to {sent} connection(s)");
                return;
            }
            if (sw.Elapsed > TimeSpan.FromSeconds(3))
                throw new InvalidOperationException($"no probe accepts commands on terminal '{_config.Name}' (the probe must register a command handler)");
            await Task.Delay(100);
        }
    }

    public JsonNode? RequestFull()
    {
        _fullRequested = true;
        _wake.Set();
        return null;
    }

    public Task<JsonNode?> ScreenshotAsync() => _adapter.ScreenshotAsync();
    public Task<JsonNode?> TreeAsync() => _adapter.TreeAsync();

    private void Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            _wake.WaitOne(_config.PollMs);
            if (_stop.IsCancellationRequested) break;
            try
            {
                foreach (var line in _adapter.DrainLogs())
                    Sender?.Invoke(new WireMessage { Type = "log", Log = line });

                UpdateRecorder();
                while (_operations.TryDequeue(out var op)) Sender?.Invoke(new WireMessage { Type = "operation", Operation = op });

                // プローブの出来事: モデルに書いた名前だけ送る(1.5A)。ホストがいない間のものは捨てる
                foreach (var (time, name, data) in _probe.DrainEvents().Concat(_adapter.DrainProbeEvents()))
                    if (_config.ProbeEvents.Contains(name))
                        Sender?.Invoke(new WireMessage { Type = "event", Event = new ProbeEventLine { Terminal = _config.Name, Time = time, Name = name, Data = data } });

                foreach (var d in _adapter.DrainTransientDialogs())
                    Emit(new Observation(_lastScreen, d, new Dictionary<string, JsonNode?>(_last, StringComparer.Ordinal)), forceFull: false);

                var readSw = System.Diagnostics.Stopwatch.StartNew();
                var obs = _adapter.Observe(_probe);
                _lastReadMs = (int)readSw.ElapsedMilliseconds;
                Emit(obs, _fullRequested);
                HintIfNoProbe();
            }
            catch (Exception e)
            {
                // 1.40A: どこで落ちたかが分かるように、例外の種類と一番上の呼び出し元を添える(S-9 で閉じる直前に NullReferenceException が出ていた)
                var at = e.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
                AgentLog.Warn($"{_config.Name}: observe failed: {e.GetType().Name}: {e.Message}{(at is null ? "" : $" ({at})")}");
            }
        }
    }

    /// <summary>
    /// 1.48A(G-1、spec 06 §6.8): recordOperations の uia の端末で、対象のプロセスが動いている間だけ操作を聞く
    /// (起動し直したら新しいプロセスで聞き直す)。ホストがいない間の操作は捨てる。送る前は最大 2,000 件。
    /// </summary>
    private void UpdateRecorder()
    {
#if WINDOWS
        if (!_config.RecordOperations || _config.Adapter != "uia") return;
        var pid = _adapter.ProcessId;
        if (_recorder is { } r && r.Pid != pid) { r.Dispose(); _recorder = null; }
        if (_recorder is null && pid is int p)
            _recorder = new OperationRecorder(_config.Name, p, op =>
            {
                if (Sender is null) return;
                _operations.Enqueue(op);
                while (_operations.Count > 2000) _operations.TryDequeue(out _);
                _wake.Set();
            });
#endif
    }

    private void Emit(Observation obs, bool forceFull)
    {
        var sender = Sender;
        if (sender is null) { _fullRequested = true; return; } // ホストがいない間は送らない。つながったら全体を送る
        var diff = SymbolDiff.Compute(_last, obs.Values);
        bool changed = forceFull || diff.Count > 0 || obs.Screen != _lastScreen || obs.Dialog != _lastDialog;
        if (!changed) return;
        var symbol = new StateSymbol
        {
            Kind = forceFull ? SymbolKind.Full : SymbolKind.Diff,
            Time = DateTimeOffset.Now,
            Terminal = _config.Name,
            Seq = Interlocked.Increment(ref _seq),
            Screen = obs.Screen,
            Dialog = obs.Dialog,
            Values = forceFull ? obs.Values : diff,
        };
        _last = obs.Values;
        _lastScreen = obs.Screen;
        _lastDialog = obs.Dialog;
        if (forceFull) _fullRequested = false;
        sender(new WireMessage { Type = "symbol", Symbol = symbol });
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
        if (_thread is { ThreadState: not ThreadState.Unstarted }) _thread.Join(2000);   // 1.51A: 始める前に失敗した端末も片付けられるように
#if WINDOWS
        _recorder?.Dispose();
#endif
        try { _adapter.CloseAsync().Wait(5000); } catch { }
        _adapter.Dispose();
    }

    /// <summary>値の後処理: マスク(2.3-5)。</summary>
    public static JsonNode? Mask(JsonNode? v, IReadOnlyList<string> masks)
    {
        if (masks.Count == 0 || v is null) return v;
        if (v is JsonArray a) return new JsonArray(a.Select(x => Mask(x, masks)).ToArray());
        if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) return JsonValue.Create(Masks.Apply(s, masks));
        return v;
    }
}

/// <summary>
/// プローブ SDK(C#)の受け口(U-4): 名前付きパイプ <c>statescope-probe</c>。
/// つないできたプロセスの ID で、どの論理端末の申告かを決める(起動したプロセスか、その子孫。1.10A)。
/// 知らないプロセスからの申告は捨てる。どの端末に決めたか・捨てたかは、変わったときにエージェントのログに出す。
/// 線の形は1行1件の JSON(C# の SDK と同じ)なので、ほかの言語でも書ける(probes/node など)。
/// </summary>
sealed class ProbeServer(Func<int, IReadOnlyList<int>, TerminalRuntime?> findByPid) : IDisposable
{
    public const string DefaultPipeName = "statescope-probe";

    /// <summary>環境変数の名前。エージェントが起動するプロセスにパイプの名前を渡す(1.12A)。プローブ SDK はこれを読む。</summary>
    public const string PipeEnv = "STATESCOPE_PROBE_PIPE";

    /// <summary>
    /// このエージェントのパイプの名前(--probe-pipe、既定 statescope-probe。1.12A)。同じ PC で 2 つのエージェントを動かすと
    /// (StateScope 自身の試験で、テスター版と試験対象の版)、同じ名前のパイプを取り合い、申告が別のエージェントに届いて捨てられる。
    /// </summary>
    public static string PipeName { get; set; } = DefaultPipeName;

    private readonly CancellationTokenSource _stop = new();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

    /// <summary>
    /// 1.53A(Linux 対応): Linux のプローブが直接つなぐ Unix ソケットの場所。.NET の名前付きパイプは Linux では
    /// <c>{一時フォルダ}/CoreFxPipe_{名前}</c> の Unix ソケットになる。起動したアプリには環境変数 <see cref="SocketEnv"/> で渡す。
    /// </summary>
    public const string SocketEnv = "STATESCOPE_PROBE_SOCKET";
    public static string SocketPath => Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + PipeName);

    [StructLayout(LayoutKind.Sequential)] private struct UCred { public int Pid; public uint Uid; public uint Gid; }
    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)] private static extern int GetSockOpt(IntPtr fd, int level, int name, out UCred value, ref int length);

    /// <summary>つないできたプロセスの ID。Windows は GetNamedPipeClientProcessId、Linux は Unix ソケットの SO_PEERCRED(1.53A)。分からなければ 0。</summary>
    private static int PeerPid(PipeStream pipe)
    {
        var handle = pipe.SafePipeHandle.DangerousGetHandle();
        if (OperatingSystem.IsWindows()) return GetNamedPipeClientProcessId(handle, out uint pid) ? (int)pid : 0;
        int len = Marshal.SizeOf<UCred>();
        return GetSockOpt(handle, 1 /* SOL_SOCKET */, 17 /* SO_PEERCRED */, out var cred, ref len) == 0 ? cred.Pid : 0;
    }

    public void Start()
    {
        _ = Task.Run(AcceptLoop);
        _ = Task.Run(CommandAcceptLoop);
    }

    /// <summary>命令用のパイプ(1.31A)の名前: 申告用の名前に ".cmd"。</summary>
    public static string CommandPipeName => PipeName + ".cmd";

    /// <summary>命令用のパイプの接続1つ。端末は送るときに、申告と同じ規則(起動したプロセスかその子孫)で決める。</summary>
    private sealed class CommandSink(NamedPipeServerStream pipe, int pid, IReadOnlyList<int> ancestors)
    {
        public NamedPipeServerStream Pipe { get; } = pipe;
        public int Pid { get; } = pid;
        public IReadOnlyList<int> Ancestors { get; } = ancestors;
        public SemaphoreSlim Gate { get; } = new(1, 1);
    }

    private readonly List<CommandSink> _sinks = new();

    /// <summary>
    /// 1.31A(運用試行の改善案 T-2): 命令用のパイプ(エージェントは書くだけ)で待ち受ける。命令の受け口を登録したプローブだけがつなぐ。
    /// 申告用と分けるのは、同期の入出力のプローブ(Python の標準の open())で、読み込みの待ちが申告の書き込みを止めるため(試作 S-7)。
    /// </summary>
    private async Task CommandAcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(CommandPipeName, PipeDirection.Out, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
            }
            catch
            {
                server.Dispose();
                if (_stop.IsCancellationRequested) return;
                await Task.Delay(500);
                continue;
            }
            int pid = PeerPid(server);
            var sink = new CommandSink(server, pid, ProcessHost.Ancestors(pid));
            lock (_sinks)
            {
                // 終わったプロセスの接続を捨てる(書くだけのパイプでは、相手が閉じたことは書くまで分からない)
                foreach (var dead in _sinks.Where(s => !ProcessAlive(s.Pid)).ToList()) Drop(dead);
                _sinks.Add(sink);
            }
            AgentLog.Info($"probe command channel connected: pid={pid}");
        }
    }

    /// <summary>この端末に対応付く命令用の接続すべてに1行書く。書けた接続の数。書けなかった接続は捨てる。</summary>
    public async Task<int> SendCommandAsync(TerminalRuntime term, string line)
    {
        List<CommandSink> targets;
        lock (_sinks) targets = _sinks.Where(s => findByPid(s.Pid, s.Ancestors) == term).ToList();
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        int sent = 0;
        foreach (var s in targets)
        {
            await s.Gate.WaitAsync();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)); // 相手が読まずにバッファが満ちたら諦める
                await s.Pipe.WriteAsync(bytes, cts.Token);
                await s.Pipe.FlushAsync(cts.Token);
                sent++;
            }
            catch (Exception e)
            {
                AgentLog.Info($"probe command channel pid={s.Pid}: dropped ({e.GetType().Name})");
                lock (_sinks) Drop(s);
            }
            finally { s.Gate.Release(); }
        }
        return sent;
    }

    private void Drop(CommandSink s)
    {
        _sinks.Remove(s);
        try { s.Pipe.Dispose(); } catch { }
    }

    private static bool ProcessAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
            }
            catch
            {
                server.Dispose();
                if (_stop.IsCancellationRequested) return;
                await Task.Delay(500);
                continue;
            }
            _ = Task.Run(() => Serve(server));
        }
    }

    private async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            int pid = PeerPid(pipe);
            var ancestors = ProcessHost.Ancestors(pid);
            AgentLog.Info($"probe connected: pid={pid} (ancestors {string.Join(",", ancestors)})");
            string? lastTarget = "";
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            while (!_stop.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(_stop.Token); } catch { return; }
                if (line is null) { AgentLog.Info($"probe disconnected: pid={pid}"); return; }
                var term = findByPid(pid, ancestors);
                if (term?.Name != lastTarget)
                {
                    lastTarget = term?.Name;
                    AgentLog.Info(term is null
                        ? $"probe pid={pid}: no terminal runs this process or its ancestors; lines are dropped"
                        : $"probe pid={pid} -> terminal {term.Name}");
                }
                if (term is null) continue;
                try
                {
                    if (JsonNode.Parse(line) is JsonObject o) term.ApplyProbe(o);
                }
                catch (JsonException)
                {
                }
            }
        }
    }

    public void Dispose() => _stop.Cancel();
}
