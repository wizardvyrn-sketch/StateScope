using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using StateScope.Core.Definitions;

namespace StateScope.Agent;

/// <summary>
/// エージェントが起動した対象アプリのプロセス(2.7-4)。操作できるのは、ここで起動したプロセスのウィンドウだけ(2.7-5)。
/// 状態: notStarted / running / closed(エージェントが閉じた)/ exited(自分で終了、終了コード 0)/ crashed(終了コードが 0 以外)。
/// 1.4A: 開発者が起動したプロセスを借りる(<see cref="Adopt"/>、run --attach)。借りたプロセスは閉じない・終了させない(手放すだけ)。
/// </summary>
sealed class ProcessHost : IDisposable
{
    private Process? _proc;
    private bool _closedByAgent;
    private bool _adopted;

    /// <summary>借りたプロセスか(閉じない)。</summary>
    public bool Adopted => _adopted && _proc is not null;

    public int? Id => _proc is { HasExited: false } p ? p.Id : null;

    public int? LastId => _proc?.Id;

    public string State
    {
        get
        {
            if (_proc is null) return "notStarted";
            if (!_proc.HasExited) return "running";
            if (_closedByAgent) return "closed";
            try { return _proc.ExitCode == 0 ? "exited" : "crashed"; }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return "exited"; } // 借りたプロセスは終了コードを読めないことがある
        }
    }

    /// <param name="output">渡すと、標準出力と標準エラーを1行ずつ渡す(ログの端末の stdout: true、1.13A)。別のスレッドから呼ばれる。</param>
    public Process Start(LaunchDef launch, bool hidden, Action<string>? output = null, System.Text.Encoding? encoding = null)
    {
        Kill();
        if (string.IsNullOrEmpty(launch.Path)) throw new InvalidOperationException("launch.path is empty");
        var psi = new ProcessStartInfo(launch.Path, launch.Args ?? "")
        {
            UseShellExecute = false,
            CreateNoWindow = hidden,
            WorkingDirectory = launch.WorkDir ?? Path.GetDirectoryName(launch.Path) ?? Environment.CurrentDirectory,
        };
        if (output is not null)
        {
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = encoding ?? System.Text.Encoding.UTF8;
        }
        psi.Environment[ProbeServer.PipeEnv] = ProbeServer.PipeName; // 起動したアプリのプローブは、このエージェントのパイプへ(1.12A)
        if (!OperatingSystem.IsWindows()) psi.Environment[ProbeServer.SocketEnv] = ProbeServer.SocketPath; // 1.53A: Linux の Python・Node のプローブはこの Unix ソケットへ
        foreach (var (k, v) in launch.Env) psi.Environment[k] = v;
        // 新しいプロセスが立ち上がってから印を消す。先に消すと、起動にかかる数十ミリ秒の間、強制終了した前のプロセス
        // (終了コードが 0 でない)が「落ちた」(crashed)に見える(1.6A の試験で、シナリオの開始直後にサーバーの crash が出た)
        var started = new Process { StartInfo = psi };
        if (output is not null)
        {
            // 読み出さないと、出力のバッファが満ちて対象のプロセスが止まる。だから必ず読み続ける
            started.OutputDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
            started.ErrorDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
        }
        if (!started.Start()) throw new InvalidOperationException($"failed to start {launch.Path}");
        if (output is not null) { started.BeginOutputReadLine(); started.BeginErrorReadLine(); }
        _proc = started;
        _closedByAgent = false;
        _adopted = false;
        AgentLog.Info($"started {Path.GetFileName(launch.Path)} pid={_proc.Id}");
        return _proc;
    }

    /// <summary>
    /// 起動中の同じ実行ファイルのプロセスを借りる(run --attach)。launch.path と実行ファイルのパスが一致するものだけ。
    /// 複数あれば、表示されたウィンドウを持つものを選ぶ。それでも決まらなければ誤りにする。
    /// </summary>
    public Process Adopt(LaunchDef launch)
    {
        if (string.IsNullOrEmpty(launch.Path)) throw new InvalidOperationException("launch.path is empty: nothing to attach to");
        var full = Path.GetFullPath(launch.Path);
        var candidates = new List<Process>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(full)))
        {
            try
            {
                if (!p.HasExited && string.Equals(p.MainModule?.FileName, full, StringComparison.OrdinalIgnoreCase)) candidates.Add(p);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } // 別のユーザーのプロセスなど
        }
        if (candidates.Count > 1) candidates = candidates.Where(p => WindowsOrNone(p.Id).Any(w => w.Owner == IntPtr.Zero)).ToList();
        if (candidates.Count == 0) throw new InvalidOperationException($"no running process of {Path.GetFileName(full)} to attach to (start it first, e.g. from the IDE)");
        if (candidates.Count > 1) throw new InvalidOperationException($"{candidates.Count} running processes of {Path.GetFileName(full)}: cannot tell which one to attach to");
        if (_proc is { HasExited: false } && !_adopted) Kill();
        _proc = candidates[0];
        _adopted = true;
        _closedByAgent = false;
        AgentLog.Info($"attached to {Path.GetFileName(full)} pid={_proc.Id}");
        return _proc;
    }

    /// <summary>借りたプロセスを手放す(閉じない)。</summary>
    private void Release()
    {
        AgentLog.Info($"released pid={_proc?.Id} (attached, left running)");
        _proc = null;
        _adopted = false;
    }

    /// <summary>
    /// ウィンドウを閉じる要求を出し、終わらなければ強制終了する。表示されたウィンドウが無いプロセス(サーバーなど)は、
    /// 閉じる要求を受け取れないので、待たずに終了させる(1.4A: 以前は 3 秒待ってから終了させていた)。借りたプロセスは手放すだけ。
    /// </summary>
    public async Task CloseAsync()
    {
        var p = _proc;
        if (p is null) return;
        if (_adopted) { Release(); return; }
        if (p.HasExited) return;
        _closedByAgent = true;
        if (!OperatingSystem.IsWindows())
        {
            // 1.51A: Linux は SIGTERM で閉じる要求を出し、3 秒で終わらなければ強制終了(Windows の窓のないプロセスと違い、サーバーも SIGTERM を受けられる)
            RequestTerminate(p);
            try { await p.WaitForExitAsync(new CancellationTokenSource(3000).Token); } catch { }
            if (!p.HasExited) Kill();
            return;
        }
        if (Windows(p.Id).Count == 0) { Kill(); return; }
        try { p.CloseMainWindow(); } catch { }
        try { await p.WaitForExitAsync(new CancellationTokenSource(3000).Token); } catch { }
        if (!p.HasExited) Kill();
    }

    public void Kill()
    {
        var p = _proc;
        if (p is null) return;
        if (_adopted) { Release(); return; }
        if (p.HasExited) return;
        _closedByAgent = true;
        try { p.Kill(entireProcessTree: true); p.WaitForExit(3000); } catch { }
    }

    /// <summary>
    /// 故障の注入(1.8A): 閉じた印を付けずに強制終了する。状態は crashed(終了コードが 0 でない)になり、落ちたときと同じに見える。
    /// 借りたプロセスには行わない。
    /// </summary>
    public void Crash()
    {
        var p = _proc;
        if (p is null || p.HasExited) return;
        if (_adopted) throw new InvalidOperationException("kill is not allowed on an attached process");
        try { p.Kill(entireProcessTree: true); p.WaitForExit(3000); } catch { }
        AgentLog.Info($"killed pid={p.Id} (fault injection)");
    }

    public void Dispose() => Kill();

    // ---- プロセスの親子(プローブの申告を、起動したプロセスの子孫からも受けるため。1.10A)----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref ProcessEntry32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref ProcessEntry32 e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>
    /// プロセスの祖先(親、親の親、…。最大 16 段)。<c>cmd /c node …</c> のように包んで起動したとき、
    /// 申告してくるのは起動したプロセスの子なので、その祖先に端末のプロセスがあるかで決める。
    /// </summary>
    public static List<int> Ancestors(int pid)
    {
        if (!OperatingSystem.IsWindows()) return AncestorsFromProc(pid);
        var parent = new Dictionary<int, int>();
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return [];
        try
        {
            var e = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                parent[(int)e.th32ProcessID] = (int)e.th32ParentProcessID;
        }
        finally { CloseHandle(snap); }
        var list = new List<int>();
        for (int cur = pid, i = 0; i < 16 && parent.TryGetValue(cur, out int pp) && pp != 0 && pp != cur && !list.Contains(pp); i++, cur = pp)
            list.Add(pp);
        return list;
    }

    /// <summary>1.51A(Linux 対応 L-1): /proc/&lt;pid&gt;/stat の 4 番目の欄(親の PID)をたどる。</summary>
    private static List<int> AncestorsFromProc(int pid)
    {
        var list = new List<int>();
        for (int cur = pid, i = 0; i < 16; i++)
        {
            int pp = ParentFromProc(cur);
            if (pp <= 0 || pp == cur || list.Contains(pp)) break;
            list.Add(pp);
            cur = pp;
        }
        return list;
    }

    private static int ParentFromProc(int pid)
    {
        try
        {
            // 形: "pid (comm) state ppid ..."。comm に空白や括弧が入りうるので、最後の ')' の後から読む
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            var rest = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return int.Parse(rest[1], System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return 0; }
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)] private static extern int SysKill(int pid, int sig);

    /// <summary>1.51A: Linux で「閉じる要求」(SIGTERM)。Windows の CloseMainWindow に当たる。</summary>
    private static void RequestTerminate(Process p)
    {
        try { _ = SysKill(p.Id, 15 /* SIGTERM */); } catch { }
    }

    /// <summary>表示中の窓(Windows だけ。ほかの OS は空)。</summary>
    private static List<Win> WindowsOrNone(int pid) => OperatingSystem.IsWindows() ? Windows(pid) : [];

    // ---- ウィンドウ(Win32。UIA より安い)----

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    /// <param name="Popup">ポップアップの窓か(1.38A、W-8)。includePopups のときだけ true のものが入る。</param>
    public sealed record Win(IntPtr Handle, IntPtr Owner, string Title, string ClassName, bool Popup = false);

    /// <summary>
    /// プロセスの、表示されているトップレベルのウィンドウ(Z オーダー順、手前から)。補助ウィンドウは除く。
    /// ポップアップの窓(1.38A、W-8)は includePopups のときだけ(証拠の画像)。ダイアログ・主ウィンドウ・操作の間に開いた窓には数えない。
    /// </summary>
    public static List<Win> Windows(int pid, bool includePopups = false)
    {
        var list = new List<Win>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint wpid);
            if (wpid == pid && IsWindowVisible(h))
            {
                var title = new StringBuilder(512);
                GetWindowText(h, title, title.Capacity);
                var cls = new StringBuilder(256);
                GetClassName(h, cls, cls.Capacity);
                bool popup = !IsHelperClass(cls.ToString()) && IsPopup(h);
                if (!IsHelperClass(cls.ToString()) && (includePopups || !popup))
                    list.Add(new Win(h, GetWindow(h, 4 /* GW_OWNER */), title.ToString(), cls.ToString(), popup));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// 補助ウィンドウのクラス名か(spec 03 §3.1.1)。ダイアログにも主ウィンドウの候補にもしない。
    /// 1.28B: コンソールのプログラム(python.exe など)をコンソールの無い親から起動すると、疑似コンソールのウィンドウが
    /// 対象のプロセスのウィンドウとして見え、ダイアログになっていた(S-6、試用の改善案 T-4)。
    /// </summary>
    public static bool IsHelperClass(string className) =>
        className is "IME" or "MSCTFIME UI" or "tooltips_class32" or "PseudoConsoleWindow" or "ConsoleWindowClass";

    /// <summary>補助ウィンドウかポップアップの窓か(UIA のウィンドウが開いたイベントの経路で使う。見張りと同じ規則)。</summary>
    public static bool IsHelper(IntPtr hwnd)
    {
        var cls = new StringBuilder(256);
        GetClassName(hwnd, cls, cls.Capacity);
        return IsHelperClass(cls.ToString()) || IsPopup(hwnd);
    }

    /// <summary>ポップアップの窓か(1.38A、W-8、spec 03 §3.1.1、[仮案-68])。規則は Core の WindowKinds.IsPopup。</summary>
    public static bool IsPopup(IntPtr hwnd) =>
        StateScope.Core.Judging.WindowKinds.IsPopup(GetWindowLongPtr(hwnd, -16 /* GWL_STYLE */).ToInt64() & 0xFFFFFFFFL, GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */).ToInt64() & 0xFFFFFFFFL);

    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>窓が Win32 で押せるか(1.44A、D-0)。WPF はモーダルの間、持ち主の窓を無効にするが UIA の IsEnabled は true のまま(S-11)。</summary>
    public static bool Enabled(IntPtr hwnd) => IsWindowEnabled(hwnd);

    /// <summary>窓がまだあり、そのプロセスのものか(1.44A、D-3。隠れていてもよい)。</summary>
    public static bool Alive(IntPtr hwnd, int pid) =>
        hwnd != IntPtr.Zero && IsWindow(hwnd) && GetWindowThreadProcessId(hwnd, out uint wpid) != 0 && wpid == pid;

    /// <summary>窓の状態 normal / minimized / maximized / hidden(1.44A、D-3、記号の値 window.state)。</summary>
    public static string StateOf(IntPtr hwnd) =>
        StateScope.Core.Judging.WindowKinds.State(IsWindowVisible(hwnd), IsIconic(hwnd), IsZoomed(hwnd));

    /// <summary>子の窓を含むトップレベルの窓(GA_ROOT。持ち主はたどらない)。</summary>
    public static IntPtr RootOf(IntPtr hwnd) => GetAncestor(hwnd, 2 /* GA_ROOT */);

    public static string Title(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }
}
