using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace StateScope.Agent;

/// <summary>
/// スクリーンセーバーを閉じる(1.45A、spec 02 §2.3、[仮案-79])。<c>--keep-awake</c> のとき、エージェントが動いている間
/// 0.5 秒ごとにスクリーンセーバーが動いているかを見て(<c>SPI_GETSCREENSAVERRUNNING</c>)、動いていれば閉じる:
/// その窓に <c>WM_CLOSE</c> を送り、1 秒で閉じなければその .scr のプロセスを終わらせる。疑似の入力は使わず、設定も変えない
/// (起動を止める <c>SPI_SETSCREENSAVEACTIVE</c> は、Windows 11 で設定ファイルに書く書かないに依らず誤り 329 で断られた)。
/// スクリーンセーバーが動いている間は UIA の操作が 1 回 2 秒ほどかかり、時間に敏感な確認がずれる(1.4A)。
/// 手を出さないもの: グループポリシーで決められたスクリーンセーバー(組織の決まりを回避しない)と、
/// 再開時にサインインを求めるスクリーンセーバー(画面のロックという保護を外さない)。どちらもログに警告を一度出すだけ。
/// 例外は投げない(試験は続けられる)。
/// </summary>
sealed class ScreenSaverGuard : IDisposable
{
    private const string PolicyKey = @"Software\Policies\Microsoft\Windows\Control Panel\Desktop";
    private readonly System.Threading.Timer _timer;
    private int _busy;

    private ScreenSaverGuard() => _timer = new System.Threading.Timer(_ => Tick(), null, 0, 500);

    /// <summary>止められないとき(ポリシー・ロックつき)の理由。止められるなら null。</summary>
    public static string? Untouchable()
    {
        try
        {
            using (var policy = Registry.CurrentUser.OpenSubKey(PolicyKey))
                if (policy?.GetValue("ScreenSaveActive") is not null || policy?.GetValue("SCRNSAVE.EXE") is not null || policy?.GetValue("ScreenSaverIsSecure") is not null)
                    return "the screen saver is set by group policy";
            using (var policy = Registry.LocalMachine.OpenSubKey(PolicyKey))
                if (policy?.GetValue("ScreenSaveActive") is not null || policy?.GetValue("SCRNSAVE.EXE") is not null)
                    return "the screen saver is set by group policy";
            if (Get(SpiGetScreenSaveSecure)) return "the screen saver asks for sign-in on resume (a screen lock is not turned off)";
        }
        catch (Exception e) { return $"cannot read the screen saver settings ({e.GetType().Name})"; }
        return null;
    }

    public static ScreenSaverGuard? Start()
    {
        try
        {
            if (Untouchable() is { } why)
            {
                AgentLog.Warn($"keep-awake: screen saver left alone: {why}; UI operations take about 2 s each while it runs");
                return null;
            }
            AgentLog.Info("keep-awake: the screen saver is closed whenever it starts (checked every 0.5 s; settings are not changed)");
            return new ScreenSaverGuard();
        }
        catch (Exception e)
        {
            AgentLog.Warn($"keep-awake: screen saver: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try { CloseIfRunning(); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>
    /// 動いているスクリーンセーバーを閉じる(ロックつき・ポリシーのものは閉じない)。窓に WM_CLOSE を送り、1 秒で閉じなければ .scr のプロセスを終わらせる(入力は送らない)。
    /// 閉じたら true。実行の前の事前診断(<c>status</c>)でも呼ぶ。
    /// </summary>
    public static bool CloseIfRunning()
    {
        try
        {
            if (!Get(SpiGetScreenSaverRunning) || Untouchable() is not null) return false;
            // 窓ごとにプロセスを読み、WM_CLOSE を送る。別のデスクトップの窓は、そのデスクトップを開いている間しか
            // プロセスを読めない(閉じた後は 0 が返った)ので、列挙の中で済ませる
            var pids = new HashSet<uint>();
            int count = 0;
            bool Close(IntPtr h)
            {
                GetWindowThreadProcessId(h, out uint pid);
                pids.Add(pid);
                PostMessage(h, WmClose, IntPtr.Zero, IntPtr.Zero);
                count++;
                return true;
            }
            // スクリーンセーバーは専用のデスクトップ「Screen-saver」で動く(Windows 11 で見た。ロックつきでなくても)
            IntPtr desk = OpenDesktop("Screen-saver", 0, false, DesktopReadObjects | DesktopWriteObjects);
            if (desk != IntPtr.Zero)
            {
                try { EnumDesktopWindows(desk, (h, _) => !IsWindowVisible(h) || Close(h), IntPtr.Zero); }
                finally { CloseDesktop(desk); }
            }
            if (count == 0)
            {
                // 同じデスクトップで動くもの: 窓のクラス、無ければ実行ファイルが .scr のプロセスの表示中の窓
                IntPtr w = FindWindow("WindowsScreenSaverClass", null);
                if (w != IntPtr.Zero) Close(w);
                else
                {
                    var scr = ScrProcessIds();
                    EnumWindows((h, _) =>
                    {
                        GetWindowThreadProcessId(h, out uint pid);
                        return !(scr.Contains(pid) && IsWindowVisible(h)) || Close(h);
                    }, IntPtr.Zero);
                }
            }
            if (count == 0)
            {
                WarnSometimes("keep-awake: the screen saver is running but its window was not found");
                return false;
            }
            for (int i = 0; i < 10 && Get(SpiGetScreenSaverRunning); i++) Thread.Sleep(100);
            if (!Get(SpiGetScreenSaverRunning))
            {
                AgentLog.Info($"keep-awake: closed the running screen saver ({count} window(s), WM_CLOSE)");
                return true;
            }
            // WM_CLOSE で閉じないもの(D3D のスクリーンセーバー Mystify は、窓が消えてもプロセスが残り、動いているままになった。Windows 11):
            // その .scr のプロセスを終わらせる
            pids.IntersectWith(ScrProcessIds());   // 実行ファイルが .scr のものだけ
            if (pids.Count == 0) WarnSometimes("keep-awake: the screen saver window does not belong to a .scr process; not ended");
            foreach (var pid in pids)
            {
                try { using var p = Process.GetProcessById((int)pid); p.Kill(); }
                catch (Exception e) { AgentLog.Warn($"keep-awake: cannot end the screen saver process {pid}: {e.GetType().Name}"); }
            }
            for (int i = 0; i < 20 && Get(SpiGetScreenSaverRunning); i++) Thread.Sleep(100);
            bool closed = !Get(SpiGetScreenSaverRunning);
            if (closed) AgentLog.Info($"keep-awake: ended the running screen saver (it did not close on WM_CLOSE; {pids.Count} process(es))");
            else WarnSometimes("keep-awake: the screen saver is still running");
            return closed;
        }
        catch (Exception e)
        {
            AgentLog.Warn($"keep-awake: closing the screen saver: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    private static long _lastWarn;

    /// <summary>0.5 秒ごとに見るので、同じ警告は 1 分に 1 度まで。</summary>
    private static void WarnSometimes(string message)
    {
        long now = Environment.TickCount64, last = Interlocked.Read(ref _lastWarn);
        if (last != 0 && now - last < 60_000) return;
        Interlocked.Exchange(ref _lastWarn, now);
        AgentLog.Warn(message);
    }

    private static HashSet<uint> ScrProcessIds()
    {
        var ids = new HashSet<uint>();
        foreach (var p in Process.GetProcesses())
        {
            // MainModule は読めないことがある(スクリーンセーバーは別のデスクトップで動く)ので、限られた権限で実行ファイルの名前だけ読む
            try { if (ImagePath((uint)p.Id)?.EndsWith(".scr", StringComparison.OrdinalIgnoreCase) == true) ids.Add((uint)p.Id); }
            catch { }
            finally { p.Dispose(); }
        }
        return ids;
    }

    private static string? ImagePath(uint pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int n = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    public void Dispose() => _timer.Dispose();

    private static bool Get(uint action) => SystemParametersInfo(action, 0, out bool value, 0) && value;

    // --- Win32 (user32) ---
    private const uint SpiGetScreenSaverRunning = 0x0072, SpiGetScreenSaveSecure = 0x0076;
    private const uint WmClose = 0x0010;
    private const uint DesktopReadObjects = 0x0001, DesktopWriteObjects = 0x0080;
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string? windowName);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, EnumWindowsProc proc, IntPtr lParam);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, System.Text.StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
