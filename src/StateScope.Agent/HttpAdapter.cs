using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Protocol;
using StateScope.Core.Symbols;

namespace StateScope.Agent;

/// <summary>
/// データ源の論理端末(adapter: http、1.6A)。起動(launch / attach)してから閉じるまで、決まった周期で URL を GET し、
/// JSON の応答から値を取り出して状態記号にする。読むだけ(GET のみ。操作はできない)。
/// 状態: 起動前 notStarted、応答が得られない間 starting(未定義の状態にしない)、応答があれば running、閉じた後 closed。
/// </summary>
sealed class HttpAdapter : IAdapter
{
    private readonly TerminalConfig _config;
    private readonly HttpSourceDef _http;
    private readonly TimeSpan _every;
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly object _lock = new();
    private CancellationTokenSource? _loop;
    private string _state = "notStarted";
    private Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);

    public event Action? Changed;

    public int? ProcessId => null;

    public HttpAdapter(TerminalConfig config)
    {
        _config = config;
        _http = config.Http ?? throw new ArgumentException("http terminal needs http settings");
        _every = Duration.Parse(_http.Every, TimeSpan.FromMilliseconds(500));
    }

    public async Task<JsonNode?> LaunchAsync(LaunchDef? launch = null)
    {
        Start();
        // 最初の応答を少し待つ(サーバーが起動直後でも、到達待ちが running を見られるように)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5) && State() != "running") await Task.Delay(100);
        return new JsonObject { ["url"] = _http.Url, ["state"] = State() };
    }

    public Task<JsonNode?> AttachAsync() => LaunchAsync(null);

    private void Start()
    {
        lock (_lock)
        {
            if (_loop is not null) return;
            _state = "starting";
            _loop = new CancellationTokenSource();
            var ct = _loop.Token;
            _ = Task.Run(() => Loop(ct));
        }
    }

    private async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Dictionary<string, JsonNode?>? values = null;
            try
            {
                var text = await _client.GetStringAsync(_http.Url, ct);
                values = HttpValues.Extract(JsonNode.Parse(text), _http.Values);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                if (ct.IsCancellationRequested) break;
            }
            lock (_lock)
            {
                if (ct.IsCancellationRequested) break;
                if (values is null) { _state = "starting"; _values = new(StringComparer.Ordinal); }
                else { _state = "running"; _values = values; }
            }
            Changed?.Invoke();
            try { await Task.Delay(_every, ct); } catch (TaskCanceledException) { break; }
        }
    }

    private string State()
    {
        lock (_lock) return _state;
    }

    public Task CloseAsync()
    {
        lock (_lock)
        {
            _loop?.Cancel();
            _loop = null;
            if (_state != "notStarted") _state = "closed";
            _values = new(StringComparer.Ordinal);
        }
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public Observation Observe(ProbeState probe)
    {
        lock (_lock)
        {
            var values = new Dictionary<string, JsonNode?>(_values.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())), StringComparer.Ordinal)
            {
                ["process.state"] = _state,
            };
            return new Observation(null, null, values);
        }
    }

    public Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe)
    {
        var obs = Observe(probe);
        return Task.FromResult(new InspectResult
        {
            Process = obs.Values["process.state"]?.GetValue<string>(),
            Values = obs.Values.Where(p => p.Key != "process.state").ToDictionary(p => p.Key, p => p.Value),
        });
    }

    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait) => throw new InvalidOperationException("http terminals cannot be operated");
    public Task<JsonNode?> ScreenshotAsync() => Task.FromResult<JsonNode?>(null);
    public Task<JsonNode?> TreeAsync() => Task.FromResult<JsonNode?>(null);
    public List<string> DrainTransientDialogs() => [];
    public List<LogLine> DrainLogs() => [];

    public void Dispose()
    {
        lock (_lock) { _loop?.Cancel(); _loop = null; }
        _client.Dispose();
    }
}
