#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property UseWindowsForms=true
#:property PublishAot=false
#:property PublishTrimmed=false
#:property Nullable=enable
#:package Microsoft.Playwright@1.65.2

// 使い方ガイド(docs/guide/)の画面写真を撮る。製品のコードではない。
//
//   dotnet build StateScope.slnx
//   dotnet run scripts/guide_capture.cs -- app            サンプルシステムを起動し、画面をたどって撮る
//   dotnet run scripts/guide_capture.cs -- page <html>[#anchor] <name> [width] [height]   レポートなどの HTML を撮る(アンカーの場所から)
//   dotnet run scripts/guide_capture.cs -- desktop        デスクトップ画面(StateScope.Desktop)をサンプルシステムで撮る
//                                                         (サンプルを一時フォルダに写して使う。画面にリポジトリの場所が写らないように)
//
// 決まりごと(CLAUDE.md): 撮るのは、このスクリプトが起動したウィンドウとページだけ。操作は UIA のパターン
// (Invoke / Value)と、ヘッドレスのブラウザーの中だけで行い、疑似キー入力は使わない。データは架空。
// 画面が消えている(ディスプレイの電源が切れている)間は、WPF の中身が白く写ることがある。

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Playwright;

var root = FindRoot();
var outDir = Path.Combine(root, "docs", "guide", "img");
Directory.CreateDirectory(outDir);

if (args.Length >= 3 && args[0] == "page")
{
    int w = args.Length > 3 ? int.Parse(args[3]) : 1100, h = args.Length > 4 ? int.Parse(args[4]) : 800;
    await ShootPage(args[1], args[2], w, h);
    return 0;
}
if (args.Length < 1 || args[0] is not ("app" or "desktop"))
{
    Console.Error.WriteLine("usage: guide_capture.cs app | desktop | page <html> <name> [width] [height]");
    return 1;
}

var work = Path.Combine(Path.GetTempPath(), "statescope-guide");
Directory.CreateDirectory(work);
foreach (var f in Directory.GetFiles(work)) File.Delete(f);
var started = new List<Process>();
if (args[0] == "desktop") return await CaptureDesktop();
try
{
    var sample = Path.Combine(root, "sample");
    var server = Start(Path.Combine(sample, "Server", "bin", "Debug", "net10.0", "Sample.Server.exe"),
        $"--urls http://localhost:5080 --db \"{Path.Combine(work, "guide.db")}\" --log \"{Path.Combine(work, "server.jsonl")}\"");
    using (var http = new HttpClient())
        for (int i = 0; ; i++)
        {
            try { if ((await http.GetAsync("http://localhost:5080/api/tickets")).IsSuccessStatusCode) break; } catch { }
            if (i > 100) throw new Exception("server did not start");
            await Task.Delay(200);
        }

    var display = Start(Path.Combine(sample, "Display", "bin", "Debug", "net10.0-windows", "Sample.Display.exe"), "");
    var reception = Start(Path.Combine(sample, "Reception", "bin", "Debug", "net10.0-windows", "Sample.Reception.exe"), "");
    var dWin = MainWindow(display);
    var rWin = MainWindow(reception);
    await Task.Delay(1500);

    Shoot(rWin, "reception-home");
    Shoot(dWin, "display-empty");

    Invoke(rWin, "btnNew");
    await Task.Delay(500);
    SetValue(rWin, "txtName", "見本 太郎");
    await Task.Delay(300);
    Shoot(rWin, "reception-edit");

    Invoke(rWin, "btnSubmit");
    await WaitFor(() => Value(rWin, "lblNumber") is { Length: > 0 }, "number issued");
    await Task.Delay(800);
    Shoot(rWin, "reception-done");
    Shoot(dWin, "display-waiting");

    using var pw = await Playwright.CreateAsync();
    await using var browser = await pw.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
    var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 640, Height = 420 } });
    await page.GotoAsync("http://localhost:5080/");
    await page.WaitForSelectorAsync("[data-testid=lstWaiting] li");
    await page.ScreenshotAsync(new() { Path = Path.Combine(outDir, "admin-waiting.png") });
    Console.WriteLine("saved admin-waiting.png");

    await page.ClickAsync("[data-testid=btnCallNext]");
    await page.WaitForFunctionAsync("document.querySelector('[data-testid=lblCalling]').textContent.length > 0");
    await Task.Delay(1000);
    await page.ScreenshotAsync(new() { Path = Path.Combine(outDir, "admin-called.png") });
    Console.WriteLine("saved admin-called.png");
    Shoot(dWin, "display-calling");
    return 0;
}
finally
{
    foreach (var p in started) { try { if (!p.HasExited) p.Kill(true); } catch { } }
}

// ---------------------------------------------------------------- デスクトップ画面

async Task<int> CaptureDesktop()
{
    // サンプル(ビルド済みの exe と定義)を一時フォルダに写す。実行の記録とトークンは写さない(トークンはここで作る)
    var copy = Path.Combine(work, "desktop");
    if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
    var sample = Path.Combine(root, "sample");
    foreach (var (app, tfm) in new[] { ("Server", "net10.0"), ("Reception", "net10.0-windows"), ("Display", "net10.0-windows") })
        CopyDir(Path.Combine(sample, app, "bin", "Debug", tfm), Path.Combine(copy, "sample", app, "bin", "Debug", tfm));
    var defs = Path.Combine(copy, "sample", "statescope");
    foreach (var sub in new[] { "", "screens", "model", "scenarios" })
    {
        Directory.CreateDirectory(Path.Combine(defs, sub));
        foreach (var f in Directory.GetFiles(Path.Combine(sample, "statescope", sub), "*.y*ml")) File.Copy(f, Path.Combine(defs, sub, Path.GetFileName(f)));
    }
    // 要確認の画面を見せるため、写しのモデルだけ管理画面の「Ready」を当てはまらない形に変える
    // (モデルに足りない状態がどう見えるかの例。状態の名前は残す: call シナリオが参照している。リポジトリのサンプルは変えない)
    var adminModel = Path.Combine(defs, "model", "admin.yaml");
    File.WriteAllLines(adminModel, File.ReadAllLines(adminModel).Select(l =>
        l.TrimStart().StartsWith("Ready:") ? l.Replace("{ empty: true }", "\"(guide: not modeled)\"") : l));
    var token = Path.Combine(defs, "secrets", "agent.token");
    Directory.CreateDirectory(Path.GetDirectoryName(token)!);
    File.WriteAllText(token, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));

    try
    {
        Start(Path.Combine(root, "src", "StateScope.Agent", "bin", "Debug", "net10.0-windows", "StateScope.Agent.exe"), $"--token-file \"{token}\" --no-tray");
        var app = Start(Path.Combine(root, "src", "StateScope.Desktop", "bin", "Debug", "net10.0-windows", "StateScope.Desktop.exe"),
            $"--settings \"{Path.Combine(copy, "desktop.json")}\" --defs \"{defs}\" --lang ja --page setup --no-splash");
        var win = MainWindow(app);
        await Task.Delay(2000);
        Shoot(win, "desktop-setup");

        // 実行: register だけ、flash-dialog のバグを入れて(要確認が出る)
        SelectNav(win, "NavRun");
        await Task.Delay(800);
        InvokeEl(ButtonNamed(win, "なし"));
        foreach (AutomationElement cb in Find(win, "ScenarioList").FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox)))
            if (cb.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "register")) is not null)
                ((TogglePattern)cb.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        SetValue(win, "EnvBox", "SAMPLE_BUGS=flash-dialog");
        await Task.Delay(300);
        Invoke(win, "RunButton");
        await Task.Delay(7000);
        Shoot(win, "desktop-run-progress");
        await WaitLong(() => Find(win, "RunButton").Current.IsEnabled, "run finished");
        await Task.Delay(1000);
        Shoot(win, "desktop-run-result");

        // 端末の今: つないで全部起動
        SelectNav(win, "NavLive");
        await Task.Delay(800);
        Invoke(win, "ConnectButton");
        await WaitLong(() => Find(win, "DisconnectButton").Current.IsEnabled, "connected");
        foreach (AutomationElement b in win.FindAll(TreeScope.Descendants, ButtonCondition("起動")))
        {
            await WaitLong(() => b.Current.IsEnabled, "launch enabled");
            InvokeEl(b);
            await Task.Delay(500);
        }
        await WaitLong(() => Find(win, "DisconnectButton").Current.IsEnabled, "launched");
        await Task.Delay(4000);
        Shoot(win, "desktop-live");
        foreach (AutomationElement b in win.FindAll(TreeScope.Descendants, ButtonCondition("閉じる")))
        {
            await WaitLong(() => b.Current.IsEnabled, "close enabled");
            InvokeEl(b);
            await Task.Delay(500);
        }
        await WaitLong(() => Find(win, "DisconnectButton").Current.IsEnabled, "closed");
        Invoke(win, "DisconnectButton");
        await Task.Delay(800);

        // 要確認の仕分け: AI には送らず、プロンプトだけ作る
        SelectNav(win, "NavReview");
        await Task.Delay(1200);
        ((TogglePattern)Find(win, "DryRunBox").GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        Invoke(win, "TriageButton");
        await Task.Delay(3000);
        Shoot(win, "desktop-review");

        // 英語表示
        Invoke(win, "LangButton");
        SelectNav(win, "NavRun");
        await Task.Delay(1000);
        Shoot(win, "desktop-run-en");
        return 0;
    }
    catch (Exception)
    {
        // 画面のエラーダイアログの文を出してから止める(原因を追えるように)
        // (持ち主のあるダイアログは、UIA では持ち主のウィンドウの子として出る)
        foreach (var p in started)
            foreach (AutomationElement top in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, p.Id)))
                foreach (AutomationElement w in top.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)))
                    foreach (AutomationElement t in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
                        Console.Error.WriteLine($"[{w.Current.Name}] {t.Current.Name}");
        throw;
    }
    finally
    {
        foreach (var p in started.AsEnumerable().Reverse()) { try { if (!p.HasExited) p.Kill(true); } catch { } }
    }
}

static void CopyDir(string from, string to)
{
    foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(d.Replace(from, to));
    Directory.CreateDirectory(to);
    foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, f.Replace(from, to), overwrite: true);
}

static void SelectNav(AutomationElement win, string id) => ((SelectionItemPattern)Find(win, id).GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
static void InvokeEl(AutomationElement e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
static Condition ButtonCondition(string name) => new AndCondition(
    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.NameProperty, name));
static AutomationElement ButtonNamed(AutomationElement win, string name) => win.FindFirst(TreeScope.Descendants, ButtonCondition(name)) ?? throw new Exception($"button not found: {name}");

static async Task WaitLong(Func<bool> cond, string what)
{
    for (int i = 0; i < 900; i++)
    {
        try { if (cond()) return; } catch (Exception) { }
        await Task.Delay(200);
    }
    throw new Exception($"timeout: {what}");
}

Process Start(string exe, string arguments)
{
    if (!File.Exists(exe)) throw new FileNotFoundException("build first: dotnet build StateScope.slnx", exe);
    var psi = new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
    psi.Environment.Remove("SAMPLE_BUGS");
    var p = Process.Start(psi)!;
    started.Add(p);
    return p;
}

static AutomationElement MainWindow(Process p)
{
    for (int i = 0; i < 100; i++)
    {
        p.Refresh();
        if (p.MainWindowHandle != IntPtr.Zero) return AutomationElement.FromHandle(p.MainWindowHandle);
        Thread.Sleep(100);
    }
    throw new Exception($"no window: {p.ProcessName}");
}

static AutomationElement Find(AutomationElement win, string id) =>
    win.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id))
    ?? throw new Exception($"element not found: {id}");

static void Invoke(AutomationElement win, string id) => ((InvokePattern)Find(win, id).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
static void SetValue(AutomationElement win, string id, string v) => ((ValuePattern)Find(win, id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(v);
static string? Value(AutomationElement win, string id)
{
    var e = Find(win, id);
    return e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value : e.Current.Name;
}

static async Task WaitFor(Func<bool> cond, string what)
{
    for (int i = 0; i < 50; i++)
    {
        try { if (cond()) return; } catch (Exception) { } // 画面が切り替わる前は要素がまだ無い
        await Task.Delay(200);
    }
    throw new Exception($"timeout: {what}");
}

void Shoot(AutomationElement win, string name)
{
    var hwnd = new IntPtr(win.Current.NativeWindowHandle);
    GetWindowRect(hwnd, out var r);
    // 見えない枠(サイズ変更用の余白)を除いた範囲
    if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var f, Marshal.SizeOf<RECT>()) != 0) f = r;
    using var full = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
    using (var g = Graphics.FromImage(full))
    {
        var hdc = g.GetHdc();
        try { PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */); }
        finally { g.ReleaseHdc(hdc); }
    }
    var crop = new Rectangle(f.Left - r.Left, f.Top - r.Top, f.Right - f.Left, f.Bottom - f.Top);
    using var bmp = full.Clone(crop, full.PixelFormat);
    bmp.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
    Console.WriteLine($"saved {name}.png ({bmp.Width}x{bmp.Height})");
}

async Task ShootPage(string html, string name, int width, int height)
{
    // report.html#tl-call のように、ページの中の場所(アンカー)を付けてもよい
    var hash = html.IndexOf('#');
    var (file, fragment) = hash >= 0 && !html.StartsWith("http") ? (html[..hash], html[hash..]) : (html, "");
    var url = file.StartsWith("http") ? file : new Uri(Path.GetFullPath(file)).AbsoluteUri + fragment;
    using var pw = await Playwright.CreateAsync();
    await using var browser = await pw.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
    var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = width, Height = height } });
    await page.GotoAsync(url);
    await Task.Delay(500);
    await page.ScreenshotAsync(new() { Path = Path.Combine(outDir, name + ".png") });
    Console.WriteLine($"saved {name}.png");
}

static string FindRoot()
{
    for (var d = new DirectoryInfo(Environment.CurrentDirectory); d is not null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "StateScope.slnx"))) return d.FullName;
    throw new Exception("run from inside the StateScope repository");
}

[DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
[DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
[DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
[StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
