using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Host;

/// <summary>
/// 端末の今の状態を見続けるための接続(デスクトップのライブ表示)。シナリオは流さず、判定も記録もしない。
/// エージェントは同時に1つの接続しか持てない([仮案-15])ので、実行(<see cref="Runner"/>)の前に必ず閉じる。
/// </summary>
public sealed class LiveSession : IAsyncDisposable
{
    private readonly DefinitionSet _defs;
    private readonly Dictionary<string, AgentClient> _agents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TermState> _states = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    /// <summary>エージェントごとの、設定済みの端末(接続時の status と、設定したときに更新)。</summary>
    private readonly Dictionary<string, HashSet<string>> _configured = new(StringComparer.Ordinal);

    public LiveSession(DefinitionSet defs) => _defs = defs;

    /// <summary>状態が変わった(記号を受け取った、つながった、切れた)。別のスレッドから呼ばれる。</summary>
    public event Action? Changed;

    /// <summary>エージェントごとの接続の状態("connected" / エラーの文)。</summary>
    public Dictionary<string, string> AgentStatus { get; } = new(StringComparer.Ordinal);

    /// <summary>今の状態の写し(端末名 → 状態)。</summary>
    public Dictionary<string, TermState> Snapshot()
    {
        lock (_lock) return _states.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.Ordinal);
    }

    /// <summary>モデルの状態のうち、今の状態に当てはまるもの(無ければ null)。</summary>
    public string? MatchedState(string terminal, TermState s) =>
        _defs.Model.Terminals.TryGetValue(terminal, out var tm) ? Evaluator.MatchState(tm, s) : null;

    /// <summary>
    /// system.yaml のエージェントすべてにつなぐ。エージェントが既に持っている端末の全体を送らせる(設定し直さない)。
    /// 戻り値: つながったエージェントの数。
    /// </summary>
    public async Task<int> ConnectAsync(CancellationToken ct)
    {
        var token = File.ReadAllText(_defs.Resolve(_defs.System.TokenFile)).Trim();
        int ok = 0;
        foreach (var (name, def) in _defs.System.Agents)
        {
            var client = new AgentClient(name, def.Address);
            client.Pushed += OnPushed;
            client.Lost += (c, why) => { lock (_lock) AgentStatus[c.Name] = $"lost: {why}"; Changed?.Invoke(); };
            _agents[name] = client;
            try
            {
                await client.ConnectAsync(token, ct);
                var status = await client.RequestAsync(Ops.Status, ct: ct);
                lock (_lock) AgentStatus[name] = "connected";
                var terms = status?["terminals"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? [];
                _configured[name] = terms.ToHashSet(StringComparer.Ordinal);
                foreach (var term in terms)
                    await client.RequestAsync(Ops.Full, new JsonObject { ["term"] = term }, ct: ct);
                ok++;
            }
            catch (Exception e) when (e is AgentException or IOException or System.Net.WebSockets.WebSocketException or OperationCanceledException)
            {
                lock (_lock) AgentStatus[name] = e.Message;
            }
        }
        Changed?.Invoke();
        return ok;
    }

    /// <summary>エージェントの端末を、system.yaml の内容で設定し直す(エージェントが前に起動したアプリは閉じる)。</summary>
    public async Task ConfigureAsync(CancellationToken ct)
    {
        foreach (var (name, client) in _agents.Where(a => a.Value.Connected))
            await ConfigureAgentAsync(name, client, ct);
        Changed?.Invoke();
    }

    private async Task ConfigureAgentAsync(string name, AgentClient client, CancellationToken ct)
    {
        var configs = _defs.System.Terminals.Where(t => t.Value.Agent == name)
            .Select(t => TerminalConfigs.For(_defs, t.Key, t.Value)).ToList();
        lock (_lock) foreach (var c in configs) _states[c.Name] = new TermState();
        await client.RequestAsync(Ops.Configure, new JsonObject { ["terminals"] = JsonSerializer.SerializeToNode(configs, WireJson.Options) }, ct: ct);
        _configured[name] = configs.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// 端末の対象アプリを起動する。エージェントに端末が1つも設定されていなければ、先に system.yaml の内容で設定する
    /// (何も動いていないので閉じるものが無い、[仮案-28])。設定はあるがこの端末が無いときは、利用者に設定し直してもらう。
    /// </summary>
    public async Task LaunchAsync(string terminal, CancellationToken ct)
    {
        var client = AgentOf(terminal);
        var agent = _defs.System.Terminals[terminal].Agent;
        var known = _configured.GetValueOrDefault(agent);
        if (known is null || known.Count == 0) await ConfigureAgentAsync(agent, client, ct);
        else if (!known.Contains(terminal))
            throw new AgentException($"terminal '{terminal}' is not configured on agent '{agent}' (use Configure terminals)");
        await client.RequestAsync(Ops.Launch, new JsonObject { ["term"] = terminal }, TimeSpan.FromSeconds(60), ct);
    }

    /// <summary>
    /// 今の画面でセレクタとモデルの状態を確かめる(statescope check と同じ分析、<see cref="LiveCheck"/>)。結果は表示用の文字列。
    /// 対象アプリが動いていなければ、エージェントの答え(エラー)をそのまま返す。
    /// </summary>
    public async Task<string> InspectAsync(string terminal, CancellationToken ct)
    {
        var req = LiveCheck.Request(_defs, terminal);
        var data = await AgentOf(terminal).RequestAsync(Ops.Inspect, JsonSerializer.SerializeToNode(req, WireJson.Options)!.AsObject(), TimeSpan.FromSeconds(30), ct);
        var res = data.Deserialize<InspectResult>(WireJson.Options) ?? new InspectResult();
        return LiveCheck.Format(LiveCheck.Analyze(_defs, terminal, res));
    }

    /// <summary>端末の対象アプリを閉じる。</summary>
    public Task CloseAsync(string terminal, CancellationToken ct) =>
        AgentOf(terminal).RequestAsync(Ops.Close, new JsonObject { ["term"] = terminal }, TimeSpan.FromSeconds(15), ct);

    private AgentClient AgentOf(string terminal) =>
        _defs.System.Terminals.TryGetValue(terminal, out var t) && _agents.TryGetValue(t.Agent, out var c) && c.Connected
            ? c
            : throw new AgentException($"agent for terminal '{terminal}' is not connected");

    private void OnPushed(AgentClient agent, WireMessage m)
    {
        if (m.Symbol is not { } s) return;
        lock (_lock)
        {
            if (!_states.TryGetValue(s.Terminal, out var st)) _states[s.Terminal] = st = new TermState();
            st.Apply(s);
        }
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var a in _agents.Values) await a.DisposeAsync();
        _agents.Clear();
    }
}
