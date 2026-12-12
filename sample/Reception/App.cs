using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using StateScope.Probe;

namespace Sample.Reception;

// 受付端末(WPF)。画面: ホーム → 入力 → 完了。AutomationId は StateScope の参照要素名と同じにしてある。
// 使い方: Sample.Reception [--server http://localhost:5080] [--bugs flash-dialog,crash-input]
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Bugs.Init(args);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var win = new MainWindow(Bugs.Arg(args, "--server", "http://localhost:5080"));
        return app.Run(win);
    }
}

public sealed class MainWindow : Window
{
    private readonly HttpClient _http;
    private readonly Grid _home, _edit, _done;
    private readonly TextBox _txtName;
    private readonly Button _btnNew, _btnSubmit, _btnBack;
    private readonly TextBlock _lblNumber, _lblMessage;

    public MainWindow(string server)
    {
        _http = new HttpClient { BaseAddress = new Uri(server), Timeout = TimeSpan.FromSeconds(10) };
        Width = 420;
        Height = 260;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 40;
        Top = 40;
        ShowActivated = false;

        _btnNew = Btn("新規受付", "btnNew", (_, _) => Show(_edit!));
        _home = Panel(Text("受付番号を発行します", null), _btnNew);

        _txtName = new TextBox { Width = 240, Margin = new Thickness(4) };
        AutomationProperties.SetAutomationId(_txtName, "txtName");
        _txtName.TextChanged += (_, _) =>
        {
            _btnSubmit!.IsEnabled = _txtName.Text.Trim().Length > 0;
            // バグ name-check-modal: 入力の変更の処理の中でモーダルを出す。UIA の値の設定(type)がこの間戻らない(S-8 の d と同じ形)
            if (Bugs.On("name-check-modal") && _txtName.Text.Contains('!'))
                MessageBox.Show(this, "使えない文字が含まれています", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        _btnSubmit = Btn("登録", "btnSubmit", async (_, _) => await Submit());
        _btnSubmit.IsEnabled = false;
        _btnBack = Btn("戻る", "btnBack", (_, _) => Show(_home));
        _lblMessage = Text("", "lblMessage");
        _edit = Panel(Text("お名前", null), _txtName, _btnSubmit, _btnBack, _lblMessage);

        _lblNumber = Text("", "lblNumber");
        _lblNumber.FontSize = 32;
        _done = Panel(Text("受付番号", null), _lblNumber, Btn("最初に戻る", "btnHome", (_, _) => Show(_home)));

        var root = new Grid();
        root.Children.Add(_home);
        root.Children.Add(_edit);
        root.Children.Add(_done);
        Content = root;
        Show(_home);

        // 起動の準備(バグではない): 窓が出てから 0.8 秒は「新規受付」を押せない(設定の読み込みなどの準備を模す)。
        // 起動の直後に押すシナリオ(server-restart)で、操作が押せるまで待つこと(1.36A、X-5)を関門で確かめるため
        _btnNew.IsEnabled = false;
        Loaded += (_, _) =>
        {
            var ready = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            ready.Tick += (_, _) => { ready.Stop(); _btnNew.IsEnabled = true; };
            ready.Start();
            // バグ notice-loop(1.45A): 起動の 1 秒後に「お知らせ」(持ち主のあるモーダル)を出し、「後で」を押しても 0.7 秒後にまた出す
            if (Bugs.On("notice-loop"))
            {
                var notice = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
                notice.Tick += (_, _) =>
                {
                    notice.Stop();
                    ShowNotice();
                    notice.Interval = TimeSpan.FromMilliseconds(700);
                    notice.Start();
                };
                notice.Start();
            }
        };

        // プローブへの命令(1.31A): シナリオの do: { probe: new } で、ホームの「新規受付」と同じことをする。
        // 受け口はプローブの背景のスレッドから呼ばれるので、UI のスレッドに投函するだけにする(テーラリング・ガイド P-9)。知らない命令は無視する
        StateProbe.OnCommand(cmd => Dispatcher.BeginInvoke(() =>
        {
            if (cmd == "new" && _home.Visibility == Visibility.Visible) Show(_edit);
        }));
    }

    /// <summary>バグ notice-loop の「お知らせ」。閉じるまで主ウィンドウは押せない(WPF のモーダル)。</summary>
    private void ShowNotice()
    {
        var later = new Button { Content = "後で", Width = 80, Margin = new Thickness(8) };
        AutomationProperties.SetAutomationId(later, "noticeLater");
        var w = new Window
        {
            Title = "お知らせ", Owner = this, Width = 260, Height = 140, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = Left + 60, Top = Top + 60,
            Content = new StackPanel { Children = { new TextBlock { Text = "新しい版があります", Margin = new Thickness(8) }, later } },
        };
        later.Click += (_, _) => w.Close();
        w.ShowDialog();
    }

    private void Show(Grid screen)
    {
        foreach (var g in new[] { _home, _edit, _done }) g.Visibility = g == screen ? Visibility.Visible : Visibility.Collapsed;
        string id = screen == _home ? "Home" : screen == _edit ? "Edit" : "Done";
        Title = "受付 - " + (screen == _home ? "ホーム" : screen == _edit ? "入力" : "完了");
        if (screen == _edit) { _txtName.Text = ""; _lblMessage.Text = ""; }
        StateProbe.Report("app.screen", id);
    }

    private async Task Submit()
    {
        string name = _txtName.Text.Trim();
        if (Bugs.On("crash-input") && name.Contains('#'))
            throw new InvalidOperationException("unexpected character in name"); // 未処理の例外でプロセスが落ちる

        _btnSubmit.IsEnabled = false;
        _btnBack.IsEnabled = false;
        StateProbe.Report("app.sending", true);
        try
        {
            var res = await _http.PostAsJsonAsync("/api/tickets", new { name });
            if (!res.IsSuccessStatusCode)
            {
                MessageBox.Show(this, $"登録に失敗しました ({(int)res.StatusCode})", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                _btnSubmit.IsEnabled = true;
                return;
            }
            var t = await res.Content.ReadFromJsonAsync<TicketDto>();
            _lblNumber.Text = t?.Number ?? "";
            StateProbe.Report("app.lastNumber", _lblNumber.Text);
            StateProbe.Event("ticket.issued", ("number", _lblNumber.Text)); // 出来事(1.5A): 受け取った番号
            Show(_done);
            if (Bugs.On("flash-dialog")) FlashError();
        }
        catch (HttpRequestException e)
        {
            MessageBox.Show(this, $"サーバーにつながりません: {e.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            _btnSubmit.IsEnabled = true;
        }
        finally
        {
            _btnBack.IsEnabled = true;
            StateProbe.Report("app.sending", false);
        }
    }

    /// <summary>バグ flash-dialog: 「エラー」ウィンドウを 0.3 秒だけ出して閉じる。</summary>
    private void FlashError()
    {
        var w = new Window { Title = "エラー", Owner = this, Width = 240, Height = 120, ShowActivated = false, Content = new TextBlock { Text = "一時的なエラー", Margin = new Thickness(12) } };
        w.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { timer.Stop(); w.Close(); };
        timer.Start();
    }

    private static Grid Panel(params UIElement[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(16) };
        foreach (var c in children) stack.Children.Add(c);
        var g = new Grid();
        g.Children.Add(stack);
        return g;
    }

    private static TextBlock Text(string text, string? id)
    {
        var t = new TextBlock { Text = text, Margin = new Thickness(4) };
        if (id is not null) AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    private static Button Btn(string text, string id, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Width = 140, Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(b, id);
        b.Click += click;
        return b;
    }

    private sealed record TicketDto(long Id, string Number, string Name, string Status);
}
