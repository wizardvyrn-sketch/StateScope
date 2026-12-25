using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using StateScope.Core;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// エージェント本体: ホストとの WebSocket、論理端末の管理、プローブの受け口、自身の CPU 使用率の送信。
/// ホストとの接続は同時に1つ。新しい接続が来たら古い接続を切る。
/// </summary>
sealed class Agent : IDisposable
{
    private readonly AgentOptions _options;
    private readonly byte[] _token;
    private readonly ConcurrentDictionary<string, TerminalRuntime> _terminals = new(StringComparer.Ordinal);
    private WebApplication? _web;
    private Session? _session;
    private readonly CancellationTokenSource _stop = new();
    private ProbeServer? _probe;

    public Agent(AgentOptions options, string token)
    {
        _options = options;
        _token = Encoding.UTF8.GetBytes(token);
    }

    public void Start()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{_options.Listen}:{_options.Port}");
        _web = builder.Build();
        _web.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
        _web.Map("/ws", HandleAsync);
        _web.StartAsync().GetAwaiter().GetResult();
        ProbeServer.PipeName = _options.ProbePipe;
        // 1.53A: Linux でも開く(.NET の名前付きパイプは Linux では Unix ソケット。相手の PID は SO_PEERCRED)
        _probe = new ProbeServer(FindByPid);
        _probe.Start();
        _ = Task.Run(CpuLoop);
        AgentLog.Info(OperatingSystem.IsWindows() ? $"listening (probe pipe {ProbeServer.PipeName})" : $"listening (probe socket {ProbeServer.SocketPath})");
    }

    public string StatusText() =>
        $"StateScope Agent {AppInfo.Version}: {(_session is null ? "waiting for host" : "host connected")}, {_terminals.Count} terminal(s)";

    /// <summary>
    /// プローブの申告がどの端末のものか: 起動したプロセス自身か、その子孫(<c>cmd /c</c> などで包んだとき。1.10A、[仮案-46])。
    /// <paramref name="ancestors"/> は申告してきたプロセスの祖先(つながったときに一度だけ求める)。
    /// </summary>
    private TerminalRuntime? FindByPid(int pid, IReadOnlyList<int> ancestors) =>
        _terminals.Values.FirstOrDefault(t => t.ProcessId == pid)
        ?? _terminals.Values.FirstOrDefault(t => t.ProcessId is int tp && ancestors.Contains(tp));

    private async Task HandleAsync(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote is null || !_options.Allow.Any(a => IPAddress.TryParse(a, out var ip) && (ip.Equals(remote) || ip.Equals(remote.MapToIPv4()))))
        {
            AgentLog.Warn($"rejected connection from {remote}");
            ctx.Response.StatusCode = 403;
            return;
        }
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            return;
        }

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var hello = await Session.ReceiveAsync(ws, _stop.Token);
        if (hello is null || hello.Type != "hello" || hello.Token is null ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hello.Token), _token))
        {
            AgentLog.Warn($"rejected host {remote}: bad token");
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "bad token", CancellationToken.None);
            return;
        }

        var session = new Session(ws);
        var old = Interlocked.Exchange(ref _session, session);
        old?.Dispose();
        AgentLog.Info($"host connected from {remote} (host version {hello.Version})");
        session.Send(new WireMessage { Type = "hello", Version = AppInfo.Version, Data = new JsonObject { ["agent"] = _options.Name, ["time"] = DateTimeOffset.Now } });
        foreach (var t in _terminals.Values) t.Sender = session.Send;

        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var msg = await Session.ReceiveAsync(ws, _stop.Token);
                if (msg is null) break;
                if (msg.Type == "req") _ = Task.Run(() => HandleRequest(session, msg));
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _session, null, session) == session)
                foreach (var t in _terminals.Values) t.Sender = null;
            session.Dispose();
            AgentLog.Info("host disconnected");
        }
    }

    private async Task HandleRequest(Session session, WireMessage req)
    {
        WireMessage res;
        try
        {
            var data = await Execute(req.Op ?? "", req.Args ?? new JsonObject());
            res = new WireMessage { Type = "res", Id = req.Id, Ok = true, Data = data };
        }
        catch (Exception e)
        {
            AgentLog.Warn($"{req.Op} failed: {e.Message}");
            res = new WireMessage { Type = "res", Id = req.Id, Ok = false, Error = e.Message };
        }
        session.Send(res);
    }

    private static async Task<bool> StillRunningAfterClose()
    {
        for (int i = 0; i < 20 && Desktop.ScreenSaverRunning(); i++) await Task.Delay(100);
        return Desktop.ScreenSaverRunning();
    }

    private async Task<JsonNode?> Execute(string op, JsonObject args)
    {
        switch (op)
        {
            case Ops.Ping:
                return new JsonObject { ["time"] = DateTimeOffset.Now };
            case Ops.Status:
                return new JsonObject
                {
                    ["agent"] = _options.Name,
                    ["version"] = AppInfo.Version,
                    ["osVersion"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,   // 1.69A: 実行の環境(履歴とレポート)
                    ["interactive"] = Desktop.IsInteractive(),
                    // 1.45A: --keep-awake なら、動いているスクリーンセーバーを先に閉じる(閉じてすぐは動いていると返りうるので少し待つ)
#if WINDOWS
                    ["screensaver"] = _options.KeepAwake && ScreenSaverGuard.CloseIfRunning() ? await StillRunningAfterClose() : Desktop.ScreenSaverRunning(),
#else
                    ["screensaver"] = false,
                    ["os"] = OperatingSystem.IsLinux() ? "linux" : System.Runtime.InteropServices.RuntimeInformation.OSDescription,
#endif
                    ["terminals"] = new JsonArray(_terminals.Keys.Select(k => (JsonNode)k).ToArray()),
                };
            case Ops.Configure:
                var configs = args["terminals"].Deserialize<List<TerminalConfig>>(WireJson.Options) ?? new();
                foreach (var t in _terminals.Values) t.Dispose();
                _terminals.Clear();
                foreach (var c in configs)
                {
                    var rt = new TerminalRuntime(c);
                    if (_session is { } s) rt.Sender = s.Send;
                    rt.ProbeCommands = (t, line) => _probe?.SendCommandAsync(t, line) ?? Task.FromResult(0); // 1.31A
                    _terminals[c.Name] = rt;
                    rt.Start();
                }
                return new JsonObject { ["configured"] = configs.Count };
        }

        var term = args["term"]?.GetValue<string>() ?? throw new ArgumentException("term is required");
        if (!_terminals.TryGetValue(term, out var runtime)) throw new ArgumentException($"terminal '{term}' is not configured on this agent");
        return op switch
        {
            Ops.Launch => await runtime.LaunchAsync(args["args"]?.GetValue<string>(), args["env"]?.Deserialize<Dictionary<string, string>>(), args.ContainsKey("args") || args.ContainsKey("env")),
            Ops.Attach => _options.AllowAttach
                ? await runtime.AttachAsync()
                : throw new InvalidOperationException("attach is disabled on this agent (start it with --allow-attach)"),
            Ops.Inspect => JsonSerializer.SerializeToNode(await runtime.InspectAsync(args.Deserialize<InspectRequest>(WireJson.Options)!), WireJson.Options),
            Ops.Close => await runtime.CloseAsync(),
            Ops.Kill => await runtime.KillAsync(),
            Ops.Act => await runtime.ActAsync(args["action"]!.GetValue<string>(), args["key"]!.GetValue<string>(), args["text"]?.GetValue<string>(),
                TimeSpan.FromMilliseconds(args["waitMs"]?.GetValue<int>() ?? 0), DialogWaits(args)),
            Ops.Prepare => await runtime.PrepareAsync(args["action"]!.GetValue<string>(), args["key"]!.GetValue<string>(), args["text"]?.GetValue<string>(),
                TimeSpan.FromMilliseconds(args["waitMs"]?.GetValue<int>() ?? 0), DialogWaits(args)),   // 1.43A(N-3)
            Ops.Fire => await runtime.FireAsync(args["at"]!.GetValue<DateTimeOffset>()),
            Ops.Full => runtime.RequestFull(),
            Ops.Screenshot => await runtime.ScreenshotAsync(),
            Ops.Tree => await runtime.TreeAsync(),
            _ => throw new ArgumentException($"unknown op '{op}'"),
        };
    }

    /// <summary>自身の CPU 使用率(1コア = 100%)を 5 秒ごとに送る(2.10-2)。</summary>
    /// <summary>1.45A(D-1): 要求の dialogWaits(ダイアログの ID → ミリ秒)。無ければ null。</summary>
    private static Dictionary<string, TimeSpan>? DialogWaits(JsonObject args) =>
        args["dialogWaits"] is JsonObject m && m.Count > 0
            ? m.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => TimeSpan.FromMilliseconds(p.Value!.GetValue<int>()), StringComparer.Ordinal)
            : null;

    private async Task CpuLoop()
    {
        var self = Process.GetCurrentProcess();
        var last = self.TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested)
        {
            try { await Task.Delay(5000, _stop.Token); } catch { return; }
            self.Refresh();
            var now = self.TotalProcessorTime;
            double pct = (now - last).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100;
            last = now;
            sw.Restart();
            _session?.Send(new WireMessage { Type = "cpu", Data = new JsonObject { ["t"] = DateTimeOffset.Now, ["pct"] = Math.Round(pct, 2), ["agent"] = _options.Name } });
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var t in _terminals.Values) t.Dispose();
        _probe?.Dispose();
        _session?.Dispose();
        try { _web?.StopAsync().GetAwaiter().GetResult(); } catch { }
    }
}

/// <summary>ホストとの接続1本。送信は1つのタスクで順に行う(WebSocket は同時送信できない)。</summary>
sealed class Session : IDisposable
{
    private readonly WebSocket _ws;
    private readonly Channel<WireMessage> _out = Channel.CreateBounded<WireMessage>(new BoundedChannelOptions(10000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly CancellationTokenSource _cts = new();

    public Session(WebSocket ws)
    {
        _ws = ws;
        _ = Task.Run(SendLoop);
    }

    public void Send(WireMessage m) => _out.Writer.TryWrite(m);

    private async Task SendLoop()
    {
        try
        {
            await foreach (var m in _out.Reader.ReadAllAsync(_cts.Token))
            {
                var bytes = Encoding.UTF8.GetBytes(WireJson.Serialize(m));
                await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, _cts.Token);
            }
        }
        catch
        {
        }
    }

    public static async Task<WireMessage?> ReceiveAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return WireJson.Deserialize(Encoding.UTF8.GetString(ms.ToArray()));
    }

    public void Dispose()
    {
        _cts.Cancel();
        _out.Writer.TryComplete();
        try { if (_ws.State == WebSocketState.Open) _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).Wait(1000); } catch { }
    }
}

/// <summary>無人実行の前の自己診断に使う: デスクトップが操作できる状態か(画面ロック中は false、R-8)。</summary>
static class Desktop
{
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SwitchDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);

    /// <summary>
    /// スクリーンセーバーが動いているか(1.4A)。動いている間は UIA の操作(Invoke / SetValue)が 1 回 2 秒ほどかかる
    /// (読み取りは速いまま)。時間に敏感な確認(競合など)を見逃すことがあるので、実行の前に知らせる。
    /// </summary>
    public static bool ScreenSaverRunning() => OperatingSystem.IsWindows() && SystemParametersInfo(0x0072 /* SPI_GETSCREENSAVERRUNNING */, 0, out bool running, 0) && running;

    public static bool IsInteractive()
    {
        // 1.51A(Linux 対応 L-1): Linux は画面(X11 / Wayland。Xvfb を含む)があるか。Web・ログ・データ源の端末は画面が無くても動く
        if (!OperatingSystem.IsWindows())
            return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var d = OpenInputDesktop(0, false, 0x0100 /* DESKTOP_SWITCHDESKTOP */);
        if (d == IntPtr.Zero) return false;
        try { return SwitchDesktop(d); }
        finally { CloseDesktop(d); }
    }
}
