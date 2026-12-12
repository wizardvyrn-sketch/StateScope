// S-11 probe. Launches the S-11 target itself and operates only that process, through UIA patterns and window
// messages to its own windows (no synthetic input). Scenes that may move the foreground / keyboard focus
// (WindowPattern restore, SetFocus) are measured last and reported with GetForegroundWindow before / after.
//   P1 (M-1) busy modal open: is the owner disabled (Win32 / UIA IsEnabled)? Does Invoke on a main-window button
//      run while the modal is open?
//   P3 (M-3) main window hidden while an unowned dialog is open: can the main window's elements still be read?
//   P6 (M-6) WPF modal opened inside SetValue: does WM_CLOSE close it and let the setter return?
//   P4 (M-4) minimized: IsOffscreen / values / FindFirst / Invoke while minimized; WindowPattern restore and foreground
//   P5 (M-5) LostFocus binding after ValuePattern.SetValue; then SetFocus to commit, and the foreground
// Usage: S11Probe <path to S11Target.exe>
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;

const int AutomationIdProp = 30011, OffscreenProp = 30022, EnabledProp = 30010;
const int ValuePattern = 10002, InvokePattern = 10000, WindowPattern = 10009;
var exe = args[0];
var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
var uia = new CUIAutomation8();
((IUIAutomation2)uia).TransactionTimeout = 5000;
((IUIAutomation2)uia).ConnectionTimeout = 5000;
try
{
    IntPtr main = IntPtr.Zero;
    for (int i = 0; i < 100 && main == IntPtr.Zero; i++) { Thread.Sleep(100); main = W.TopLevel(p.Id).FirstOrDefault(h => W.Owner(h) == IntPtr.Zero); }
    Console.WriteLine($"main window title='{W.Text(main)}' foreground-is-target={W.Fg() == main}");
    Thread.Sleep(500);
    IUIAutomationElement Root() => uia.ElementFromHandle(main);
    IUIAutomationElement? Find(IUIAutomationElement root, string id) => root.FindFirst(TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(AutomationIdProp, id));
    void Invoke(IUIAutomationElement e) => ((IUIAutomationInvokePattern)e.GetCurrentPattern(InvokePattern)).Invoke();
    string Status() { try { return Find(Root(), "status")?.CurrentName ?? "(not found)"; } catch (Exception e) { return e.GetType().Name; } }
    string Others() => string.Join(", ", W.TopLevel(p.Id).Where(h => h != main).Select(h => $"'{W.Text(h)}' {W.Class(h).Split('[')[0]} owner={(W.Owner(h) == main ? "main" : W.Owner(h) == IntPtr.Zero ? "none" : "other")}"));

    var next = Find(Root(), "next")!;
    Console.WriteLine("order: P5, P4 first (target not yet activated by anything), then P1, P3, P6");

    // ---- P5 LostFocus binding
    var lf = Find(Root(), "lfBox")!; var pc = Find(Root(), "pcBox")!; var apply = Find(Root(), "apply")!;
    Console.WriteLine($"P5: foreground is-target before any action={W.Fg() == main}");
    ((IUIAutomationValuePattern)lf.GetCurrentPattern(ValuePattern)).SetValue("abc");
    Thread.Sleep(200);
    Console.WriteLine($"P5: after SetValue(lfBox) foreground is-target={W.Fg() == main}");
    ((IUIAutomationValuePattern)pc.GetCurrentPattern(ValuePattern)).SetValue("xyz");
    Invoke(apply);
    Thread.Sleep(300);
    Console.WriteLine($"P5: SetValue lf=abc pc=xyz then Invoke apply -> status '{Status()}' (lfBox text '{((IUIAutomationValuePattern)lf.GetCurrentPattern(ValuePattern)).CurrentValue}')");
    // lfBox typed last: nothing else takes the focus before the button is invoked
    ((IUIAutomationValuePattern)pc.GetCurrentPattern(ValuePattern)).SetValue("pc2");
    ((IUIAutomationValuePattern)lf.GetCurrentPattern(ValuePattern)).SetValue("lf2");
    Invoke(apply);
    Thread.Sleep(300);
    Console.WriteLine($"P5: SetValue pc=pc2 then lf=lf2 (last) then Invoke apply -> status '{Status()}'");
    var fgBefore = W.Fg();
    try { lf.SetFocus(); Thread.Sleep(150); apply.SetFocus(); } catch (Exception e) { Console.WriteLine($"P5: SetFocus threw {e.GetType().Name} 0x{e.HResult:X}"); }
    Thread.Sleep(300);
    var fgAfter = W.Fg();
    Invoke(apply);
    Thread.Sleep(300);
    Console.WriteLine($"P5: after SetFocus(lfBox) + SetFocus(apply) + Invoke apply -> status '{Status()}'; foreground before is-target={fgBefore == main}, after is-target={fgAfter == main}, foreground changed={fgBefore != fgAfter}");

    // ---- P4 minimized
    Invoke(Find(Root(), "minimize")!);
    Thread.Sleep(600);
    Console.WriteLine($"P4: IsIconic={W.IsIconic(main)} IsWindowVisible={W.IsWindowVisible(main)}");
    try
    {
        var st = Find(Root(), "status");
        Console.WriteLine($"P4: status while minimized: {(st is null ? "not found" : $"'{st.CurrentName}' offscreen={st.GetCurrentPropertyValue(OffscreenProp)}")}; next offscreen={next.GetCurrentPropertyValue(OffscreenProp)} enabled={next.GetCurrentPropertyValue(EnabledProp)}");
        Invoke(next);
        Thread.Sleep(300);
        Console.WriteLine($"P4: Invoke next while minimized -> status '{Status()}'");
    }
    catch (Exception e) { Console.WriteLine($"P4: reading while minimized failed: {e.GetType().Name} 0x{e.HResult:X}"); }
    fgBefore = W.Fg();
    var wp = (IUIAutomationWindowPattern)Root().GetCurrentPattern(WindowPattern);
    Console.WriteLine($"P4: WindowPattern state={wp.CurrentWindowVisualState} (0 normal, 1 max, 2 min)");
    wp.SetWindowVisualState(WindowVisualState.WindowVisualState_Normal);
    Thread.Sleep(500);
    fgAfter = W.Fg();
    Console.WriteLine($"P4: after SetWindowVisualState(Normal): IsIconic={W.IsIconic(main)}; foreground before is-target={fgBefore == main}, after is-target={fgAfter == main}, foreground changed={fgBefore != fgAfter}; next offscreen={next.GetCurrentPropertyValue(OffscreenProp)}");

    // restoreLater: minimize and restore by the target itself
    Invoke(Find(Root(), "restoreLater")!);
    Thread.Sleep(300);
    Console.WriteLine($"P4: restoreLater: +0.3s IsIconic={W.IsIconic(main)}");
    Thread.Sleep(1700);
    Console.WriteLine($"P4: restoreLater: +2.0s IsIconic={W.IsIconic(main)} foreground is-target={W.Fg() == main}");


    // ---- P1 busy
    Invoke(Find(Root(), "busy")!);
    Thread.Sleep(400);
    Console.WriteLine($"P1: windows: {Others()}; main IsWindowEnabled={W.IsWindowEnabled(main)}; next UIA IsEnabled={next.GetCurrentPropertyValue(EnabledProp)}");
    var sw = Stopwatch.StartNew();
    string invokeResult;
    try { Invoke(next); invokeResult = $"returned in {sw.ElapsedMilliseconds}ms"; } catch (Exception e) { invokeResult = $"{e.GetType().Name} 0x{e.HResult:X} after {sw.ElapsedMilliseconds}ms"; }
    Thread.Sleep(200);
    Console.WriteLine($"P1: Invoke next while busy is open: {invokeResult}; status now '{Status()}'");
    Thread.Sleep(2200);
    Console.WriteLine($"P1: after busy closed: status '{Status()}', windows: [{Others()}]");

    // ---- P3 hidden main window
    Invoke(Find(Root(), "login")!);
    Thread.Sleep(600);
    Console.WriteLine($"P3: main IsWindowVisible={W.IsWindowVisible(main)} IsWindow={W.IsWindow(main)}; visible windows: [{Others()}]");
    try
    {
        var st = Find(Root(), "status");
        Console.WriteLine($"P3: status under the hidden main: {(st is null ? "not found" : $"'{st.CurrentName}' offscreen={st.GetCurrentPropertyValue(OffscreenProp)}")}; counter now '{Find(Root(), "counter")?.CurrentName}'");
    }
    catch (Exception e) { Console.WriteLine($"P3: reading the hidden main failed: {e.GetType().Name} 0x{e.HResult:X}"); }
    var sign = W.TopLevel(p.Id).First(h => W.Text(h) == "Sign in");
    var signRoot = uia.ElementFromHandle(sign);
    ((IUIAutomationValuePattern)Find(signRoot, "signName")!.GetCurrentPattern(ValuePattern)).SetValue("alice");
    Invoke(Find(signRoot, "signOk")!);
    Thread.Sleep(600);
    Console.WriteLine($"P3: after OK: main IsWindowVisible={W.IsWindowVisible(main)}; status '{Status()}'");

    // ---- P6 WPF modal inside SetValue, closed by WM_CLOSE
    var amount = Find(Root(), "wpfAmount")!;
    var setSw = Stopwatch.StartNew();
    double setReturned = -1;
    var setter = new Thread(() => { try { ((IUIAutomationValuePattern)amount.GetCurrentPattern(ValuePattern)).SetValue("999"); } catch (Exception e) { Console.WriteLine($"P6: SetValue threw {e.GetType().Name} 0x{e.HResult:X}"); } setReturned = setSw.Elapsed.TotalSeconds; }) { IsBackground = true };
    setter.SetApartmentState(ApartmentState.MTA);
    setter.Start();
    IntPtr warn = IntPtr.Zero;
    while (warn == IntPtr.Zero && setSw.Elapsed < TimeSpan.FromSeconds(5)) { warn = W.TopLevel(p.Id).FirstOrDefault(h => W.Text(h) == "Amount warning"); if (warn == IntPtr.Zero) Thread.Sleep(10); }
    Console.WriteLine($"P6: WPF modal appeared after {setSw.ElapsedMilliseconds}ms class={W.Class(warn).Split('[')[0]} win32 children={W.Children(warn).Count}; setter returned yet: {setReturned >= 0}");
    Thread.Sleep(1500);
    var closeSw = Stopwatch.StartNew();
    W.PostMessage(warn, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
    while (setReturned < 0 && closeSw.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(10);
    Thread.Sleep(300);
    Console.WriteLine($"P6: posted WM_CLOSE: setter returned {(setReturned < 0 ? "NOT within 10s" : $"{closeSw.ElapsedMilliseconds}ms after the post")}; dialog still open={W.IsWindow(warn) && W.IsWindowVisible(warn)}; status '{Status()}'");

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
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static IntPtr Fg() => GetForegroundWindow();
    public static int Pid(IntPtr h) { GetWindowThreadProcessId(h, out var pid); return (int)pid; }
    public static List<IntPtr> TopLevel(int pid) { var l = new List<IntPtr>(); EnumWindows((h, _) => { if (Pid(h) == pid && IsWindowVisible(h)) l.Add(h); return true; }, IntPtr.Zero); return l; }
    public static List<IntPtr> Children(IntPtr parent) { var l = new List<IntPtr>(); EnumChildWindows(parent, (h, _) => { l.Add(h); return true; }, IntPtr.Zero); return l; }
    public static string Text(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }
    public static string Class(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }
    public static IntPtr Owner(IntPtr h) => GetWindow(h, 4 /* GW_OWNER */);
}
