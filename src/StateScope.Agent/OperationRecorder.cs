using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// 人の操作を聞くだけで記録する(1.48A、observe --draft、spec 06 §6.8。試作 S-12 の記録の部分を製品にしたもの)。
/// 端末 1 つの対象プロセス 1 つにつき 1 つ。入力は作らず、マウス・キーボードのフックは使わない。
/// - UIA: 対象のプロセスの表示中の最上位の窓ごとに、Invoked / ElementSelected / 値・トグル・選択・開閉のプロパティの変化を登録する
///   (0.3 秒ごとに新しい窓・ダイアログを足す。デスクトップ全体には登録しない: S-12 でほかの窓が応えず戻らなかった)。
/// - WinEvents: 対象のプロセス ID に限ったフック(WINEVENT_OUTOFCONTEXT)。WinForms は UIA のイベントが乏しいため。
/// - 要素の解決はこの端末の 1 本のスレッドで行う(応えないプロセスがほかの端末を遅らせない)。
/// パスワード欄の値は filled / empty にする。
/// </summary>
sealed class OperationRecorder : IDisposable
{
    private const int InvokedEvent = 20009, ElementSelectedEvent = 20012;
    private const int ValueProp = 30045, ToggleStateProp = 30086, IsSelectedProp = 30079, ExpandStateProp = 30070;
    private const int AutomationIdProp = 30011, PasswordProp = 30019, NameProp = 30005, ControlTypeProp = 30003, PidProp = 30002;
    private const uint EventDialogStart = 0x0010, EventDialogEnd = 0x0011, EventFocus = 0x8005, EventSelection = 0x8006,
        EventState = 0x800A, EventName = 0x800C, EventValue = 0x800E;
    private const int MaxQueued = 2000;

    private readonly string _term;
    private readonly Action<OperationLine> _emit;
    private readonly CUIAutomation8 _uia = new();
    private readonly UiaHandler _handler;
    private readonly IUIAutomationCacheRequest _cache; // イベントの時点の属性(ボタンを押して画面が変わると、後で読んだときには要素が消えている)
    private readonly HashSet<IntPtr> _registered = new();
    private readonly BlockingCollection<RawEvent> _raw = new(new ConcurrentQueue<RawEvent>(), MaxQueued);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<IntPtr> _hooks = new();
    private WinEventProc? _proc;
    private uint _hookThreadId;
    private volatile bool _disposed;

    public int Pid { get; }

    private sealed record RawEvent(DateTimeOffset Time, uint Event, IntPtr Hwnd, int Obj, int Child);

    public OperationRecorder(string term, int pid, Action<OperationLine> emit)
    {
        _term = term;
        Pid = pid;
        _emit = emit;
        _handler = new UiaHandler(this);
        _cache = _uia.CreateCacheRequest();
        foreach (var p in new[] { AutomationIdProp, NameProp, ControlTypeProp, PidProp, PasswordProp }) _cache.AddProperty(p);
        try { ((IUIAutomation2)_uia).TransactionTimeout = 5000; ((IUIAutomation2)_uia).ConnectionTimeout = 5000; } catch { }
        // フォーカス(ボタンだけ送る): 押すと画面から消える WPF のボタンは、Invoked の送り主が窓になる。人が押すとき直前にフォーカスが移るので、それで補う
        try { _uia.AddFocusChangedEventHandler(_cache, _handler); } catch (COMException e) { AgentLog.Warn($"{term}: focus events not available: {e.Message}"); }
        new Thread(WatchWindows) { IsBackground = true, Name = $"ops:{term}:windows" }.Start();
        StartWinEvents();
        new Thread(Resolve) { IsBackground = true, Name = $"ops:{term}:resolve" }.Start();
        AgentLog.Info($"{term}: recording operations of process {pid} (listen only)");
    }

    // ---------------------------------------------------------------- UIA

    private void WatchWindows()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                foreach (var h in Win.TopLevel(Pid))
                {
                    if (_disposed || !_registered.Add(h)) continue;
                    var el = _uia.ElementFromHandle(h);
                    foreach (var id in new[] { InvokedEvent, ElementSelectedEvent })
                        _uia.AddAutomationEventHandler(id, el, TreeScope.TreeScope_Subtree, _cache, _handler);
                    _uia.AddPropertyChangedEventHandler(el, TreeScope.TreeScope_Subtree, _cache, _handler, new[] { ValueProp, ToggleStateProp, IsSelectedProp, ExpandStateProp });
                }
            }
            catch (Exception e) when (e is COMException or InvalidCastException)
            {
                // 窓が閉じた・応えない: 次の回にまた試す(登録できなかった窓は覚えない)
                _registered.RemoveWhere(h => !Win.IsWindow(h));
            }
            _stop.Token.WaitHandle.WaitOne(300);
        }
    }

    [ComVisible(true)]
    private sealed class UiaHandler(OperationRecorder owner) : IUIAutomationEventHandler, IUIAutomationPropertyChangedEventHandler, IUIAutomationFocusChangedEventHandler
    {
        public void HandleFocusChangedEvent(IUIAutomationElement sender) => owner.FromUia(sender, "focus", null);

        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) =>
            owner.FromUia(sender, eventId == InvokedEvent ? "invoked" : "selected", null);

        public void HandlePropertyChangedEvent(IUIAutomationElement sender, int propertyId, object newValue) =>
            owner.FromUia(sender, propertyId switch { ValueProp => "value", ToggleStateProp => "toggle", IsSelectedProp => "isSelected", _ => "expand" }, newValue);
    }

    private void FromUia(IUIAutomationElement e, string kind, object? value)
    {
        if (_disposed) return;
        try
        {
            // キャッシュの値(イベントの時点)。キャッシュが無ければ今の値
            int pid; string aid, name; int ctrl; bool password;
            try { pid = e.CachedProcessId; aid = e.CachedAutomationId ?? ""; name = e.CachedName ?? ""; ctrl = e.CachedControlType; password = e.GetCachedPropertyValue(PasswordProp) is true; }
            catch (COMException) { pid = e.CurrentProcessId; aid = e.CurrentAutomationId ?? ""; name = e.CurrentName ?? ""; ctrl = e.CurrentControlType; password = IsPassword(e); }
            if (pid != Pid) return;
            if (kind == "focus" && ctrl != 50000) return; // フォーカスはボタンだけ
            string text = value is null ? "" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            if (kind == "value" && password) text = text.Length > 0 ? "filled" : "empty";
            string owner;
            try { owner = Owner(e, aid); } catch (COMException) { owner = ""; } // 要素が消えていれば持ち主は分からない
            Emit(kind, aid, UiaAdapterNames.ControlType(ctrl), name, text, owner);
        }
        catch (Exception x) when (x is COMException or InvalidCastException) { }
    }

    private static bool IsPassword(IUIAutomationElement e)
    {
        try { return e.GetCurrentPropertyValue(PasswordProp) is true; } catch (COMException) { return false; }
    }

    /// <summary>AutomationId が無いか数字だけなら、親へたどった最初の AutomationId(一覧・コンボの項目、ダイアログのボタン)。</summary>
    private string Owner(IUIAutomationElement e, string aid)
    {
        if (aid.Length > 0 && !aid.All(char.IsDigit)) return aid;
        var walker = _uia.ControlViewWalker;
        var p = e;
        for (int i = 0; i < 5; i++)
        {
            p = walker.GetParentElement(p);
            if (p is null) break;
            var id = p.CurrentAutomationId ?? "";
            if (id.Length > 0 && !id.All(char.IsDigit)) return id;
        }
        return "";
    }

    // ---------------------------------------------------------------- WinEvents

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    private void StartWinEvents()
    {
        var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            _hookThreadId = GetCurrentThreadId();
            _proc = (h, e, hwnd, obj, child, thread, time) =>
            {
                if (obj is 0 or -4 && !_raw.IsAddingCompleted) // OBJID_WINDOW / OBJID_CLIENT
                {
                    if (!_raw.TryAdd(new RawEvent(DateTimeOffset.Now, e, hwnd, obj, child))) { _raw.TryTake(out _); _raw.TryAdd(new RawEvent(DateTimeOffset.Now, e, hwnd, obj, child)); }
                }
            };
            _hooks.Add(SetWinEventHook(EventDialogStart, EventDialogEnd, IntPtr.Zero, _proc, (uint)Pid, 0, 0));
            _hooks.Add(SetWinEventHook(EventFocus, EventValue, IntPtr.Zero, _proc, (uint)Pid, 0, 0));
            ready.Set();
            while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
            foreach (var h in _hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
        }) { IsBackground = true, Name = $"ops:{_term}:winevents" }.Start();
        ready.Wait(3000);
    }

    private void Resolve()
    {
        try
        {
            foreach (var r in _raw.GetConsumingEnumerable(_stop.Token))
            {
                string? kind = r.Event switch
                {
                    EventDialogStart => "we:dialogStart", EventDialogEnd => "we:dialogEnd", EventFocus => "we:focus", EventSelection => "we:selection",
                    EventState => "we:state", EventName => "we:name", EventValue => "we:value", _ => null,
                };
                if (kind is null) continue;
                string aid = "", owner = "", name = "", value = "";
                int role = 0;
                bool password = false;
                try
                {
                    var el = _uia.ElementFromHandle(r.Hwnd);
                    aid = el.CurrentAutomationId ?? "";
                    owner = Owner(el, aid);
                    password = r.Event == EventValue && IsPassword(el);
                }
                catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException) { }
                try
                {
                    if (AccessibleObjectFromEvent(r.Hwnd, r.Obj, r.Child, out var acc, out var vc) == 0)
                    {
                        name = acc.get_accName(vc) ?? "";
                        role = Convert.ToInt32(acc.get_accRole(vc));
                        if (r.Event == EventValue) value = acc.get_accValue(vc) ?? "";
                        if (r.Event == EventState) value = $"state=0x{Convert.ToInt32(acc.get_accState(vc)):X}";
                    }
                }
                catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or FormatException) { }
                // 下書きの規則が使うものだけ送る: フォーカス・名前の変化は押しボタン(role 43)、状態は押しボタン・チェック・ラジオ
                if (kind is "we:focus" or "we:name" && role != 43) continue;
                if (kind == "we:state" && role is not (43 or 44 or 45)) continue;
                if (r.Event == EventValue && (password || role == 42 && (Win.Style(r.Hwnd) & 0x20) != 0)) value = value.Length > 0 ? "filled" : "empty"; // ES_PASSWORD
                Emit(kind, r.Child == 0 ? aid : "", $"role {role}", name, value, r.Child == 0 ? owner : aid.Length > 0 && !aid.All(char.IsDigit) ? aid : owner, r.Time);
            }
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { } // CompleteAdding の後
    }

    private void Emit(string kind, string aid, string ctrl, string name, string value, string owner, DateTimeOffset? time = null)
    {
        if (_disposed) return;
        try
        {
            _emit(new OperationLine { Terminal = _term, Time = time ?? DateTimeOffset.Now, Kind = kind, Element = aid, Control = ctrl, Name = name, Value = value, Owner = owner });
        }
        catch (Exception e) { AgentLog.Warn($"{_term}: operation not sent: {e.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _raw.CompleteAdding();
        if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        try { _uia.RemoveAllEventHandlers(); } catch (COMException) { }
        AgentLog.Info($"{_term}: stopped recording operations of process {Pid}");
    }

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromEvent(IntPtr hwnd, int id, int child, [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible acc, out object varChild);
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr h; public uint m; public IntPtr w; public IntPtr l; public uint t; public int x, y; }

    private static class Win
    {
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int index);

        public static List<IntPtr> TopLevel(int pid)
        {
            var l = new List<IntPtr>();
            EnumWindows((h, _) => { if (IsWindowVisible(h) && GetWindowThreadProcessId(h, out var p) != 0 && p == pid) l.Add(h); return true; }, IntPtr.Zero);
            return l;
        }

        public static int Style(IntPtr h) => GetWindowLong(h, -16); // GWL_STYLE
    }
}

/// <summary>UIA のコントロールの種類の ID → 名前(操作の記録で使う分)。</summary>
static class UiaAdapterNames
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [50000] = "Button", [50002] = "CheckBox", [50003] = "ComboBox", [50004] = "Edit", [50005] = "Hyperlink", [50007] = "ListItem", [50008] = "List",
        [50009] = "Menu", [50011] = "MenuItem", [50013] = "RadioButton", [50018] = "Tab", [50019] = "TabItem", [50020] = "Text", [50023] = "Tree",
        [50024] = "TreeItem", [50028] = "DataGrid", [50029] = "DataItem", [50032] = "Window", [50033] = "Pane",
    };

    public static string ControlType(int id) => Names.TryGetValue(id, out var n) ? n : id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
