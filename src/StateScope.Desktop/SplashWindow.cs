using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using StateScope.Core;

namespace StateScope.Desktop;

/// <summary>
/// 起動画面(spec 10 §10.3)。端末の起動の演出: corp-red のヘッダーバー、ワードマーク、reactor の進捗線 1 本。
/// 表示 0.2 秒 → 進捗線 1.0 秒 → READY 0.25 秒 → 本体を出してこの画面は 0.25 秒で消える。クリック・Esc・Enter・Space で飛ばせる。
/// 文言は英語だけ(端末の表示という演出)。
/// </summary>
public sealed class SplashWindow : Window
{
    private readonly ScaleTransform _progress = new(0, 1);
    private readonly TextBlock _status;
    private readonly Storyboard _boot = new();
    private bool _completed;

    public event EventHandler? BootCompleted;

    public SplashWindow()
    {
        Title = "StateScope Boot";
        Width = 600; Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Opacity = 0;
        Topmost = true;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });

        var header = new Grid { Background = R<Brush>("CorpRed") };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0) };
        left.Children.Add(new TextBlock { Text = "STATESCOPE", FontFamily = R<FontFamily>("DisplayFont"), FontWeight = FontWeights.Bold, FontSize = 13, Foreground = R<Brush>("Ink"), VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(Label("//  MULTI-TERMINAL STATE MONITOR", "Ink", new Thickness(12, 0, 0, 0)));
        header.Children.Add(left);
        var clock = Label($"HOST // {DateTime.Now:HH:mm}", "Ink", new Thickness(0, 0, 16, 0));
        clock.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(clock);
        rows.Children.Add(header);

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var logo = new System.Windows.Controls.Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/icon-128.png")),
            Width = 96, Height = 96, Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        center.Children.Add(logo);
        center.Children.Add(Centered(Label("STATE SYMBOLS  //  EXPECTED-STATE MODEL", "Muted")));
        var mark = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var ch in "STATESCOPE")
            mark.Children.Add(new TextBlock { Text = ch.ToString(), Margin = new Thickness(2.5, 0, 2.5, 0), FontFamily = R<FontFamily>("DisplayFont"), FontWeight = FontWeights.Bold, FontSize = 50, Foreground = R<Brush>("Ink") });
        center.Children.Add(mark);
        var line = new Grid { Width = 400, Height = 2, Margin = new Thickness(0, 14, 0, 0) };
        line.Children.Add(new Rectangle { Fill = R<Brush>("Hairline") });
        var bar = new Rectangle { Fill = R<Brush>("Reactor"), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = _progress, Effect = R<System.Windows.Media.Effects.Effect>("GlowReactor") };
        line.Children.Add(bar);
        center.Children.Add(line);
        center.Children.Add(Centered(Label("OBSERVE  //  JUDGE  //  RECORD", "Muted", new Thickness(0, 12, 0, 0))));
        Grid.SetRow(center, 1);
        rows.Children.Add(center);

        var statusRow = new Grid { Margin = new Thickness(16, 0, 16, 0) };
        var lamp = new StackPanel { Orientation = Orientation.Horizontal };
        lamp.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = R<Brush>("Reactor"), VerticalAlignment = VerticalAlignment.Center });
        _status = Label("STATUS // INITIALIZING", "Ink", new Thickness(10, 0, 0, 0));
        lamp.Children.Add(_status);
        statusRow.Children.Add(lamp);
        var right = Label($"BUILD {AppInfo.Version} // LAN ONLY", "Muted");
        right.HorizontalAlignment = HorizontalAlignment.Right;
        statusRow.Children.Add(right);
        var statusBar = new Border { BorderBrush = R<Brush>("Hairline"), BorderThickness = new Thickness(0, 1, 0, 0), Background = R<Brush>("Void"), Child = statusRow };
        Grid.SetRow(statusBar, 2);
        rows.Children.Add(statusBar);

        var layers = new Grid();
        layers.Children.Add(new Rectangle { Fill = R<Brush>("GridBrush") });
        layers.Children.Add(rows);
        Content = new Border { Background = R<Brush>("Void"), BorderBrush = R<Brush>("Steel"), BorderThickness = new Thickness(1), Child = layers };

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        Storyboard.SetTarget(fadeIn, this);
        Storyboard.SetTargetProperty(fadeIn, new PropertyPath(OpacityProperty));
        _boot.Children.Add(fadeIn);
        var grow = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(1000)) { BeginTime = TimeSpan.FromMilliseconds(150), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(grow, bar);
        Storyboard.SetTargetProperty(grow, new PropertyPath("RenderTransform.ScaleX"));
        _boot.Children.Add(grow);
        _boot.Completed += (_, _) =>
        {
            _status.Text = "STATUS // READY";
            var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            hold.Tick += (_, _) => { hold.Stop(); Complete(); };
            hold.Start();
        };
        Loaded += (_, _) => _boot.Begin(this, isControllable: true);
        MouseLeftButtonDown += (_, _) => Skip();
        KeyDown += (_, e) => { if (e.Key is Key.Escape or Key.Enter or Key.Space) Skip(); };
    }

    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    private static TextBlock Label(string text, string brush, Thickness margin = default) =>
        new() { Text = text, Style = R<Style>("Label"), Foreground = R<Brush>(brush), Margin = margin };

    private static TextBlock Centered(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; return t; }

    private void Skip()
    {
        _boot.SkipToFill(this);
        _progress.ScaleX = 1;
        Opacity = 1;
        _status.Text = "STATUS // READY";
        Complete();
    }

    private void Complete()
    {
        if (_completed) return;
        _completed = true;
        BootCompleted?.Invoke(this, EventArgs.Empty);
    }

    public void FadeOutAndClose()
    {
        var from = Opacity;
        _boot.Stop(this);
        var fade = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(250));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}
