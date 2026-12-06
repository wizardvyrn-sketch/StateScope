using System.ComponentModel;
using System.Runtime.CompilerServices;
using StateScope.Core.Definitions;

namespace StateScope.Desktop.Pages;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>エージェント(接続先)の1行。</summary>
public sealed class AgentVm : Notifier
{
    private string _name = "";
    private string _address = "";

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Address { get => _address; set => Set(ref _address, value); }
}

/// <summary>端末(対象アプリ)の編集用。system.yaml の <see cref="TerminalDef"/> と行き来する。</summary>
public sealed class TerminalVm : Notifier
{
    private string _name = "", _agent = "", _adapter = "uia";
    private string? _role, _path, _args, _workDir, _url, _browser, _ready, _poll, _logPath, _pattern;
    private string _logFormat = "json", _timeField = "time", _levelField = "level", _messageField = "msg", _envText = "";
    private bool _headless, _advanced;

    public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Summary)); } }
    public string Agent { get => _agent; set { if (Set(ref _agent, value)) Raise(nameof(Summary)); } }

    public string Adapter
    {
        get => _adapter;
        set
        {
            if (!Set(ref _adapter, value)) return;
            Raise(nameof(IsExe)); Raise(nameof(IsWeb)); Raise(nameof(IsLog)); Raise(nameof(Summary));
        }
    }

    public string? Role { get => _role; set => Set(ref _role, value); }
    public string? Path { get => _path; set => Set(ref _path, value); }
    public string? Args { get => _args; set => Set(ref _args, value); }
    public string? WorkDir { get => _workDir; set => Set(ref _workDir, value); }
    public string? Url { get => _url; set => Set(ref _url, value); }
    public string? Browser { get => _browser; set => Set(ref _browser, value); }
    public bool Headless { get => _headless; set => Set(ref _headless, value); }
    public string? Ready { get => _ready; set => Set(ref _ready, value); }
    public string? Poll { get => _poll; set => Set(ref _poll, value); }
    public string EnvText { get => _envText; set => Set(ref _envText, value); }
    public string? LogPath { get => _logPath; set => Set(ref _logPath, value); }
    public string LogFormat { get => _logFormat; set => Set(ref _logFormat, value); }
    public string TimeField { get => _timeField; set => Set(ref _timeField, value); }
    public string LevelField { get => _levelField; set => Set(ref _levelField, value); }
    public string MessageField { get => _messageField; set => Set(ref _messageField, value); }
    public string? Pattern { get => _pattern; set => Set(ref _pattern, value); }

    /// <summary>上級者モード(ポーリング周期など)を見せるか。</summary>
    public bool Advanced { get => _advanced; set => Set(ref _advanced, value); }

    public bool IsExe => Adapter is "uia" or "log";
    public bool IsWeb => Adapter == "web";
    public bool IsLog => Adapter == "log";

    public string Summary => $"{Adapter.ToUpperInvariant()} // {(string.IsNullOrEmpty(Agent) ? "---" : Agent.ToUpperInvariant())}";

    public void Refresh() => Raise(nameof(Summary));

    private HttpSourceDef? _http;

    public static TerminalVm From(string name, TerminalDef t, bool advanced) => new()
    {
        _name = name,
        _agent = t.Agent,
        _adapter = t.Adapter,
        _role = t.Role,
        _path = t.Launch?.Path,
        _args = t.Launch?.Args,
        _workDir = t.Launch?.WorkDir,
        _url = t.Launch?.Url,
        _browser = t.Launch?.Browser,
        _headless = t.Launch?.Headless ?? false,
        _ready = t.Launch?.Ready,
        _poll = t.Poll,
        _envText = string.Join("\n", (t.Launch?.Env ?? new()).Select(kv => $"{kv.Key}={kv.Value}")),
        _logPath = t.Log?.Path,
        _logFormat = t.Log?.Format ?? "json",
        _timeField = t.Log?.TimeField ?? "time",
        _levelField = t.Log?.LevelField ?? "level",
        _messageField = t.Log?.MessageField ?? "msg",
        _pattern = t.Log?.Pattern,
        _http = t.Http,
        _original = t,
        _advanced = advanced,
    };

    /// <summary>読み込んだときの定義(画面で編集しない項目を保存のときに写す、1.23A)。</summary>
    private TerminalDef? _original;

    public TerminalDef ToDef()
    {
        static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var env = EnvText.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Contains('='))
            .ToDictionary(l => l[..l.IndexOf('=')].Trim(), l => l[(l.IndexOf('=') + 1)..].Trim());

        LaunchDef? launch = null;
        bool exe = IsExe && N(Path) is not null;
        bool web = (IsWeb || IsLog) && N(Url) is not null;
        if (exe || web || env.Count > 0 || N(Ready) is not null)
        {
            launch = new LaunchDef
            {
                Path = IsExe ? N(Path) : null,
                Args = IsExe ? N(Args) : null,
                WorkDir = IsExe ? N(WorkDir) : null,
                Url = IsWeb || IsLog ? N(Url) : null,   // log: 応答したら起動完了とみなす URL
                Browser = IsWeb ? N(Browser) : null,
                Headless = IsWeb && Headless,
                Ready = N(Ready),
                Env = env,
            };
        }
        LogSourceDef? log = IsLog && N(LogPath) is { } lp
            ? new LogSourceDef { Path = lp, Format = LogFormat, TimeField = TimeField, LevelField = LevelField, MessageField = MessageField, Pattern = N(Pattern) }
            : null;
        // データ源(http、1.6A)の設定は画面では編集しない。読み込んだものをそのまま残す
        var def = new TerminalDef { Agent = Agent.Trim(), Adapter = Adapter, Role = N(Role), Launch = launch, Log = log, Http = Adapter == "http" ? _http : null, Poll = N(Poll) };
        return TerminalDef.KeepUnedited(def, _original);
    }
}
