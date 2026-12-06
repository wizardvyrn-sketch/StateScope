using System.IO;
using System.Windows;
using StateScope.Core.Definitions;
using StateScope.Host;

namespace StateScope.Desktop;

/// <summary>
/// 画面どうしで共有する状態: 選んだ定義フォルダと読み込んだ定義、実行中かどうか、ライブ表示の接続。
/// エージェントは同時に1つの接続しか持てない([仮案-15])ので、実行の前にライブ表示を必ず切る(<see cref="StopLiveAsync"/>)。
/// </summary>
public static class AppState
{
    public static DesktopSettings Settings { get; } = DesktopSettings.Load();

    /// <summary>読み込んだ定義(読めなかったら null。そのときは <see cref="LoadError"/>)。</summary>
    public static DefinitionSet? Defs { get; private set; }

    public static string? LoadError { get; private set; }

    public static string? DefsPath => Settings.DefsPath;

    /// <summary>実行の記録を置くフォルダ(定義フォルダの runs/)。</summary>
    public static string? RunsRoot => DefsPath is null ? null : Path.Combine(DefsPath, "runs");

    public static bool Running { get; private set; }

    /// <summary>ライブ表示。入れ替えたら変化を知らせる(1.12A: 知らせず、つないでも状態の表示が「待機中」のままだった。自己試験で発見)。</summary>
    public static LiveSession? Live
    {
        get => _live;
        set { if (ReferenceEquals(_live, value)) return; _live = value; Raise(); }
    }
    private static LiveSession? _live;

    /// <summary>定義、実行中、ライブ表示のどれかが変わった(UI スレッドで呼ばれる)。</summary>
    public static event Action? Changed;

    public static void SetDefsPath(string? path)
    {
        Settings.DefsPath = path;
        Settings.Save();
        Reload();
    }

    /// <summary>定義を読み直す。環境変数(<c>${env:NAME}</c>)は、この画面の「実行時の環境変数」を先に見る。</summary>
    public static void Reload()
    {
        Defs = null;
        LoadError = null;
        if (DefsPath is not null)
        {
            try { Defs = DefinitionSet.Load(DefsPath, EnvLookup); }
            catch (Exception e) when (e is DefinitionException or IOException or UnauthorizedAccessException) { LoadError = e.Message; }
        }
        Raise();
    }

    /// <summary>「KEY=VALUE」の行から、実行時の環境変数を引く(無ければホストの環境変数)。</summary>
    public static string? EnvLookup(string name)
    {
        foreach (var line in Settings.RunEnv.Split('\n'))
        {
            var i = line.IndexOf('=');
            if (i > 0 && line[..i].Trim() == name) return line[(i + 1)..].Trim();
        }
        return Environment.GetEnvironmentVariable(name);
    }

    public static void SetRunning(bool running)
    {
        Running = running;
        Raise();
    }

    public static async Task StopLiveAsync()
    {
        if (Live is { } l)
        {
            Live = null;
            await l.DisposeAsync();
            Raise();
        }
    }

    public static void Raise()
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) Changed?.Invoke(); else d.BeginInvoke(() => Changed?.Invoke());
    }
}
