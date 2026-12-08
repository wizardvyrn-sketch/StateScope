using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.AspNetCore.SignalR.Client;
using StateScope.Probe;

namespace Sample.Cropper;

// 切り出し端末(WPF)。画面: 待機 → 受信中 → 編集 → 待機(「保存しました」か「キャンセルしました」)。
// サーバーが SignalR で依頼(J0001…)を知らせると、画像を取り、範囲(X・Y・幅・高さ。画像の上をドラッグしても決まる)を決めて
// 「切り出す」で PNG をサーバーに送る。「キャンセル」では何も送らず、サーバーに取り消しだけを伝える。
// AutomationId は StateScope の参照要素名と同じ。範囲は UIA の値の設定(type)で入れられる(合成の入力が要らない)。
// 使い方: Sample.Cropper [--server http://localhost:5080] [--bugs crop-offset,cancel-uploads]
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Bugs.Init(args);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new CropWindow(Bugs.Arg(args, "--server", "http://localhost:5080")));
    }
}

public sealed class CropWindow : Window
{
    private readonly HttpClient _http;
    private readonly HubConnection _hub;
    private readonly Grid _wait, _receive, _edit;
    private readonly TextBlock _lblLast, _lblReceiving, _lblJob, _lblImageSize, _lblError, _lblStatus;
    private readonly TextBox _txtX, _txtY, _txtW, _txtH;
    private readonly Button _btnCrop, _btnCancel;
    private readonly Image _img = new() { Stretch = Stretch.None };
    private readonly Canvas _canvas = new();
    private readonly Rectangle _sel = new() { Stroke = Brushes.Red, StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(40, 255, 0, 0)) };
    private BitmapSource? _bitmap;
    private string? _job;
    private Point? _dragFrom;
    private bool _busy;

    public CropWindow(string server)
    {
        _http = new HttpClient { BaseAddress = new Uri(server), Timeout = TimeSpan.FromSeconds(30) };
        Width = 760;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 40;
        Top = 320;
        ShowActivated = false;

        _lblLast = Text("まだ依頼はありません", "lblLast"); // 空の TextBlock は UIA で読めないことがあるので、初めから文を出す
        _wait = Panel(Text("画像を待っています", null), _lblLast);

        _lblReceiving = Text("", "lblReceiving");
        _receive = Panel(_lblReceiving);

        _lblJob = Text("", "lblJob");
        _lblImageSize = Text("", "lblImageSize");
        _txtX = Box("txtX"); _txtY = Box("txtY"); _txtW = Box("txtW"); _txtH = Box("txtH");
        _lblError = Text("", "lblError");
        _lblError.Foreground = Brushes.DarkRed;
        _lblError.TextWrapping = TextWrapping.Wrap;
        _btnCrop = Btn("切り出す", "btnCrop", async (_, _) => await Crop());
        _btnCancel = Btn("キャンセル", "btnCancel", async (_, _) => await Cancel());
        var side = new StackPanel { Width = 200, Margin = new Thickness(8) };
        foreach (var e in new UIElement[] { Text("依頼", null), _lblJob, Text("画像の大きさ", null), _lblImageSize,
                     Field("X", _txtX), Field("Y", _txtY), Field("幅", _txtW), Field("高さ", _txtH), _lblError, _btnCrop, _btnCancel })
            side.Children.Add(e);
        _canvas.Children.Add(_img);
        _canvas.Children.Add(_sel);
        _canvas.Background = Brushes.Transparent;
        _canvas.MouseLeftButtonDown += (_, e) => { _dragFrom = e.GetPosition(_canvas); _canvas.CaptureMouse(); };
        _canvas.MouseMove += (_, e) => { if (_dragFrom is { } p) SetRange(p, e.GetPosition(_canvas)); };
        _canvas.MouseLeftButtonUp += (_, e) => { if (_dragFrom is { } p) SetRange(p, e.GetPosition(_canvas)); _dragFrom = null; _canvas.ReleaseMouseCapture(); };
        AutomationProperties.SetAutomationId(_canvas, "imgSource");
        var view = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform, Margin = new Thickness(8) };
        _edit = new Grid();
        _edit.ColumnDefinitions.Add(new ColumnDefinition());
        _edit.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _edit.Children.Add(view);
        Grid.SetColumn(side, 1);
        _edit.Children.Add(side);

        _lblStatus = Text("切断", "lblStatus");
        var dock = new DockPanel();
        DockPanel.SetDock(_lblStatus, Dock.Bottom);
        dock.Children.Add(_lblStatus);
        var screens = new Grid();
        screens.Children.Add(_wait);
        screens.Children.Add(_receive);
        screens.Children.Add(_edit);
        dock.Children.Add(screens);
        Content = dock;
        Show(_wait);

        _hub = new HubConnectionBuilder().WithUrl(server.TrimEnd('/') + "/hub").WithAutomaticReconnect().Build();
        _hub.On<JobDto>("job", job => Dispatcher.BeginInvoke(async () => await Open(job)));
        _hub.Reconnecting += _ => { Dispatcher.BeginInvoke(() => SetStatus("再接続中")); return Task.CompletedTask; };
        _hub.Reconnected += _ => { Dispatcher.BeginInvoke(async () => { SetStatus("接続中"); await OpenPending(); }); return Task.CompletedTask; };
        _hub.Closed += _ => { Dispatcher.BeginInvoke(() => SetStatus("切断")); return Task.CompletedTask; };
        Loaded += async (_, _) => await Connect();
    }

    private async Task Connect()
    {
        for (int i = 0; ; i++)
        {
            try
            {
                await _hub.StartAsync();
                SetStatus("接続中");
                await OpenPending();
                return;
            }
            catch
            {
                SetStatus("切断");
                await Task.Delay(Math.Min(2000, 200 * (i + 1)));
            }
        }
    }

    /// <summary>つないだとき(つなぎ直したとき)に、まだ終わっていない依頼があれば開く。</summary>
    private async Task OpenPending()
    {
        try
        {
            var jobs = await _http.GetFromJsonAsync<List<JobDto>>("/api/jobs");
            var open = jobs?.LastOrDefault(j => j.Status is "sent" or "delivered");
            if (open is not null) await Open(open);
        }
        catch (HttpRequestException)
        {
        }
    }

    private async Task Open(JobDto job)
    {
        if (_busy || _job == job.Job) return; // 1 件ずつ。編集中に届いた依頼は、終わってからも開かない(サーバーに残る)
        _busy = true;
        _job = job.Job;
        _lblReceiving.Text = $"{job.Job} の画像を受け取っています";
        Show(_receive);
        try
        {
            var bytes = await _http.GetByteArrayAsync($"/api/jobs/{job.Job}/image");
            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            _bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
            _bitmap.Freeze();
        }
        catch (Exception e)
        {
            Finish($"{job.Job} の画像を受け取れませんでした");
            MessageBox.Show(this, $"画像を受け取れません: {e.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _img.Source = _bitmap;
        _canvas.Width = _bitmap.PixelWidth;
        _canvas.Height = _bitmap.PixelHeight;
        _lblJob.Text = job.Job;
        _lblImageSize.Text = $"{_bitmap.PixelWidth} x {_bitmap.PixelHeight}";
        _txtX.Text = "0"; _txtY.Text = "0";
        _txtW.Text = _bitmap.PixelWidth.ToString(); _txtH.Text = _bitmap.PixelHeight.ToString();
        _btnCancel.IsEnabled = true;
        Validate();
        Show(_edit);
        StateProbe.Event("image.opened", ("id", job.Job));
    }

    private void SetRange(Point a, Point b)
    {
        if (_bitmap is null) return;
        int x0 = Clamp(Math.Min(a.X, b.X), _bitmap.PixelWidth), x1 = Clamp(Math.Max(a.X, b.X), _bitmap.PixelWidth);
        int y0 = Clamp(Math.Min(a.Y, b.Y), _bitmap.PixelHeight), y1 = Clamp(Math.Max(a.Y, b.Y), _bitmap.PixelHeight);
        _txtX.Text = x0.ToString(); _txtY.Text = y0.ToString();
        _txtW.Text = Math.Max(1, x1 - x0).ToString(); _txtH.Text = Math.Max(1, y1 - y0).ToString();
    }

    private static int Clamp(double v, int max) => (int)Math.Max(0, Math.Min(max, Math.Round(v)));

    /// <summary>範囲を確かめ、選択の枠を描く。範囲が正しくなければ「切り出す」を押せない。</summary>
    private Int32Rect? Validate()
    {
        Int32Rect? rect = null;
        string error = "";
        if (_bitmap is null) error = "画像がありません";
        else if (!int.TryParse(_txtX.Text, out int x) || !int.TryParse(_txtY.Text, out int y) || !int.TryParse(_txtW.Text, out int w) || !int.TryParse(_txtH.Text, out int h))
            error = "範囲は整数で入れてください";
        else if (w <= 0 || h <= 0) error = "幅と高さは 1 以上にしてください";
        else if (x < 0 || y < 0 || x + w > _bitmap.PixelWidth || y + h > _bitmap.PixelHeight) error = "範囲が画像の外に出ています";
        else rect = new Int32Rect(x, y, w, h);
        _lblError.Text = error;
        _btnCrop.IsEnabled = rect is not null && !_sending;
        if (rect is { } r)
        {
            Canvas.SetLeft(_sel, r.X); Canvas.SetTop(_sel, r.Y);
            _sel.Width = r.Width; _sel.Height = r.Height;
            _sel.Visibility = Visibility.Visible;
        }
        else _sel.Visibility = Visibility.Collapsed;
        return rect;
    }

    private bool _sending;

    private async Task Crop()
    {
        if (Validate() is not { } r || _job is null) return;
        StateProbe.Event("crop.requested", ("req", $"{_job} {r.Width}x{r.Height}"));
        SetSending(true);
        var (ok, message) = await Upload(r);
        SetSending(false);
        if (ok) Finish($"{_job} を保存しました ({r.Width} x {r.Height})");
        else MessageBox.Show(this, $"保存に失敗しました: {message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    /// <summary>範囲を切り出して PNG でサーバーに送る。</summary>
    private async Task<(bool Ok, string Message)> Upload(Int32Rect r)
    {
        // バグ crop-offset: 縦の位置に横の位置を使う(X と Y が違うと、依頼した範囲と違う画素を送る)
        var src = Bugs.On("crop-offset") && r.X + r.Height <= _bitmap!.PixelHeight ? new Int32Rect(r.X, r.X, r.Width, r.Height) : r;
        var crop = new CroppedBitmap(_bitmap, src);
        var enc = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        enc.Frames.Add(BitmapFrame.Create(crop));
        using var ms = new MemoryStream();
        enc.Save(ms);
        try
        {
            using var content = new ByteArrayContent(ms.ToArray());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            var res = await _http.PostAsync($"/api/jobs/{_job}/result?x={r.X}&y={r.Y}&w={r.Width}&h={r.Height}", content);
            return (res.IsSuccessStatusCode, $"{(int)res.StatusCode}");
        }
        catch (HttpRequestException e) { return (false, e.Message); }
    }

    private async Task Cancel()
    {
        if (_job is null) return;
        StateProbe.Event("crop.canceled", ("id", _job));
        SetSending(true);
        // バグ cancel-uploads: キャンセルの処理が、終わりの処理を共用していて、今の範囲の切り出しを送ってしまう
        // (画面は「キャンセルしました」になるが、サーバーには保存される。続く取り消しは断られ、その誤りを無視する)
        if (Bugs.On("cancel-uploads") && Validate() is { } r) await Upload(r);
        try
        {
            var res = await _http.PostAsync($"/api/jobs/{_job}/cancel", null);
            if (!res.IsSuccessStatusCode && !Bugs.On("cancel-uploads"))
            {
                SetSending(false);
                MessageBox.Show(this, $"キャンセルに失敗しました ({(int)res.StatusCode})", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        catch (HttpRequestException e)
        {
            SetSending(false);
            MessageBox.Show(this, $"サーバーにつながりません: {e.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        SetSending(false);
        Finish($"{_job} をキャンセルしました");
    }

    private void SetSending(bool on)
    {
        _sending = on;
        _btnCancel.IsEnabled = !on;
        foreach (var t in new[] { _txtX, _txtY, _txtW, _txtH }) t.IsReadOnly = on;
        Validate();
        StateProbe.Report("crop.sending", on);
    }

    private void Finish(string message)
    {
        _lblLast.Text = message;
        _busy = false;
        _img.Source = null;
        _bitmap = null;
        Show(_wait);
    }

    private void Show(Grid screen)
    {
        foreach (var g in new[] { _wait, _receive, _edit }) g.Visibility = g == screen ? Visibility.Visible : Visibility.Collapsed;
        Title = "切り出し - " + (screen == _wait ? "待機" : screen == _receive ? "受信中" : "編集");
        StateProbe.Report("app.screen", screen == _wait ? "Wait" : screen == _receive ? "Receive" : "Edit");
    }

    private void SetStatus(string s)
    {
        _lblStatus.Text = s;
        StateProbe.Report("hub.state", s);
    }

    private TextBox Box(string id)
    {
        var t = new TextBox { Width = 100, Margin = new Thickness(4, 0, 4, 4) };
        AutomationProperties.SetAutomationId(t, id);
        t.TextChanged += (_, _) => Validate();
        return t;
    }

    private static StackPanel Field(string label, TextBox box)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(new TextBlock { Text = label, Width = 40, Margin = new Thickness(4, 2, 4, 2) });
        p.Children.Add(box);
        return p;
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

    private sealed record JobDto(string Job, string Image, string Status);
}
