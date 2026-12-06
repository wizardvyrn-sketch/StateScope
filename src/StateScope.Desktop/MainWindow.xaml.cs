using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StateScope.Core;
using StateScope.Desktop.Pages;

namespace StateScope.Desktop;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _pages = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };

    public MainWindow()
    {
        InitializeComponent();
        VersionLabel.Text = $"STATESCOPE {AppInfo.Version}";
        _clock.Tick += (_, _) => UpdateHeader();
        _clock.Start();
        StateChanged += (_, _) =>
        {
            MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
            // 最大化すると枠が画面の外にはみ出すので、その分の余白を取る
            Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };
        AppState.Changed += UpdateStatus;
        Loc.Changed += () => { UpdateHeader(); UpdateStatus(); };
        Closing += async (_, _) => await AppState.StopLiveAsync();

        UpdateHeader();
        UpdateStatus();
        // 定義フォルダが未選択なら設定から始める
        (AppState.Defs is null ? NavSetup : NavRun).IsChecked = true;
    }

    /// <summary>画面を切り替える(画面は一度作ったら使い回す)。</summary>
    public void Navigate(string page)
    {
        var nav = page switch { "run" => NavRun, "live" => NavLive, "review" => NavReview, _ => NavSetup };
        if (nav.IsChecked != true) nav.IsChecked = true; else Show(page);
    }

    private void OnNav(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string page }) Show(page);
    }

    private void Show(string page)
    {
        if (!_pages.TryGetValue(page, out var p))
        {
            p = page switch
            {
                "run" => new RunPage(),
                "live" => new LivePage(),
                "review" => new ReviewPage(),
                _ => new SetupPage(),
            };
            _pages[page] = p;
        }
        PageHost.Content = p;
        if (p is IPage ip) ip.OnShown();
    }

    private void UpdateHeader()
    {
        LangButton.Content = Loc.Language == Loc.Ja ? "EN" : "JA";
        HeaderSystem.Text = AppState.Defs is { } d ? $"SYSTEM // {d.System.Name.ToUpperInvariant()}" : "SYSTEM // ---";
        HeaderClock.Text = $"HOST // {DateTime.Now:HH:mm}";
    }

    private void UpdateStatus()
    {
        UpdateHeader();
        StatusDefs.Text = AppState.DefsPath is { } p ? $"DEFS // {DisplayPaths.Of(p)}" : Loc.T("status.noDefs");
        if (AppState.Running)
        {
            StatusLamp.Fill = (Brush)FindResource("Reactor");
            StatusLamp.Effect = (System.Windows.Media.Effects.Effect)FindResource("GlowReactor");
            StatusText.Text = "STATUS // " + Loc.T("status.running");
        }
        else if (AppState.Live is not null)
        {
            StatusLamp.Fill = (Brush)FindResource("Reactor");
            StatusLamp.Effect = null;
            StatusText.Text = "STATUS // " + Loc.T("status.live");
        }
        else
        {
            StatusLamp.Fill = (Brush)FindResource(AppState.LoadError is null ? "Steel" : "CorpRed");
            StatusLamp.Effect = null;
            StatusText.Text = "STATUS // " + (AppState.LoadError is null ? Loc.T("status.idle") : Loc.T("status.defsError"));
        }
        NavLive.IsEnabled = !AppState.Running;
    }

    private void OnLanguage(object sender, RoutedEventArgs e)
    {
        Loc.Set(Loc.Language == Loc.Ja ? Loc.En : Loc.Ja);
        AppState.Settings.Language = Loc.Language;
        AppState.Settings.Save();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

/// <summary>画面が表示されたときに中身を新しくする。</summary>
public interface IPage
{
    void OnShown();
}
