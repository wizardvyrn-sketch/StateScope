// S-8 target. Args: [--winforms] [--title <t>] [--init-ms <n>]
//   WPF (default): main window (title empty unless --title) with
//     openDialog -> owned untitled modal Window (dlgName TextBox, dlgOk Button)
//     openUnowned -> unowned untitled modal Window (uDlgName TextBox, uDlgOk Button) (S-8 rerun for 1.37A)
//     amount TextBox -> typing "999" shows an untitled MessageBox from TextChanged (blocks the setter)
//     confirm Button -> Yes/No MessageBox (untitled) from the click handler
//     status / counter TextBlocks (counter ticks every 200ms, to see whether reads go on during a modal)
//     --init-ms: buttons stay disabled and ready=no for n ms after the window is shown
//   WinForms (--winforms): the same idea with wfConfirm / wfAmount / wfStatus / wfCounter.
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using WF = System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        string title = Arg(args, "--title") ?? "";
        int initMs = int.Parse(Arg(args, "--init-ms") ?? "0");
        if (Array.IndexOf(args, "--winforms") >= 0) { RunWinForms(title, initMs); return; }
        var app = new Application();
        app.Run(new MainWin(title, initMs));
    }

    static string? Arg(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    static void RunWinForms(string title, int initMs)
    {
        WF.Application.EnableVisualStyles();
        var f = new WF.Form { Text = title, Width = 360, Height = 220, StartPosition = WF.FormStartPosition.Manual, Left = 0, Top = 0, ShowInTaskbar = true };
        var confirm = new WF.Button { Name = "wfConfirm", Text = "Confirm", Left = 10, Top = 10, Width = 100, Enabled = initMs == 0 };
        var amount = new WF.TextBox { Name = "wfAmount", Left = 120, Top = 10, Width = 100 };
        var status = new WF.Label { Name = "wfStatus", Text = "idle", Left = 10, Top = 50, Width = 300 };
        var counter = new WF.Label { Name = "wfCounter", Text = "0", Left = 10, Top = 80, Width = 300 };
        confirm.Click += (_, _) => status.Text = WF.MessageBox.Show(f, "Really?", "", WF.MessageBoxButtons.YesNo) == WF.DialogResult.Yes ? "yes" : "no";
        amount.TextChanged += (_, _) => { if (amount.Text == "999") { WF.MessageBox.Show(f, "Amount too large", ""); status.Text = "warned"; } };
        f.Controls.AddRange(new WF.Control[] { confirm, amount, status, counter });
        int n = 0;
        var t = new WF.Timer { Interval = 200 }; t.Tick += (_, _) => counter.Text = (++n).ToString(); t.Start();
        if (initMs > 0) { var r = new WF.Timer { Interval = initMs }; r.Tick += (_, _) => { confirm.Enabled = true; r.Stop(); }; r.Start(); }
        WF.Application.Run(f);
    }
}

sealed class MainWin : Window
{
    readonly TextBlock _status = new() { Text = "idle" };
    readonly TextBlock _counter = new() { Text = "0" };
    readonly TextBlock _ready = new() { Text = "no" };

    public MainWin(string title, int initMs)
    {
        Title = title; Width = 380; Height = 260; Left = 0; Top = 0; WindowStartupLocation = WindowStartupLocation.Manual; ShowActivated = false;
        var open = Btn("openDialog", "Open dialog");
        var openU = Btn("openUnowned", "Open unowned");
        openU.Click += (_, _) => OpenDialog(owned: false);
        var confirm = Btn("confirm", "Confirm");
        var amount = new TextBox { Width = 100 };
        AutomationProperties.SetAutomationId(amount, "amount");
        AutomationProperties.SetAutomationId(_status, "status");
        AutomationProperties.SetAutomationId(_counter, "counter");
        AutomationProperties.SetAutomationId(_ready, "ready");
        open.Click += (_, _) => OpenDialog(owned: true);
        confirm.Click += (_, _) => _status.Text = MessageBox.Show(this, "Really?", "", MessageBoxButton.YesNo) == MessageBoxResult.Yes ? "yes" : "no";
        amount.TextChanged += (_, _) => { if (amount.Text == "999") { MessageBox.Show(this, "Amount too large", ""); _status.Text = "warned"; } };
        var p = new StackPanel { Margin = new Thickness(8) };
        foreach (UIElement e in new UIElement[] { open, openU, confirm, amount, _status, _counter, _ready }) p.Children.Add(e);
        Content = p;
        int n = 0;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; t.Tick += (_, _) => _counter.Text = (++n).ToString(); t.Start();
        if (initMs > 0)
        {
            open.IsEnabled = confirm.IsEnabled = false;
            var r = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(initMs) };
            r.Tick += (_, _) => { open.IsEnabled = confirm.IsEnabled = true; _ready.Text = "yes"; r.Stop(); };
            r.Start();
        }
        else _ready.Text = "yes";
    }

    static Button Btn(string id, string text) { var b = new Button { Content = text, Margin = new Thickness(0, 0, 0, 4) }; AutomationProperties.SetAutomationId(b, id); return b; }

    void OpenDialog(bool owned)
    {
        string pre = owned ? "dlg" : "uDlg";
        var name = new TextBox { Width = 120 };
        var ok = Btn(pre + "Ok", "OK");
        AutomationProperties.SetAutomationId(name, pre + "Name");
        var d = new Window { Title = "", Owner = owned ? this : null, Width = 220, Height = 140, WindowStyle = WindowStyle.ToolWindow, ShowInTaskbar = false, Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual };
        AutomationProperties.SetAutomationId(d, "nameDialog");
        ok.Click += (_, _) => { _status.Text = "dialog ok: " + name.Text; d.Close(); };
        var p = new StackPanel { Margin = new Thickness(8) }; p.Children.Add(name); p.Children.Add(ok);
        d.Content = p;
        d.ShowDialog();
    }
}
