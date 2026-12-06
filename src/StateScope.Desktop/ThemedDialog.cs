using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace StateScope.Desktop;

/// <summary>
/// テーマに合わせた確認・お知らせのダイアログ(Windows 標準の MessageBox は使わない)。
/// 種類: info(ink)、warn(amber の帯)、error(corp-red の帯)。
/// </summary>
public sealed class ThemedDialog : Window
{
    public enum Kind { Info, Warn, Error }

    private ThemedDialog(Window? owner, string title, string message, Kind kind, string okText, string? cancelText)
    {
        Owner = owner;
        Title = title;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 460;
        ShowInTaskbar = false;
        Background = R<Brush>("Void");

        var band = new Border
        {
            Height = 32,
            Background = kind switch { Kind.Warn => R<Brush>("Amber"), Kind.Error => R<Brush>("CorpRed"), _ => R<Brush>("PanelRaised") },
            Child = new TextBlock
            {
                Text = kind switch { Kind.Warn => "NOTICE // " + title.ToUpperInvariant(), Kind.Error => "ALERT // " + title.ToUpperInvariant(), _ => "STATESCOPE // " + title.ToUpperInvariant() },
                Style = R<Style>("Label"), Margin = new Thickness(16, 0, 0, 0),
                Foreground = kind == Kind.Warn ? R<Brush>("Void") : R<Brush>("Ink"),
            },
        };
        band.MouseLeftButtonDown += (_, _) => DragMove();

        var text = new TextBlock { Text = DisplayPaths.Of(message), Style = R<Style>("Body"), Margin = new Thickness(16, 16, 16, 20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 8, 16) };
        var ok = new Button { Content = okText, Style = R<Style>("PrimaryButton"), IsDefault = true };
        ok.Click += (_, _) => { DialogResult = true; };
        if (cancelText is not null)
        {
            var cancel = new Button { Content = cancelText, IsCancel = true };
            buttons.Children.Add(cancel);
        }
        buttons.Children.Add(ok);

        var stack = new StackPanel();
        stack.Children.Add(band);
        stack.Children.Add(text);
        stack.Children.Add(buttons);
        Content = new Border { BorderBrush = R<Brush>("Steel"), BorderThickness = new Thickness(1), Child = stack };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; } };
    }

    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    public static void Show(Window? owner, string title, string message, Kind kind = Kind.Info) =>
        new ThemedDialog(owner, title, message, kind, Loc.T("common.ok"), null).ShowDialog();

    public static bool Confirm(Window? owner, string title, string message, Kind kind = Kind.Warn) =>
        new ThemedDialog(owner, title, message, kind, Loc.T("common.continue"), Loc.T("common.cancel")).ShowDialog() == true;
}
