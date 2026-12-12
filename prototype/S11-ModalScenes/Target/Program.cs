// S-11 target (WPF). Args: [--title <t>] [--notice-ms <n>]
//   busy       -> owned modal "Working" that closes itself after 2 s, then status "busy done"      (M-1)
//   next       -> status "next <n>" (n counts the clicks)                                        (M-1, M-2)
//   --notice-ms n -> n ms after start, an owned modal "Update notice" (button noticeLater)       (M-2)
//   login      -> hides the main window and shows an unowned modal "Sign in" (signName, signOk);
//                 OK shows the main window again, status "signed in: <name>"                     (M-3)
//   minimize   -> the main window minimizes itself                                               (M-4)
//   restoreLater -> minimizes, then restores itself after 1.5 s                                  (M-4)
//   lfBox      -> TextBox bound with UpdateSourceTrigger=LostFocus; pcBox with PropertyChanged   (M-5)
//   apply      -> status "applied: lf=<lf> pc=<pc>" (the bound source values)
//   wpfAmount  -> typing "999" opens a WPF modal Window (no Win32 buttons) from TextChanged,
//                 i.e. inside the UIA setter; its OK sets status "wpf warned"                    (M-6)
//   status / counter (counter ticks every 200 ms)
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        string title = Arg(args, "--title") ?? "S11 Main";
        int noticeMs = int.Parse(Arg(args, "--notice-ms") ?? "0");
        new Application().Run(new MainWin(title, noticeMs));
    }

    static string? Arg(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
}

sealed class Model : INotifyPropertyChanged
{
    string _lf = "", _pc = "";
    public string Lf { get => _lf; set { _lf = value; PropertyChanged?.Invoke(this, new(nameof(Lf))); } }
    public string Pc { get => _pc; set { _pc = value; PropertyChanged?.Invoke(this, new(nameof(Pc))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

sealed class MainWin : Window
{
    readonly TextBlock _status = new() { Text = "idle" };
    readonly TextBlock _counter = new() { Text = "0" };
    readonly Model _model = new();
    int _next;

    public MainWin(string title, int noticeMs)
    {
        Title = title; Width = 380; Height = 420; Left = 0; Top = 0; WindowStartupLocation = WindowStartupLocation.Manual; ShowActivated = false;
        DataContext = _model;
        Id(_status, "status"); Id(_counter, "counter");
        var busy = Btn("busy", "Busy (2 s)");
        busy.Click += (_, _) => { Modal("Working", 2000, null, owned: true); _status.Text = "busy done"; };
        var next = Btn("next", "Next");
        next.Click += (_, _) => _status.Text = "next " + (++_next);
        var login = Btn("login", "Sign in (hides main)");
        login.Click += (_, _) => SignIn();
        var minimize = Btn("minimize", "Minimize");
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        var restoreLater = Btn("restoreLater", "Minimize, restore in 1.5 s");
        restoreLater.Click += (_, _) =>
        {
            WindowState = WindowState.Minimized;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            t.Tick += (_, _) => { t.Stop(); WindowState = WindowState.Normal; };
            t.Start();
        };
        var lf = new TextBox { Width = 120 }; Id(lf, "lfBox");
        lf.SetBinding(TextBox.TextProperty, new Binding(nameof(Model.Lf)) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        var pc = new TextBox { Width = 120 }; Id(pc, "pcBox");
        pc.SetBinding(TextBox.TextProperty, new Binding(nameof(Model.Pc)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var apply = Btn("apply", "Apply");
        apply.Click += (_, _) => _status.Text = $"applied: lf={_model.Lf} pc={_model.Pc}";
        var amount = new TextBox { Width = 120 }; Id(amount, "wpfAmount");
        amount.TextChanged += (_, _) => { if (amount.Text == "999") { Modal("Amount warning", 0, "wpfWarnOk", owned: true); _status.Text = "wpf warned"; } };
        var p = new StackPanel { Margin = new Thickness(8) };
        foreach (UIElement e in new UIElement[] { busy, next, login, minimize, restoreLater, lf, pc, apply, amount, _status, _counter }) p.Children.Add(e);
        Content = p;
        int n = 0;
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; tick.Tick += (_, _) => _counter.Text = (++n).ToString(); tick.Start();
        if (noticeMs > 0)
        {
            var nt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(noticeMs) };
            nt.Tick += (_, _) => { nt.Stop(); Modal("Update notice", 0, "noticeLater", owned: true); };
            nt.Start();
        }
    }

    static void Id(FrameworkElement e, string id) => AutomationProperties.SetAutomationId(e, id);
    static Button Btn(string id, string text) { var b = new Button { Content = text, Margin = new Thickness(0, 0, 0, 4) }; Id(b, id); return b; }

    /// <summary>An owned (or unowned) modal WPF window. closeAfterMs > 0: closes itself; okId: a button that closes it.</summary>
    void Modal(string title, int closeAfterMs, string? okId, bool owned)
    {
        var d = new Window { Title = title, Owner = owned ? this : null, Width = 240, Height = 130, ShowInTaskbar = false, Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        var p = new StackPanel { Margin = new Thickness(8) };
        p.Children.Add(new TextBlock { Text = title });
        if (okId is not null) { var ok = Btn(okId, "OK"); ok.Click += (_, _) => d.Close(); p.Children.Add(ok); }
        d.Content = p;
        if (closeAfterMs > 0)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(closeAfterMs) };
            t.Tick += (_, _) => { t.Stop(); d.Close(); };
            d.Loaded += (_, _) => t.Start();
        }
        d.ShowDialog();
    }

    void SignIn()
    {
        Hide();
        var name = new TextBox { Width = 120 }; Id(name, "signName");
        var ok = Btn("signOk", "OK");
        var d = new Window { Title = "Sign in", Width = 240, Height = 140, ShowInTaskbar = true, Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        ok.Click += (_, _) => d.Close();
        var p = new StackPanel { Margin = new Thickness(8) }; p.Children.Add(name); p.Children.Add(ok);
        d.Content = p;
        d.ShowDialog();
        Show();
        _status.Text = "signed in: " + name.Text;
    }
}
