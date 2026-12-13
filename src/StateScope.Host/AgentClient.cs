using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using StateScope.Core;
using StateScope.Core.Protocol;

namespace StateScope.Host;

/// <summary>エージェント1台への接続(WebSocket)。要求と応答を id で対応づけ、symbol / log / cpu は Pushed で渡す。</summary>
public sealed class AgentClient : IAsyncDisposable
{
    private readonly ConcurrentDictionary<long, TaskCompletionSource<WireMessage>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _ws;
    private long _nextId;
    private CancellationTokenSource? _cts;

    public string Name { get; }
    public string Address { get; }
    public bool Connected => _ws?.State == WebSocketState.Open;

    /// <summary>1.58A: つないだエージェントの版(hello の version)。まだつないでいなければ null。</summary>
    public string? AgentVersion { get; private set; }

    /// <summary>エージェントから届いた symbol / log / cpu。受信のスレッドで呼ばれる。</summary>
    public event Action<AgentClient, WireMessage>? Pushed;

    /// <summary>接続が切れた(理由)。</summary>
    public event Action<AgentClient, string>? Lost;

    public AgentClient(string name, string address)
    {
        Name = name;
        Address = address;
    }

    public async Task<JsonNode?> ConnectAsync(string token, CancellationToken ct)
    {
        await DisposeSocketAsync();
        _ws = new ClientWebSocket();
        _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await _ws.ConnectAsync(new Uri($"ws://{Address}/ws"), timeout.Token);
        await SendAsync(new WireMessage { Type = "hello", Token = token, Version = AppInfo.Version }, timeout.Token);
        var hello = await ReceiveAsync(_ws, timeout.Token) ?? throw new IOException("agent closed the connection (wrong token?)");
        if (hello.Type != "hello") throw new IOException($"unexpected first message '{hello.Type}'");
        AgentVersion = hello.Version;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ReceiveLoop(_ws, _cts.Token));
        return hello.Data;
    }

    public async Task<JsonNode?> RequestAsync(string op, JsonObject? args = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (!Connected) throw new AgentException($"agent '{Name}' is not connected");
        long id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<WireMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendAsync(new WireMessage { Type = "req", Id = id, Op = op, Args = args ?? new JsonObject() }, ct);
            var limit = timeout ?? TimeSpan.FromSeconds(30);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(limit, ct));
            if (done != tcs.Task) throw new AgentException($"agent '{Name}': '{op}' timed out after {limit.TotalSeconds:0}s");
            var res = await tcs.Task;
            if (res.Ok != true) throw new AgentException(res.Error ?? $"'{op}' failed");
            return res.Data;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendAsync(WireMessage m, CancellationToken ct)
    {
        var ws = _ws ?? throw new AgentException("not connected");
        var bytes = Encoding.UTF8.GetBytes(WireJson.Serialize(m));
        await _sendLock.WaitAsync(ct);
        try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
        finally { _sendLock.Release(); }
    }

    private async Task ReceiveLoop(ClientWebSocket ws, CancellationToken ct)
    {
        string reason = "closed";
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var m = await ReceiveAsync(ws, ct);
                if (m is null) break;
                if (m.Type == "res" && m.Id is long id && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(m);
                else Pushed?.Invoke(this, m);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
            reason = e.Message;
        }
        foreach (var p in _pending.Values) p.TrySetResult(new WireMessage { Type = "res", Ok = false, Error = $"connection lost: {reason}" });
        if (!ct.IsCancellationRequested) Lost?.Invoke(this, reason);
    }

    private static async Task<WireMessage?> ReceiveAsync(WebSocket ws, CancellationToken ct)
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

    private async Task DisposeSocketAsync()
    {
        _cts?.Cancel();
        var ws = _ws;
        _ws = null;
        if (ws is null) return;
        try { if (ws.State == WebSocketState.Open) await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", new CancellationTokenSource(1000).Token); } catch { }
        ws.Dispose();
    }

    public async ValueTask DisposeAsync() => await DisposeSocketAsync();
}

public sealed class AgentException(string message) : Exception(message);
