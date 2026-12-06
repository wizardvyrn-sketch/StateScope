// S-1 の計測対象(使い捨て)。
// 使い方: S1Target --ui wpf|winforms --count N [--mutate-ms M]
//   N 個のテキストボックス(AutomationId = e0..e{N-1})と、時刻を書く "stamp" を持つウィンドウを出す。
//   --mutate-ms を付けると、M ミリ秒ごとに stamp に Stopwatch.GetTimestamp()(QPC。全プロセス共通の時計)を書く。
//   フォーカスを奪わないように、アクティブにせずに表示する。準備ができたらタイトルの末尾に " ready" を付ける。
using System;
using System.Diagnostics;

namespace S1Target;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string ui = Arg(args, "--ui", "wpf");
        int count = int.Parse(Arg(args, "--count", "100"));
        int mutateMs = int.Parse(Arg(args, "--mutate-ms", "0"));
        return ui == "winforms" ? WinFormsTarget.Run(count, mutateMs) : WpfTarget.Run(count, mutateMs);
    }

    static string Arg(string[] args, string name, string fallback)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }
}

static class WpfTarget
{
    public static int Run(int count, int mutateMs)
    {
        var app = new System.Windows.Application();
        var panel = new System.Windows.Controls.WrapPanel();
        for (int i = 0; i < count; i++)
        {
            var tb = new System.Windows.Controls.TextBox { Text = $"value {i}", Width = 80 };
            System.Windows.Automation.AutomationProperties.SetAutomationId(tb, $"e{i}");
            panel.Children.Add(tb);
        }
        var stamp = new System.Windows.Controls.TextBox { Text = "0", Width = 300 };
        System.Windows.Automation.AutomationProperties.SetAutomationId(stamp, "stamp");
        var root = new System.Windows.Controls.DockPanel();
        System.Windows.Controls.DockPanel.SetDock(stamp, System.Windows.Controls.Dock.Top);
        root.Children.Add(stamp);
        root.Children.Add(new System.Windows.Controls.ScrollViewer { Content = panel });

        var win = new System.Windows.Window
        {
            Title = $"S1Target wpf {count}",
            Width = 800,
            Height = 600,
            Content = root,
            ShowActivated = false,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
        };
        if (mutateMs > 0)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(mutateMs) };
            timer.Tick += (_, _) => stamp.Text = Stopwatch.GetTimestamp().ToString();
            timer.Start();
        }
        win.ContentRendered += (_, _) => win.Title += " ready";
        return app.Run(win);
    }
}

sealed class NoActivateForm : System.Windows.Forms.Form
{
    protected override bool ShowWithoutActivation => true;
}

static class WinFormsTarget
{
    public static int Run(int count, int mutateMs)
    {
        System.Windows.Forms.Application.EnableVisualStyles();
        var form = new NoActivateForm
        {
            Text = $"S1Target winforms {count}",
            Width = 800,
            Height = 600,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(0, 0),
        };
        var flow = new System.Windows.Forms.FlowLayoutPanel { Dock = System.Windows.Forms.DockStyle.Fill, AutoScroll = true };
        flow.SuspendLayout();
        for (int i = 0; i < count; i++)
            flow.Controls.Add(new System.Windows.Forms.TextBox { Name = $"e{i}", Text = $"value {i}", Width = 80 });
        flow.ResumeLayout();
        var stamp = new System.Windows.Forms.TextBox { Name = "stamp", Text = "0", Dock = System.Windows.Forms.DockStyle.Top };
        form.Controls.Add(flow);
        form.Controls.Add(stamp);
        if (mutateMs > 0)
        {
            var timer = new System.Windows.Forms.Timer { Interval = mutateMs };
            timer.Tick += (_, _) => stamp.Text = Stopwatch.GetTimestamp().ToString();
            timer.Start();
        }
        form.Shown += (_, _) => form.BeginInvoke(() => form.Text += " ready");
        System.Windows.Forms.Application.Run(form);
        return 0;
    }
}
