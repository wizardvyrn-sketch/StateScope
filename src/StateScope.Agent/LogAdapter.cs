using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;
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
    private readonly Regex? _pattern;
    private long _position = -1;
    private string _partial = "";
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _stdout = new(); // stdout: true の行(1.13A)
    private int _stdoutDropped;
    private volatile bool _ready = true; // launch.url が応答するまでは false(process.state を starting にする。1.10A、[仮案-47])

    public event Action? Changed { add { } remove { } }

    public int? ProcessId => _host.Id;

    public LogAdapter(TerminalConfig config)
    {
        _config = config;
        _log = config.Log ?? throw new ArgumentException("log terminal needs log settings");
        if (_log.Format == "text") _pattern = new Regex(_log.Pattern ?? @"^(?<msg>.*)$");
        if (!_log.Stdout) SkipToEnd();
    }

    private void SkipToEnd()
    {
        try { _position = File.Exists(_log.Path) ? new FileInfo(_log.Path).Length : 0; } catch { _position = 0; }
        _partial = "";
    }

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var launch = overrideLaunch ?? _config.Launch;
        if (launch?.Path is null) return null;
        _ready = launch.Url is null;
        var p = _host.Start(launch, hidden: true, _log.Stdout ? OnOutput : null);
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
        try
        {
            if (!File.Exists(_log.Path)) return lines;
            using var fs = new FileStream(_log.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _position) { _position = 0; _partial = ""; } // ファイルが作り直された
            if (fs.Length == _position) return lines;
            fs.Seek(_position, SeekOrigin.Begin);
            var buf = new byte[fs.Length - _position];
            int n = fs.Read(buf, 0, buf.Length);
            _position += n;
            var text = _partial + Encoding.UTF8.GetString(buf, 0, n);
            var parts = text.Split('\n');
            _partial = parts[^1];
            foreach (var raw in parts[..^1])
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                lines.Add(Parse(line));
            }
        }
        catch (IOException)
        {
        }
        return lines;
    }

    private LogLine Parse(string line)
    {
        DateTimeOffset t = DateTimeOffset.Now;
        string? level = null;
        string msg = line;
        if (_log.Format == "json")
        {
            try
            {
                if (JsonNode.Parse(line) is JsonObject o)
                {
                    if (o[_log.TimeField]?.GetValue<string>() is { } ts && DateTimeOffset.TryParse(ts, out var parsed)) t = parsed;
                    level = o[_log.LevelField]?.ToString();
                    msg = o[_log.MessageField]?.ToString() ?? line;
                }
            }
            catch (JsonException)
            {
            }
        }
        else if (_pattern?.Match(line) is { Success: true } m)
        {
            if (m.Groups["time"].Success && DateTimeOffset.TryParse(m.Groups["time"].Value, out var parsed)) t = parsed;
            if (m.Groups["level"].Success) level = m.Groups["level"].Value;
            if (m.Groups["msg"].Success) msg = m.Groups["msg"].Value;
        }
        return new LogLine { Terminal = _config.Name, Time = t, Level = level, Message = msg };
    }

    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait) => throw new InvalidOperationException("log terminals cannot be operated");
    public Task<JsonNode?> ScreenshotAsync() => Task.FromResult<JsonNode?>(null);
    public Task<JsonNode?> TreeAsync() => Task.FromResult<JsonNode?>(null);
    public List<string> DrainTransientDialogs() => [];
    public void Dispose() => _host.Dispose();
}
