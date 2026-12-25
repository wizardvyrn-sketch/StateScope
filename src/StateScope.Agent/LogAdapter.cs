using System.Text;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Logs;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// 「ログ転送だけ」の論理端末(U-9)。ログファイルを追いかけ、新しい行を送る。
/// launch.path があればそのプロセス(サーバーなど)も起動・終了し、process.state を送る。
/// launch.url があれば、その URL が応答するまでを起動の完了とする。
/// </summary>
sealed class LogAdapter : IAdapter
{
    private readonly TerminalConfig _config;
    private readonly LogSourceDef _log;
    private readonly ProcessHost _host = new();
    private readonly LogLineParser _parser;
    private readonly Encoding _encoding;
    private readonly LogTail? _tail; // stdout: true では null
    private bool _warnedEncoding, _warnedTime;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _stdout = new(); // stdout: true の行(1.13A)
    private int _stdoutDropped;
    private volatile bool _ready = true; // launch.url が応答するまでは false(process.state を starting にする。1.10A、[仮案-47])

    public event Action? Changed { add { } remove { } }

    public int? ProcessId => _host.Id;

    public LogAdapter(TerminalConfig config)
    {
        _config = config;
        _log = config.Log ?? throw new ArgumentException("log terminal needs log settings");
        _parser = new LogLineParser(_log);
        _encoding = LogEncodings.Find(_log.Encoding) ?? throw new ArgumentException($"unknown log encoding '{_log.Encoding}'");
        if (!_log.Stdout) _tail = new LogTail(_log.Path, _encoding); // 今ある分は飛ばし、これから書かれる行だけを読む
    }

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var launch = overrideLaunch ?? _config.Launch;
        if (launch?.Path is null) return null;
        _ready = launch.Url is null;
        var p = _host.Start(launch, hidden: true, _log.Stdout ? OnOutput : null, _encoding);
        var limit = Duration.Parse(launch.Ready, TimeSpan.FromSeconds(30));
        if (launch.Url is { } url)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (p.HasExited) throw new InvalidOperationException($"process exited during start (code {p.ExitCode})");
                try { (await http.GetAsync(url)).EnsureSuccessStatusCode(); break; }
                catch (Exception) when (sw.Elapsed < limit) { await Task.Delay(200); }
            }
            _ready = true;
        }
        return new JsonObject { ["pid"] = p.Id };
    }

    /// <summary>標準出力の1行(別のスレッド)。読む側が止まっても対象を止めないよう、溜めるのは 10000 行まで(古いものから捨てる)。</summary>
    private void OnOutput(string line)
    {
        _stdout.Enqueue(line);
        while (_stdout.Count > 10000 && _stdout.TryDequeue(out _)) Interlocked.Increment(ref _stdoutDropped);
    }

    public Task<JsonNode?> AttachAsync()
    {
        if (_log.Stdout) throw new InvalidOperationException("log.stdout: the output of a borrowed process cannot be read");
        if (_config.Launch?.Path is null) return Task.FromResult<JsonNode?>(null); // ログを追うだけの端末: 借りるプロセスが無い
        var p = _host.Adopt(_config.Launch);
        _ready = true;
        return Task.FromResult<JsonNode?>(new JsonObject { ["pid"] = p.Id, ["attached"] = true });
    }

    public Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe) =>
        Task.FromResult(new InspectResult { Process = _config.Launch?.Path is null ? null : _host.State });

    public Task CloseAsync() => _host.CloseAsync();

    public Task KillAsync() { _host.Crash(); return Task.CompletedTask; }

    public Observation Observe(ProbeState probe)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (_config.Launch?.Path is not null)
        {
            // 起動の完了(launch.url の応答)までは starting: 判定は動いていない端末として扱う(一致の規則など)。
            // 起動し直した直後は、プローブがまだ値を申告していない(null)ので、その間に食い違いと数えないため
            var state = _host.State;
            values["process.state"] = state == "running" && !_ready ? "starting" : state;
        }
        // プローブ(サーバーなど画面の無いプロセスの中の値。1.10A): モデルが参照するキーだけ
        var (probeScreen, probeValues) = probe.Snapshot();
        foreach (var (k, v) in probeValues) if (_config.Watch.Contains(k)) values[k] = v;
        return new Observation(probeScreen, null, values);
    }

    public List<LogLine> DrainLogs()
    {
        var lines = new List<LogLine>();
        if (_log.Stdout)
        {
            if (Interlocked.Exchange(ref _stdoutDropped, 0) is > 0 and var dropped)
                AgentLog.Warn($"{_config.Name}: dropped {dropped} stdout line(s) (not read in time)");
            while (_stdout.TryDequeue(out var raw))
                if (raw.Length > 0) lines.Add(Parse(raw));
            return lines;
        }
        foreach (var line in _tail!.Read()) lines.Add(Parse(line));
        if (_tail.SawBadCharacters) WarnEncoding();
        return lines;
    }

    private void WarnEncoding()
    {
        if (_warnedEncoding) return;
        _warnedEncoding = true;
        AgentLog.Warn($"{_config.Name}: some log text could not be decoded as {_encoding.WebName} (check log.encoding, e.g. shift_jis)");
    }

    private LogLine Parse(string line)
    {
        if (_log.Stdout && line.Contains('\uFFFD')) WarnEncoding();
        var p = _parser.Parse(line, DateTimeOffset.Now);
        if (p.UnreadTime is { } bad && !_warnedTime)
        {
            // 時刻が読めない行には、読んだ時刻を付ける。出来事の順が実際とずれうるので、黙って続けない
            _warnedTime = true;
            AgentLog.Warn($"{_config.Name}: a log time could not be read ({bad.Length} characters); using the time it was read. Write log.timeFormat");
        }
        return new LogLine { Terminal = _config.Name, Time = p.Time, Level = p.Level, Message = p.Message };
    }

    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait) => throw new InvalidOperationException("log terminals cannot be operated");
    public Task<JsonNode?> ScreenshotAsync() => Task.FromResult<JsonNode?>(null);
    public Task<JsonNode?> TreeAsync() => Task.FromResult<JsonNode?>(null);
    public List<string> DrainTransientDialogs() => [];
    public void Dispose() => _host.Dispose();
}
