using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace StateScope.Desktop;

/// <summary>
/// 起動引数(どれも任意。検証・画面写真の撮影・不具合の再現用):
///   --settings &lt;file&gt;  画面の設定ファイルを差し替える(利用者の %LOCALAPPDATA% の設定に触れない)
///   --defs &lt;folder&gt;    定義フォルダを選んだ状態で始める
///   --page setup|run|live|review   最初に開く画面
///   --lang ja|en        表示言語
///   --no-splash         起動画面を出さない
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var args = e.Args;
        string? Opt(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

        // AppState に触れる前に設定ファイルの場所を決める(AppState は最初に使われたときに設定を読む)
        if (Opt("--settings") is { } settings) DesktopSettings.FilePath = Path.GetFullPath(settings);
        if (Opt("--defs") is { } defs) AppState.Settings.DefsPath = Path.GetFullPath(defs);
        if (Opt("--lang") is { } lang) AppState.Settings.Language = lang == Loc.En ? Loc.En : Loc.Ja;

        Loc.Set(AppState.Settings.Language);
        Loc.ApplyFont();
        AppState.Reload();

        // 起動画面のあとに本体を出す。--no-splash で飛ばす
        var main = new MainWindow();
        MainWindow = main;
        if (Opt("--page") is { } page) main.Navigate(page);
        if (args.Contains("--no-splash"))
        {
            main.Show();
            return;
        }
        var splash = new SplashWindow();
        splash.BootCompleted += (_, _) =>
        {
            main.Show();
            splash.FadeOutAndClose();
        };
        splash.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 画面の操作の失敗で落とさない。内容を見せて続ける
        e.Handled = true;
        ThemedDialog.Show(MainWindow, Loc.T("common.error"), e.Exception.Message, ThemedDialog.Kind.Error);
    }
}
