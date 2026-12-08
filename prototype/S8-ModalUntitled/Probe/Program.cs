// S-8 rerun for 1.37A. Launches the S-8 target (WPF) itself and operates only that process, through UIA patterns
// and window messages to its own windows (no synthetic input, no focus change).
//   A: unowned untitled dialog -- are its elements under the main window, or only under the dialog's own window?
//   B: a modal opened inside SetValue blocks the target's UIA. Does IUIAutomation2.TransactionTimeout bound a read
//      that is in flight / issued while blocked? (default instance vs. 1.5s timeouts)
//   C: Win32 as the 1.37A agent would do it: find the #32770 dialog of the pid, read its Static text and button ids
//      (GetDlgCtrlID), PostMessage(WM_COMMAND, id) -> the blocked SetValue returns.
// Usage: S8Probe <path to S8Target.exe>
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;

const int AutomationIdProp = 30011, NameProp = 30005, ValuePattern = 10002, InvokePattern = 10000;
var exe = args[0];
var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
try
{
    IntPtr main = IntPtr.Zero;
    for (int i = 0; i < 100 && main == IntPtr.Zero; i++) { Thread.Sleep(100); main = W.TopLevel(p.Id).FirstOrDefault(h => W.Owner(h) == IntPtr.Zero); }
    Console.WriteLine($"main window 0x{main:X} title='{W.Text(main)}'");
    Thread.Sleep(500);

    var uia = new CUIAutomation8();
    IUIAutomationElement Find(IUIAutomationElement root, string id) => root.FindFirst(TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(AutomationIdProp, id));
    var root = uia.ElementFromHandle(main);

    // ---- A: unowned dialog
    ((IUIAutomationInvokePattern)Find(root, "openUnowned").GetCurrentPattern(InvokePattern)).Invoke();
    Thread.Sleep(700);
    var tops = W.TopLevel(p.Id);
    Console.WriteLine("A: top-level windows: " + string.Join(", ", tops.Select(h => $"0x{h:X} '{W.Text(h)}' {W.Class(h)} owner=0x{W.Owner(h):X}")));
    var underMain = Find(uia.ElementFromHandle(main), "uDlgName");
    var dlg = tops.First(h => h != main);
    var dlgRoot = uia.ElementFromHandle(dlg);
    var underDlg = Find(dlgRoot, "uDlgName");
    Console.WriteLine($"A: uDlgName under main: {(underMain is null ? "not found" : "found")}; under the dialog window: {(underDlg is null ? "not found" : "found")}");
    if (underDlg is not null)
    {
        ((IUIAutomationValuePattern)underDlg.GetCurrentPattern(ValuePattern)).SetValue("unowned");
        ((IUIAutomationInvokePattern)Find(dlgRoot, "uDlgOk").GetCurrentPattern(InvokePattern)).Invoke();
        Thread.Sleep(500);
        var status = Find(uia.ElementFromHandle(main), "status");
        Console.WriteLine($"A: after typing and OK inside the unowned dialog: status='{status.CurrentName}', windows now {W.TopLevel(p.Id).Count}");
    }

    // ---- B + C
    var counterDefault = Find(root, "counter");
    var uia2 = new CUIAutomation8();
    ((IUIAutomation2)uia2).TransactionTimeout = 1500;
    ((IUIAutomation2)uia2).ConnectionTimeout = 1500;
    var root2 = uia2.ElementFromHandle(main);
    var counterShort = root2.FindFirst(TreeScope.TreeScope_Descendants, uia2.CreatePropertyCondition(AutomationIdProp, "counter"));
    var amount = Find(root, "amount");
    Console.WriteLine($"B: counter before: default='{counterDefault.CurrentName}' short='{counterShort.CurrentName}'");

    // a read loop that is running when the modal opens (short-timeout instance)
    var loopTimes = new List<(double At, double Ms, string Result)>();
    var swAll = Stopwatch.StartNew();
    bool stopLoop = false;
    var loop = new Thread(() =>
    {
        while (!stopLoop)
        {
            var sw = Stopwatch.StartNew();
            string r;
            try { r = counterShort.CurrentName; } catch (Exception e) { r = e.GetType().Name + " 0x" + e.HResult.ToString("X"); }
            lock (loopTimes) loopTimes.Add((swAll.Elapsed.TotalSeconds, sw.Elapsed.TotalMilliseconds, r));
            Thread.Sleep(100);
        }
    }) { IsBackground = true };
    loop.SetApartmentState(ApartmentState.MTA);
    loop.Start();
    Thread.Sleep(300);

    var setSw = Stopwatch.StartNew();
    double setReturned = -1;
    var setter = new Thread(() => { try { ((IUIAutomationValuePattern)amount.GetCurrentPattern(ValuePattern)).SetValue("999"); } catch (Exception e) { Console.WriteLine("B: SetValue threw " + e.Message); } setReturned = setSw.Elapsed.TotalSeconds; }) { IsBackground = true };
    setter.SetApartmentState(ApartmentState.MTA);
    setter.Start();

    // detect the new window by Win32 only
    IntPtr box = IntPtr.Zero;
    while (box == IntPtr.Zero && setSw.Elapsed < TimeSpan.FromSeconds(5)) { box = W.TopLevel(p.Id).FirstOrDefault(h => h != main && W.Class(h) == "#32770"); if (box == IntPtr.Zero) Thread.Sleep(10); }
    Console.WriteLine($"C: #32770 appeared after {setSw.Elapsed.TotalMilliseconds:0}ms; SetValue returned yet: {setReturned >= 0}");

    // one read with the default instance while blocked (in its own thread, bounded wait for reporting)
    double defMs = -1; string defRes = "";
    var defT = new Thread(() => { var sw = Stopwatch.StartNew(); try { defRes = counterDefault.CurrentName; } catch (Exception e) { defRes = e.GetType().Name; } defMs = sw.Elapsed.TotalMilliseconds; }) { IsBackground = true };
    defT.SetApartmentState(ApartmentState.MTA);
    defT.Start();

    Thread.Sleep(4000);
    var children = W.Children(box);
    Console.WriteLine("C: dialog children: " + string.Join(", ", children.Select(h => $"{W.Class(h)} id={W.CtrlId(h)} '{W.Text(h)}' enabled={W.IsWindowEnabled(h)} visible={W.IsWindowVisible(h)}")));
    Console.WriteLine($"C: dialog title='{W.Text(box)}' owner=0x{W.Owner(box):X} pid-match={W.Pid(box) == p.Id}");
    var btn = children.First(h => W.Class(h) == "Button");
    int id = W.CtrlId(btn);
    var closeSw = Stopwatch.StartNew();
    W.PostMessage(box, 0x0111 /* WM_COMMAND */, (IntPtr)(id & 0xFFFF) /* BN_CLICKED = 0 in the high word */, btn);
    while (setReturned < 0 && closeSw.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(10);
    Console.WriteLine($"C: posted WM_COMMAND id={id}; SetValue returned {closeSw.Elapsed.TotalMilliseconds:0}ms after the post ({setReturned:0.00}s after it started)");
    defT.Join(30000);
    Console.WriteLine($"B: default-instance read while blocked: {defMs:0}ms -> '{defRes}'");
    Thread.Sleep(800);
    stopLoop = true; loop.Join(5000);
    lock (loopTimes)
    {
        var slow = loopTimes.Where(x => x.Ms > 200).ToList();
        Console.WriteLine($"B: short-timeout loop: {loopTimes.Count} reads, max {loopTimes.Max(x => x.Ms):0}ms; slow reads: " + string.Join("; ", slow.Select(x => $"+{x.At:0.0}s {x.Ms:0}ms {x.Result}")));
        Console.WriteLine($"B: last read: '{loopTimes[^1].Result}'");
    }
}
finally
{
    try { p.Kill(); } catch { }
}

static class W
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static int Pid(IntPtr h) { GetWindowThreadProcessId(h, out var pid); return (int)pid; }
    public static List<IntPtr> TopLevel(int pid) { var l = new List<IntPtr>(); EnumWindows((h, _) => { if (Pid(h) == pid && IsWindowVisible(h)) l.Add(h); return true; }, IntPtr.Zero); return l; }
    public static List<IntPtr> Children(IntPtr parent) { var l = new List<IntPtr>(); EnumChildWindows(parent, (h, _) => { l.Add(h); return true; }, IntPtr.Zero); return l; }
    public static string Text(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }
    public static string Class(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }
    public static IntPtr Owner(IntPtr h) => GetWindow(h, 4 /* GW_OWNER */);
    public static int CtrlId(IntPtr h) => GetDlgCtrlID(h);
}
