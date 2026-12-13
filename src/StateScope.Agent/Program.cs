using StateScope.Core;

namespace StateScope.Agent;

/// <summary>
/// エージェントの入口。
/// 使い方: StateScope.Agent --token-file path [--port 7700] [--listen 127.0.0.1] [--allow 127.0.0.1,192.168.1.10] [--name pc1] [--log path] [--no-tray] [--allow-attach] [--keep-awake]
///   --allow-attach: 開発者が起動した対象アプリ(launch.path と同じ実行ファイル)を借りて操作することを許す(1.4A、run --attach)。既定は許さない
///   --listen: 待ち受けるアドレス(既定 127.0.0.1。他のマシンのホストから使うときは 0.0.0.0 か自分の LAN のアドレス)
///   --allow : 接続を受け付けるホストの IP(既定 127.0.0.1)。これ以外からの接続は切る(2.7-5)
///   --keep-awake: 動いている間、ディスプレイの電源オフ・スリープ・それに続くロックを止める(1.28A、KeepAwake。疑似の入力は使わない)。
///                 1.45A: 動き出したスクリーンセーバーを閉じる(ScreenSaverGuard。ポリシー・ロックつきのものは触らない)
/// </summary>
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var options = AgentOptions.Parse(args);
        AgentLog.Init(options.LogPath);
        AgentLog.Info($"StateScope Agent {AppInfo.Version} starting: name={options.Name} listen={options.Listen}:{options.Port} allow={string.Join(",", options.Allow)}{(options.AllowAttach ? " allow-attach" : "")}{(options.KeepAwake ? " keep-awake" : "")}");

        string token;
        try
        {
            token = File.ReadAllText(options.TokenFile).Trim();
            if (token.Length < 16) throw new InvalidDataException("token is shorter than 16 characters");
        }
        catch (Exception e)
        {
            AgentLog.Error($"cannot read token file '{options.TokenFile}': {e.Message}");
#if WINDOWS
            if (!options.NoTray) MessageBox.Show($"cannot read token file '{options.TokenFile}': {e.Message}", "StateScope Agent");
#endif
            return 2;
        }

        var agent = new Agent(options, token);
        agent.Start();
#if WINDOWS
        using var awake = options.KeepAwake ? KeepAwake.Start() : null;
        using var saver = options.KeepAwake ? ScreenSaverGuard.Start() : null;   // 1.45A: 動き出したスクリーンセーバーを閉じる
#else
        // 1.51A(Linux 対応 L-1): トレイ・--keep-awake は Windows だけ。Linux は常に --no-tray の形で動く
        if (options.KeepAwake) AgentLog.Warn("--keep-awake is Windows only; ignored");
#endif

        if (options.NoTray || !OperatingSystem.IsWindows())
        {
            using var done = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => done.Set();
            // 1.52A: Linux では Kestrel の仕組みが SIGTERM を引き受けて既定の終了を取り消すので、自分で受けて片付けてから終わる
            // (以前は kill で終わらず、起動した対象も残った)
            using var sigterm = OperatingSystem.IsWindows() ? null
                : System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; done.Set(); });
            done.Wait();
        }
#if WINDOWS
        else
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new TrayContext(agent));
        }
#endif
        agent.Dispose();
        return 0;
    }
}

sealed record AgentOptions(string Name, string Listen, int Port, string[] Allow, string TokenFile, string LogPath, bool NoTray, bool AllowAttach = false, string ProbePipe = ProbeServer.DefaultPipeName, bool KeepAwake = false)
{
    public static AgentOptions Parse(string[] args)
    {
        string Arg(string name, string fallback)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StateScope");
        return new AgentOptions(
            Arg("--name", Environment.MachineName.ToLowerInvariant()),
            Arg("--listen", "127.0.0.1"),
            int.Parse(Arg("--port", "7700")),
            Arg("--allow", "127.0.0.1").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Arg("--token-file", Path.Combine(dataDir, "agent.token")),
            Arg("--log", Path.Combine(dataDir, "agent.log")),
            args.Contains("--no-tray"),
            args.Contains("--allow-attach"),
            Arg("--probe-pipe", ProbeServer.DefaultPipeName),
            args.Contains("--keep-awake"));
    }
}

#if WINDOWS
/// <summary>タスクトレイのアイコン。右クリックで状態の確認と終了。</summary>
sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly Agent _agent;
    private readonly System.Windows.Forms.Timer _timer;

    public TrayContext(Agent agent)
    {
        _agent = agent;
        var menu = new ContextMenuStrip();
        var status = new ToolStripMenuItem("status") { Enabled = false };
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => status.Text = _agent.StatusText();

        _icon = new NotifyIcon
        {
            Icon = TrayIcon(),
            Text = $"StateScope Agent {AppInfo.Version}",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _timer = new System.Windows.Forms.Timer { Interval = 2000 };
        _timer.Tick += (_, _) =>
        {
            var t = _agent.StatusText();
            _icon.Text = t.Length > 63 ? t[..63] : t;
        };
        _timer.Start();
    }

    /// <summary>トレイのアイコン(埋め込みの StateScope.ico から、トレイの大きさのものを選ぶ)。読めなければ Windows の標準のアイコン。</summary>
    private static Icon TrayIcon()
    {
        using var s = typeof(TrayContext).Assembly.GetManifestResourceStream("StateScope.Agent.StateScope.ico");
        return s is null ? SystemIcons.Application : new Icon(s, SystemInformation.SmallIconSize);
    }

    protected override void ExitThreadCore()
    {
        _timer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }
}
#endif

/// <summary>エージェントのログ(ファイル)。対象アプリの画面の値は書かない。</summary>
static class AgentLog
{
    private static StreamWriter? _w;
    private static readonly object Lock = new();

    public static void Init(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _w = new StreamWriter(fs) { AutoFlush = true };
        }
        catch
        {
            _w = null;
        }
    }

    public static void Info(string msg) => Write("INF", msg);
    public static void Warn(string msg) => Write("WRN", msg);
    public static void Error(string msg) => Write("ERR", msg);

    private static void Write(string level, string msg)
    {
        lock (Lock)
        {
            try { _w?.WriteLine($"{DateTimeOffset.Now:O} {level} {msg}"); } catch { }
        }
    }
}
