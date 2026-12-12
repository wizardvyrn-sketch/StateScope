// S-12 recorder. Launches the S-12 targets itself and only LISTENS to UI Automation events from those processes
// (Invoke, SelectionItem selected, window opened / closed, focus, and property changes of Value / ToggleState /
// SelectionItem.IsSelected / ExpandCollapseState), then turns them into a draft of scenario steps.
//   auto   <wpf.exe> <forms.exe>          : drives each target through UIA patterns (Invoke / SetValue / Toggle /
//                                           Select / ExpandCollapse; no synthetic input) and shows which events
//                                           each action produced
//   listen <seconds> <wpf.exe> <forms.exe>: only records, for a person operating the targets by hand
//   draft  <events.txt>                   : re-runs the draft rules on a saved record
// Output: the event log and the draft on the console, and <out>/events-<mode>.txt (out = the current folder).
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

const int AutomationIdProp = 30011, NameProp = 30005, ControlTypeProp = 30003;
const int ValueValueProp = 30045, ToggleStateProp = 30086, IsSelectedProp = 30079, ExpandStateProp = 30070;
const int InvokeEvt = 20009, SelectedEvt = 20012, WinOpenedEvt = 20016, WinClosedEvt = 20017, MenuOpenedEvt = 20003, TextChangedEvt = 20015;

string mode = args[0];
if (mode == "draft")   // draft <events.txt>: re-run the draft rules on a saved record
{
    var saved = File.ReadAllLines(args[1]).Select(l => l.Split('\t')).Where(f => f.Length >= 8)
        .Select(f => new Ev(long.Parse(f[0]), f[1], f[2], f[3], f[4], f[5], f[6], f[7])).ToList();
    foreach (var t in new[] { "wpf", "forms" })
    {
        Console.WriteLine($"draft [{t}]:");
        foreach (var line in Draft.Steps(saved.Where(e => e.Target == t).OrderBy(e => e.Ms).ToList())) Console.WriteLine("  " + line);
    }
    return;
}
int seconds = mode == "listen" ? int.Parse(args[1]) : 0;
string wpfExe = args[mode == "listen" ? 2 : 1], formsExe = args[mode == "listen" ? 3 : 2];

var uia = new CUIAutomation8();
((IUIAutomation2)uia).TransactionTimeout = 5000;
((IUIAutomation2)uia).ConnectionTimeout = 5000;
var targets = new Dictionary<int, string>();
var procs = new List<Process>();
foreach (var (exe, name) in new[] { (wpfExe, "wpf"), (formsExe, "forms") })
{
    var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
    procs.Add(p);
    targets[p.Id] = name;
}
var mains = new Dictionary<string, IntPtr>();
foreach (var p in procs)
{
    IntPtr h = IntPtr.Zero;
    for (int i = 0; i < 100 && h == IntPtr.Zero; i++) { Thread.Sleep(100); h = W.TopLevel(p.Id).FirstOrDefault(); }
    mains[targets[p.Id]] = h;
}
Thread.Sleep(800);

var log = new ConcurrentQueue<Ev>();
var sw = Stopwatch.StartNew();
var walker = uia.ControlViewWalker;
var handler = new Handler(uia, walker, targets, log, sw);
var root = uia.GetRootElement();
var sub = TreeScope.TreeScope_Subtree;
// Registering on the whole desktop's subtree hung (some other window did not answer), so: each top-level window of a
// target (the main window and, as they appear, its dialogs) gets its own registration; window opened on the root's children.
var registered = new HashSet<IntPtr>();
void RegisterNewWindows()
{
    foreach (var p in procs)
        foreach (var h in W.TopLevel(p.Id))
        {
            if (!registered.Add(h)) continue;
            var el = uia.ElementFromHandle(h);
            foreach (var id in new[] { InvokeEvt, SelectedEvt, WinClosedEvt, MenuOpenedEvt })
                uia.AddAutomationEventHandler(id, el, sub, null, handler);
            uia.AddPropertyChangedEventHandler(el, sub, null, handler, new[] { ValueValueProp, ToggleStateProp, IsSelectedProp, ExpandStateProp });
            Console.WriteLine($"  registered '{W.Text(h)}' ({sw.ElapsedMilliseconds}ms)");
        }
}
Console.WriteLine("registering...");
uia.AddAutomationEventHandler(WinOpenedEvt, root, TreeScope.TreeScope_Children, null, handler);
RegisterNewWindows();
uia.AddFocusChangedEventHandler(null, handler);
var watcher = new Thread(() => { while (true) { Thread.Sleep(150); try { RegisterNewWindows(); } catch (Exception e) { Console.WriteLine("register failed: " + e.Message); } } }) { IsBackground = true };
watcher.Start();
// Second channel: Win32 accessibility events (WinEvents, out of context = listen only, nothing is injected into the target)
var winEvents = new WinEvents(uia, targets, log, sw);
winEvents.Start();
Console.WriteLine($"listening to pids {string.Join(", ", targets.Select(t => $"{t.Value}={t.Key}"))}");

if (mode == "auto")
{
    foreach (var t in new[] { "wpf", "forms" }) try
    {
        IUIAutomationElement Root() => uia.ElementFromHandle(mains[t]);
        IUIAutomationElement Find(string aid) => Root().FindFirst(TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(AutomationIdProp, aid))
            ?? throw new InvalidOperationException($"{t}: {aid} not found");
        IUIAutomationElement Child(IUIAutomationElement parent, string name) => parent.FindFirst(TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(NameProp, name))
            ?? throw new InvalidOperationException($"{t}: item {name} not found");
        void Act(string label, Action a)
        {
            var before = log.Count;
            long t0 = sw.ElapsedMilliseconds;
            string err = "";
            try { a(); } catch (Exception e) { err = $" FAILED {e.GetType().Name} 0x{e.HResult:X8} {e.Message.Split('\n')[0]}"; }
            Thread.Sleep(600);
            var evs = log.Skip(before).Where(e => e.Target == t && e.Kind is not ("focus" or "we:focus")).ToList();
            Console.WriteLine($"[{t}] {label}{err}: {(evs.Count == 0 ? "(no event)" : string.Join("; ", evs.Select(e => $"+{e.Ms - t0}ms {e.Short()}")))}");
        }
        Act("SetValue txtName=Alice", () => ((IUIAutomationValuePattern)Find("txtName").GetCurrentPattern(10002)).SetValue("Alice"));
        Act("Toggle chkAgree", () => ((IUIAutomationTogglePattern)Find("chkAgree").GetCurrentPattern(10015)).Toggle());
        Act("Expand cmbKind", () => ((IUIAutomationExpandCollapsePattern)Find("cmbKind").GetCurrentPattern(10005)).Expand());
        Act("Select cmbKind item B", () => ((IUIAutomationSelectionItemPattern)Child(Find("cmbKind"), "B").GetCurrentPattern(10010)).Select());
        Act("Collapse cmbKind", () => ((IUIAutomationExpandCollapsePattern)Find("cmbKind").GetCurrentPattern(10005)).Collapse());
        Act("Select lstItems item Two", () => ((IUIAutomationSelectionItemPattern)Child(Find("lstItems"), "Two").GetCurrentPattern(10010)).Select());
        Act("Select rbTwo", () => ((IUIAutomationSelectionItemPattern)Find("rbTwo").GetCurrentPattern(10010)).Select());
        Act("Invoke btnSave", () => ((IUIAutomationInvokePattern)Find("btnSave").GetCurrentPattern(10000)).Invoke());
        Console.WriteLine($"[{t}] status: {Find("status").CurrentName}");
        // The dialog: Invoke the button (WPF returns at once; WinForms' Invoke may wait until the modal closes, so on a thread)
        var dlgThread = new Thread(() => { try { ((IUIAutomationInvokePattern)Find("btnDialog").GetCurrentPattern(10000)).Invoke(); } catch { } }) { IsBackground = true };
        Act("Invoke btnDialog (on a thread)", () => dlgThread.Start());
        IntPtr dlg = IntPtr.Zero;
        for (int i = 0; i < 30 && dlg == IntPtr.Zero; i++) { dlg = W.TopLevel(procs.First(p => targets[p.Id] == t).Id).FirstOrDefault(h => W.Text(h) == "Confirm"); if (dlg == IntPtr.Zero) Thread.Sleep(100); }
        if (dlg == IntPtr.Zero) Console.WriteLine($"[{t}] dialog not found");
        else try
        {
            var ok = uia.ElementFromHandle(dlg).FindFirst(TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(NameProp, "OK"));
            Act("Invoke dialog OK (on a thread)", () => new Thread(() => { try { ((IUIAutomationInvokePattern)ok.GetCurrentPattern(10000)).Invoke(); } catch { } }) { IsBackground = true }.Start());
        }
        catch (COMException e) { Console.WriteLine($"[{t}] dialog: {e.Message}"); }
        Thread.Sleep(400);
        Console.WriteLine($"[{t}] status: {Find("status").CurrentName}");
    }
    catch (COMException e) { Console.WriteLine($"[{t}] stopped: {e.Message}"); }
}
else
{
    Console.WriteLine($"operate the two windows by hand for {seconds}s (mouse and keyboard; any order). Suggested: type a name, tick Agree, pick kind B, pick item Two, pick radio Two, Save, Dialog -> OK, Dialog -> Cancel");
    long until = sw.ElapsedMilliseconds + seconds * 1000L;
    int shown = 0;
    while (sw.ElapsedMilliseconds < until && procs.Any(p => !p.HasExited))
    {
        Thread.Sleep(200);
        if (sw.ElapsedMilliseconds / 15000 != (sw.ElapsedMilliseconds - 200) / 15000) Console.WriteLine("  -- " + winEvents.Stats());
        var all = log.ToArray();
        for (; shown < all.Length; shown++) Console.WriteLine($"  {all[shown].Ms,7}ms [{all[shown].Target}] {all[shown].Short()}");
    }
}

Console.WriteLine(winEvents.Stats());
uia.RemoveAllEventHandlers();
var events = log.ToArray();
var outFile = Path.Combine(Environment.CurrentDirectory, $"events-{mode}.txt");
File.WriteAllLines(outFile, events.Select(e => $"{e.Ms}\t{e.Target}\t{e.Kind}\t{e.Aid}\t{e.Ctrl}\t{e.Name}\t{e.Value}\t{e.Owner}"));
Console.WriteLine($"events: {events.Length} ({string.Join(", ", events.GroupBy(e => e.Kind).Select(g => $"{g.Key} {g.Count()}"))}) -> {outFile}");
foreach (var t in new[] { "wpf", "forms" })
{
    Console.WriteLine($"draft [{t}]:");
    foreach (var line in Draft.Steps(events.Where(e => e.Target == t).ToList())) Console.WriteLine("  " + line);
}
foreach (var p in procs) { try { if (!p.HasExited) p.Kill(); } catch { } }

/// <summary>One event: Owner = nearest ancestor with an AutomationId (for list / combo items without one).</summary>
record Ev(long Ms, string Target, string Kind, string Aid, string Ctrl, string Name, string Value, string Owner)
{
    public string Short() => $"{Kind} {(Aid.Length > 0 ? Aid : $"'{Name}'")}{(Owner.Length > 0 && Owner != Aid ? $" in {Owner}" : "")}{(Value.Length > 0 ? $" = {Value}" : "")} ({Ctrl})";
}

static class Draft
{
    /// <summary>
    /// Events → steps: Invoked on a button = click; Value changes of one element in a row = one type with the last value;
    /// ToggleState change = click (check box); an item selected in a list / combo = select { owner: item }; a radio button
    /// that became selected = click; a window opened = a comment (dialog). Expand / collapse and focus are dropped.
    /// </summary>
    public static List<string> Steps(List<Ev> evs)
    {
        evs = evs.OrderBy(e => e.Ms).ToList();   // the UIA and WinEvents channels arrive in their own order
        // combo boxes (either channel): their items' selection is not a step of its own (hovering the open list selects too)
        var combos = evs.Where(e => e.Ctrl is "ComboBox" or "role 46" && e.Aid.Length > 0).Select(e => e.Aid).ToHashSet();
        var steps = new List<string>();
        bool inDialog = false;
        long dialogAt = -1000;
        string? typing = null, typed = null, pressed = null, focusedInDialog = null, comboAid = null, comboValue = null;
        var lastInvoked = new Dictionary<string, long>();
        var lastCheck = new Dictionary<string, bool>();
        void Add(string s) { if (steps.Count == 0 || steps[^1] != s) steps.Add(s); }
        void Flush()
        {
            if (typing is not null) Add($"do: {{ type: {{ {typing}: \"{typed}\" }} }}");
            if (comboAid is not null && comboValue is not null) Add($"do: {{ select: {{ {comboAid}: \"{comboValue}\" }} }}");
            typing = null; comboAid = null; comboValue = null;
        }
        foreach (var e in evs)
        {
            string key = e.Aid.Length > 0 ? e.Aid : e.Owner;
            // combo: remember the latest item (selected item, or the combo's own value), emit when it closes or another step comes
            if (combos.Contains(key) && e.Kind is "selected" or "we:selection" or "value" or "we:value" or "isSelected" or "expand")
            {
                if (comboAid != key) Flush();
                comboAid = key;
                if (e.Kind is "selected" or "we:selection" && e.Ctrl is "ListItem" or "role 34") comboValue = e.Name;
                if (e.Kind is "value" or "we:value" && e.Value.Length > 0) comboValue = e.Value;
                if (e.Kind == "expand" && e.Value == "0") Flush();
                continue;
            }
            // typing: one Value change per keystroke (both channels) -> one type step with the last value
            if (e.Kind is "value" or "we:value" && e.Aid.Length > 0) { if (typing != e.Aid) Flush(); typing = e.Aid; typed = e.Value; continue; }
            // seen by hand (spike B): WPF raised Invoked 1-3 times for one press of a button that opens a dialog
            if (e.Kind == "invoked") { var k = e.Aid + "|" + e.Name; bool dup = lastInvoked.TryGetValue(k, out var t0) && e.Ms - t0 < 300; lastInvoked[k] = e.Ms; if (dup) continue; }
            if (e.Kind == "we:dialogStart") { inDialog = true; pressed = null; focusedInDialog = null; dialogAt = e.Ms; }
            if (inDialog)
            {
                // a dialog (Win32 #32770) button: STATE_SYSTEM_PRESSED (0x8) by mouse or Space; Enter shows no press, so keep the focused one
                if (e.Kind == "we:state" && e.Ctrl == "role 43" && HasBit(e.Value, 0x8)) { pressed = e.Name; continue; }
                if (e.Kind == "we:focus" && e.Ctrl == "role 43" && e.Name.Length > 0) { focusedInDialog = e.Name; continue; }
            }
            string? s = e.Kind switch
            {
                "invoked" when e.Ctrl == "Button" => $"do: {{ click: {(e.Aid.Length > 0 ? e.Aid : $"'{e.Name}'")} }}{(e.Aid.Length == 0 ? $"   # no AutomationId (in {e.Owner})" : "")}",
                // WinForms: Button.OnClick raises a name change for accessibility; seen for mouse, Space, Enter and UIA Invoke
                "we:name" when e.Ctrl == "role 43" && e.Aid.Length > 0 && !inDialog => $"do: {{ click: {e.Aid} }}   # button (name change)",
                "toggle" when e.Value.Length > 0 => $"do: {{ click: {e.Aid} }}   # toggle -> {e.Value}",
                "selected" when e.Ctrl is "ListItem" or "DataItem" => $"do: {{ select: {{ {e.Owner}: \"{e.Name}\" }} }}",
                "isSelected" when e.Ctrl == "RadioButton" && e.Value == "True" => $"do: {{ click: {e.Aid} }}   # radio",
                "selected" when e.Ctrl == "RadioButton" => $"do: {{ click: {e.Aid} }}   # radio (selected event)",
                // WinForms (WinEvents): check box whose CHECKED bit changed (the transient PRESSED state of a mouse press is skipped),
                // radio became checked (role 45, STATE_SYSTEM_CHECKED 0x10), an item selected in a list (role 34)
                "we:state" when e.Ctrl == "role 44" && !HasBit(e.Value, 0x8) && CheckChanged(lastCheck, e) => $"do: {{ click: {e.Aid} }}   # check box -> {(Checked(e.Value) ? "checked" : "unchecked")}",
                "we:state" when e.Ctrl == "role 45" && !HasBit(e.Value, 0x8) && Checked(e.Value) => $"do: {{ click: {e.Aid} }}   # radio",
                "we:selection" when e.Ctrl == "role 34" => $"do: {{ select: {{ {e.Owner}: \"{e.Name}\" }} }}",
                "we:dialogStart" => $"# dialog opened: '{e.Name}'",
                "we:dialogEnd" => pressed is not null ? $"# dialog closed with '{pressed}'"
                    : focusedInDialog is not null ? $"# dialog closed (focused button '{focusedInDialog}': Enter, or Esc / the close box)" : "# dialog closed (button unknown)",
                "opened" => $"# window opened: '{e.Name}' ({e.Ctrl})",
                "closed" => "# window closed",
                _ => null,
            };
            if (e.Kind == "we:dialogEnd") inDialog = false;
            if (s is null) continue;
            Flush();
            // the click that opened a dialog can arrive a few ms after the dialog start: keep the click first
            if (s.StartsWith("do: { click:") && steps.Count > 0 && steps[^1].StartsWith("# dialog opened") && e.Ms - dialogAt < 200) { steps.Insert(steps.Count - 1, s); continue; }
            Add(s);
        }
        Flush();
        return steps;
    }

    static bool CheckChanged(Dictionary<string, bool> last, Ev e)
    {
        bool now = Checked(e.Value);
        bool changed = !last.TryGetValue(e.Aid, out var before) || before != now;
        last[e.Aid] = now;
        return changed;
    }

    static bool Checked(string v) => HasBit(v, 0x10);
    static bool HasBit(string v, int bit) => v.StartsWith("state=0x") && (Convert.ToInt32(v[8..], 16) & bit) != 0;
}

[ComVisible(true)]
sealed class Handler(CUIAutomation8 uia, IUIAutomationTreeWalker walker, Dictionary<int, string> targets, ConcurrentQueue<Ev> log, Stopwatch sw)
    : IUIAutomationEventHandler, IUIAutomationPropertyChangedEventHandler, IUIAutomationFocusChangedEventHandler
{
    static readonly Dictionary<int, string> Ctrls = new() { [50000] = "Button", [50002] = "CheckBox", [50003] = "ComboBox", [50004] = "Edit", [50007] = "ListItem", [50008] = "List", [50013] = "RadioButton", [50020] = "Text", [50029] = "DataItem", [50032] = "Window", [50033] = "Pane", [50011] = "MenuItem", [50009] = "Menu" };

    public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) =>
        Add(sender, eventId switch { 20009 => "invoked", 20012 => "selected", 20016 => "opened", 20017 => "closed", 20003 => "menuOpened", _ => eventId.ToString() }, "");

    public void HandlePropertyChangedEvent(IUIAutomationElement sender, int propertyId, object newValue) =>
        Add(sender, propertyId switch { 30045 => "value", 30086 => "toggle", 30079 => "isSelected", 30070 => "expand", _ => propertyId.ToString() }, Convert.ToString(newValue) ?? "");

    public void HandleFocusChangedEvent(IUIAutomationElement sender) => Add(sender, "focus", "");

    void Add(IUIAutomationElement e, string kind, string value)
    {
        try
        {
            int pid = e.CurrentProcessId;
            if (!targets.TryGetValue(pid, out var target)) return;
            string aid = e.CurrentAutomationId ?? "";
            string owner = aid;
            if (owner.Length == 0 || owner.All(char.IsDigit))
            {
                var p = e;
                owner = "";
                for (int i = 0; i < 5 && (owner.Length == 0 || owner.All(char.IsDigit)); i++) { p = walker.GetParentElement(p); if (p is null) break; owner = p.CurrentAutomationId ?? ""; }
            }
            log.Enqueue(new Ev(sw.ElapsedMilliseconds, target, kind, aid, Ctrls.GetValueOrDefault(e.CurrentControlType, e.CurrentControlType.ToString()), e.CurrentName ?? "", value, owner));
        }
        catch (COMException) { }
    }
}

static class W
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    public static int Pid(IntPtr h) { GetWindowThreadProcessId(h, out var pid); return (int)pid; }
    public static List<IntPtr> TopLevel(int pid) { var l = new List<IntPtr>(); EnumWindows((h, _) => { if (Pid(h) == pid && IsWindowVisible(h)) l.Add(h); return true; }, IntPtr.Zero); return l; }
    public static string Text(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }
}

/// <summary>
/// WinEvents (SetWinEventHook, WINEVENT_OUTOFCONTEXT): state / value / selection / invoked / dialog start-end / name change
/// from the target processes. The hook thread only queues; a worker resolves the control (AutomationId via UIA from the
/// window handle, the child item's name via IAccessible).
/// </summary>
sealed class WinEvents(CUIAutomation8 uia, Dictionary<int, string> targets, ConcurrentQueue<Ev> log, Stopwatch sw)
{
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromEvent(IntPtr hwnd, int id, int child, [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible acc, out object varChild);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w; public IntPtr l; public uint t; public int x, y; }
    readonly BlockingCollection<(long Ms, uint Ev, IntPtr Hwnd, int Obj, int Child, int Pid)> _raw = new();
    readonly ConcurrentDictionary<string, int> _rawCount = new();
    int _resolved; long _busySince = -1;
    /// <summary>Raw events per target, resolved count, still queued, and how long the resolver has been on one event.</summary>
    public string Stats() => $"winevents raw: {string.Join(", ", _rawCount.Select(kv => $"{kv.Key} {kv.Value}"))}; resolved {_resolved}; queued {_raw.Count}" +
        (Interlocked.Read(ref _busySince) is var b && b >= 0 ? $"; resolver busy for {sw.ElapsedMilliseconds - b}ms" : "");
    WinEventProc? _proc;

    static string Kind(uint e) => e switch { 0x800A => "we:state", 0x800E => "we:value", 0x8006 => "we:selection", 0x8013 => "we:invoked", 0x0010 => "we:dialogStart", 0x0011 => "we:dialogEnd", 0x800C => "we:name", 0x8005 => "we:focus", _ => $"we:{e:X}" };

    public void Start()
    {
        var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            _proc = (h, e, hwnd, obj, child, thread, time) =>
            {
                if (W.Pid(hwnd) is var pid && targets.ContainsKey(pid) && obj is 0 or -4 /* OBJID_WINDOW / OBJID_CLIENT */)
                { _raw.Add((sw.ElapsedMilliseconds, e, hwnd, obj, child, pid)); _rawCount.AddOrUpdate(targets[pid], 1, (_, n) => n + 1); }
            };
            foreach (var pid in targets.Keys)
            {
                SetWinEventHook(0x0010, 0x0011, IntPtr.Zero, _proc, (uint)pid, 0, 0);       // dialog start / end
                SetWinEventHook(0x8005, 0x8013, IntPtr.Zero, _proc, (uint)pid, 0, 0);       // focus .. invoked
            }
            ready.Set();
            while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
        }) { IsBackground = true, Name = "winevents" }.Start();
        ready.Wait();
        new Thread(() =>
        {
            foreach (var r in _raw.GetConsumingEnumerable())
            {
                if (Kind(r.Ev) is "we:7" or "we:8" or "we:9" or "we:B" or "we:D" or "we:F" or "we:10" or "we:11" or "we:12") continue; // reorder/show/hide etc.
                string aid = "", name = "", role = "", value = "", owner = "";
                Interlocked.Exchange(ref _busySince, sw.ElapsedMilliseconds);
                try
                {
                    var el = uia.ElementFromHandle(r.Hwnd);
                    owner = aid = el.CurrentAutomationId ?? "";
                    for (int i = 0; i < 5 && (owner.Length == 0 || owner.All(char.IsDigit)); i++) { el = uia.ControlViewWalker.GetParentElement(el); if (el is null) break; owner = el.CurrentAutomationId ?? ""; }
                }
                catch (COMException) { }
                try
                {
                    if (AccessibleObjectFromEvent(r.Hwnd, r.Obj, r.Child, out var acc, out var vc) == 0)
                    {
                        name = acc.get_accName(vc) ?? "";
                        role = Convert.ToString(acc.get_accRole(vc)) ?? "";
                        if (r.Ev == 0x800E) value = acc.get_accValue(vc) ?? "";
                        if (r.Ev == 0x800A) value = $"state=0x{Convert.ToInt32(acc.get_accState(vc)):X}";
                    }
                }
                catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException) { }
                var took = sw.ElapsedMilliseconds - Interlocked.Exchange(ref _busySince, -1);
                if (took > 1000) Console.WriteLine($"  (slow resolve: {took}ms for {Kind(r.Ev)})");
                Interlocked.Increment(ref _resolved);
                log.Enqueue(new Ev(r.Ms, targets[r.Pid], Kind(r.Ev), r.Child == 0 ? aid : "", "role " + role, name, value, owner));
            }
        }) { IsBackground = true, Name = "winevents-resolve" }.Start();
    }
}
