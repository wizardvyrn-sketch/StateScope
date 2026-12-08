// S-9 probe: launches the S-9 target and lists, for every element of its UIA tree, the control type, AutomationId, Name,
// the patterns it supports and their main values. Then tries the pattern calls an extension would need (expand a
// combo box / menu / date picker and see which windows open, realize an item of a virtualized list, set a range value,
// select a grid cell) and prints what happened. Throwaway; same raw UIA3 COM interop as the agent.
// Usage: S9Probe <target exe> [tree|try]
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;

static class P
{
    static readonly CUIAutomation8 U = new();
    const int AidProp = 30011, NameProp = 30005, TypeProp = 30003, ClassProp = 30012, OffProp = 30022, EnabledProp = 30010, HwndProp = 30020;

    static readonly (int Id, string Name)[] Patterns =
    {
        (10000, "Invoke"), (10001, "Selection"), (10002, "Value"), (10003, "RangeValue"), (10004, "Scroll"), (10005, "ExpandCollapse"),
        (10006, "Grid"), (10007, "GridItem"), (10008, "MultipleView"), (10009, "Window"), (10010, "SelectionItem"), (10011, "Dock"),
        (10012, "Table"), (10013, "TableItem"), (10014, "Text"), (10015, "Toggle"), (10016, "Transform"), (10017, "ScrollItem"),
        (10018, "LegacyIAccessible"), (10019, "ItemContainer"), (10020, "VirtualizedItem"), (10021, "SynchronizedInput"),
    };

    static int Main(string[] args)
    {
        var p = Process.Start(new ProcessStartInfo(args[0]) { UseShellExecute = false })!;
        try
        {
            IntPtr main = IntPtr.Zero;
            for (int i = 0; i < 100 && main == IntPtr.Zero; i++) { Thread.Sleep(100); p.Refresh(); main = p.MainWindowHandle; }
            Thread.Sleep(1500);
            var root = U.ElementFromHandle(main);
            string mode = args.Length > 1 ? args[1] : "tree";
            if (mode == "tree") Dump(root, 0);
            else if (mode == "styles") Styles(root, p.Id);
            else Try(root, p.Id);
            return 0;
        }
        finally { try { p.Kill(); } catch { } }
    }

    static void Dump(IUIAutomationElement e, int depth)
    {
        var w = U.ControlViewWalker;
        var sb = new StringBuilder(new string(' ', depth * 2));
        sb.Append(TypeName((int)e.GetCurrentPropertyValue(TypeProp)));
        if (e.GetCurrentPropertyValue(AidProp) is string aid && aid.Length > 0) sb.Append($" #{aid}");
        if (e.GetCurrentPropertyValue(NameProp) is string n && n.Length > 0) sb.Append($" \"{Short(n)}\"");
        sb.Append($" [{e.GetCurrentPropertyValue(ClassProp)}]");
        if ((bool)e.GetCurrentPropertyValue(OffProp)) sb.Append(" offscreen");
        if (!(bool)e.GetCurrentPropertyValue(EnabledProp)) sb.Append(" disabled");
        var pats = new List<string>();
        foreach (var (id, name) in Patterns)
        {
            object? o;
            try { o = e.GetCurrentPattern(id); } catch { o = null; }
            if (o is null) continue;
            pats.Add(name + Detail(name, o));
        }
        if (pats.Count > 0) sb.Append("  {" + string.Join(", ", pats) + "}");
        Console.WriteLine(sb);
        for (var c = w.GetFirstChildElement(e); c is not null; c = w.GetNextSiblingElement(c)) Dump(c, depth + 1);
    }

    static string Detail(string name, object o)
    {
        try
        {
            return name switch
            {
                "Value" => $"=\"{Short(((IUIAutomationValuePattern)o).CurrentValue)}\"{(((IUIAutomationValuePattern)o).CurrentIsReadOnly != 0 ? " ro" : "")}",
                "Toggle" => $"={((IUIAutomationTogglePattern)o).CurrentToggleState}",
                "RangeValue" => $"={((IUIAutomationRangeValuePattern)o).CurrentValue} ({((IUIAutomationRangeValuePattern)o).CurrentMinimum}..{((IUIAutomationRangeValuePattern)o).CurrentMaximum})",
                "ExpandCollapse" => $"={((IUIAutomationExpandCollapsePattern)o).CurrentExpandCollapseState}",
                "SelectionItem" => ((IUIAutomationSelectionItemPattern)o).CurrentIsSelected != 0 ? "=selected" : "",
                "Selection" => $"(multi={((IUIAutomationSelectionPattern)o).CurrentCanSelectMultiple})",
                "Grid" => $"({((IUIAutomationGridPattern)o).CurrentRowCount}x{((IUIAutomationGridPattern)o).CurrentColumnCount})",
                "GridItem" => $"(r{((IUIAutomationGridItemPattern)o).CurrentRow}c{((IUIAutomationGridItemPattern)o).CurrentColumn})",
                "Scroll" => $"(v={((IUIAutomationScrollPattern)o).CurrentVerticalScrollPercent:0})",
                "LegacyIAccessible" => $"(\"{Short(((IUIAutomationLegacyIAccessiblePattern)o).CurrentDefaultAction)}\")",
                _ => "",
            };
        }
        catch (Exception ex) { return $"(err {ex.GetType().Name})"; }
    }

    static string Short(string? s) => s is null ? "" : (s.Replace("\r", "").Replace("\n", "|") is var t && t.Length > 40 ? t[..40] + "…" : t);

    static string TypeName(int id) => id switch
    {
        50000 => "Button", 50001 => "Calendar", 50002 => "CheckBox", 50003 => "ComboBox", 50004 => "Edit", 50005 => "Hyperlink", 50006 => "Image",
        50007 => "ListItem", 50008 => "List", 50009 => "Menu", 50010 => "MenuBar", 50011 => "MenuItem", 50012 => "ProgressBar", 50013 => "RadioButton",
        50014 => "ScrollBar", 50015 => "Slider", 50016 => "Spinner", 50017 => "StatusBar", 50018 => "Tab", 50019 => "TabItem", 50020 => "Text",
        50021 => "ToolBar", 50022 => "ToolTip", 50023 => "Tree", 50024 => "TreeItem", 50025 => "Custom", 50026 => "Group", 50027 => "Thumb",
        50028 => "DataGrid", 50029 => "DataItem", 50030 => "Document", 50031 => "SplitButton", 50032 => "Window", 50033 => "Pane", 50034 => "Header",
        50035 => "HeaderItem", 50036 => "Table", 50037 => "TitleBar", 50038 => "Separator", _ => id.ToString(),
    };

    // ---- try: the pattern calls extensions would rely on
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    static string Windows(int pid)
    {
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var wp);
            if (wp == pid && IsWindowVisible(h))
            {
                var c = new StringBuilder(256); GetClassName(h, c, 256);
                var t = new StringBuilder(256); GetWindowText(h, t, 256);
                list.Add($"'{t}' {c}{(GetWindow(h, 4) != IntPtr.Zero ? " owned" : "")}");
            }
            return true;
        }, IntPtr.Zero);
        return string.Join(" | ", list);
    }

    static IUIAutomationElement? Find(IUIAutomationElement root, string aid) =>
        root.FindFirst(TreeScope.TreeScope_Descendants, U.CreatePropertyCondition(AidProp, aid));

    static void Step(string what, Func<string> f)
    {
        string r;
        try { r = f(); } catch (Exception e) { r = $"ERROR {e.GetType().Name}: {e.Message}"; }
        Console.WriteLine($"- {what}: {r}");
    }

    static void Try(IUIAutomationElement root, int pid)
    {
        Console.WriteLine($"windows at start: {Windows(pid)}");
        string Log() => (Find(root, "log")?.GetCurrentPropertyValue(NameProp) as string) ?? "?";

        // combo box: expand opens a Popup window?
        Step("cmb expand -> windows", () => { ((IUIAutomationExpandCollapsePattern)Find(root, "cmb")!.GetCurrentPattern(10005)).Expand(); Thread.Sleep(400); return Windows(pid); });
        Step("cmb items after expand", () => Count(Find(root, "cmb")!, 50007));
        Step("cmb collapse -> windows", () => { ((IUIAutomationExpandCollapsePattern)Find(root, "cmb")!.GetCurrentPattern(10005)).Collapse(); Thread.Sleep(400); return Windows(pid); });
        Step("cmb items while collapsed (never expanded combo would have 0?)", () => Count(Find(root, "cmb")!, 50007));
        Step("cmbObj item names", () => Names(Find(root, "cmbObj")!, expand: true));
        Step("lstObj item names (no DisplayMemberPath)", () => Names(Find(root, "lstObj")!, expand: false));
        Step("lstTpl item names (DataTemplate)", () => Names(Find(root, "lstTpl")!, expand: false));
        Step("lv item names (GridView)", () => Names(Find(root, "lv")!, expand: false));
        Step("grid item names (DataGrid rows)", () => Names(Find(root, "grid")!, expand: false));

        // menu: expand File, then the sub items
        Step("menuFile expand -> windows", () => { ((IUIAutomationExpandCollapsePattern)Find(root, "menuFile")!.GetCurrentPattern(10005)).Expand(); Thread.Sleep(400); return Windows(pid); });
        Step("menuOpen found under main window", () => Find(root, "menuOpen") is null ? "no" : "yes");
        Step("menuOpen invoke -> log", () => { var m = Find(root, "menuOpen"); if (m is null) return "not found"; ((IUIAutomationInvokePattern)m.GetCurrentPattern(10000)).Invoke(); Thread.Sleep(300); return Log() + " / windows: " + Windows(pid); });

        // context menu: is there any pattern to open it?
        Step("ctxBox patterns", () => string.Join(",", Patterns.Where(x => Find(root, "ctxBox")!.GetCurrentPattern(x.Id) is not null).Select(x => x.Name)));

        // virtualized list: item 0500 before / after realize
        Step("lstVirt Item 0500 by FindFirst", () => Find2(root, "lstVirt", "Item 0500") is null ? "not in tree" : "in tree");
        Step("lstVirt realize Item 0500 via ItemContainer", () =>
        {
            var lst = Find(root, "lstVirt")!;
            var ic = (IUIAutomationItemContainerPattern)lst.GetCurrentPattern(10019);
            var item = ic.FindItemByProperty(null!, NameProp, "Item 0500");
            if (item is null) return "not found";
            ((IUIAutomationVirtualizedItemPattern)item.GetCurrentPattern(10020)).Realize();
            ((IUIAutomationSelectionItemPattern)item.GetCurrentPattern(10010)).Select();
            Thread.Sleep(300);
            return Log();
        });

        // slider: RangeValue
        Step("sld SetValue 42", () => { ((IUIAutomationRangeValuePattern)Find(root, "sld")!.GetCurrentPattern(10003)).SetValue(42); Thread.Sleep(200); return Log(); });
        // date picker: Value pattern?
        Step("dp patterns", () => string.Join(",", Patterns.Where(x => Find(root, "dp")!.GetCurrentPattern(x.Id) is not null).Select(x => x.Name)));
        Step("dp expand -> windows", () => { ((IUIAutomationExpandCollapsePattern)Find(root, "dp")!.GetCurrentPattern(10005)).Expand(); Thread.Sleep(400); var w = Windows(pid); ((IUIAutomationExpandCollapsePattern)Find(root, "dp")!.GetCurrentPattern(10005)).Collapse(); return w; });
        Step("dp textbox value set 2026/12/24", () =>
        {
            var dp = Find(root, "dp")!;
            var edit = dp.FindFirst(TreeScope.TreeScope_Descendants, U.CreatePropertyCondition(TypeProp, 50004));
            if (edit is null) return "no edit inside";
            ((IUIAutomationValuePattern)edit.GetCurrentPattern(10002)).SetValue("2026/12/24");
            Thread.Sleep(200);
            return Log() + $" (edit id '{edit.GetCurrentPropertyValue(AidProp)}')";
        });
        // calendar: select a day button by name
        Step("cal day '15' items", () =>
        {
            var cal = Find(root, "cal")!;
            var days = cal.FindAll(TreeScope.TreeScope_Descendants, U.CreatePropertyCondition(TypeProp, 50000));
            var names = new List<string>();
            for (int i = 0; i < Math.Min(days.Length, 8); i++) names.Add(days.GetElement(i).GetCurrentPropertyValue(NameProp) as string ?? "");
            return $"{days.Length} buttons, first: {string.Join(" / ", names)}";
        });
        // data grid: cell values via Grid pattern, edit a cell via Value
        Step("grid cell (1,1) value", () =>
        {
            var g = (IUIAutomationGridPattern)Find(root, "grid")!.GetCurrentPattern(10006);
            var cell = g.GetItem(1, 1);
            return $"type {TypeName((int)cell.GetCurrentPropertyValue(TypeProp))} name '{cell.GetCurrentPropertyValue(NameProp)}' value '{(cell.GetCurrentPattern(10002) as IUIAutomationValuePattern)?.CurrentValue}'";
        });
        Step("grid cell (1,1) SetValue 7", () =>
        {
            var g = (IUIAutomationGridPattern)Find(root, "grid")!.GetCurrentPattern(10006);
            var cell = g.GetItem(1, 1);
            ((IUIAutomationValuePattern)cell.GetCurrentPattern(10002)).SetValue("7");
            Thread.Sleep(300);
            var show = Find(root, "showRows")!; ((IUIAutomationInvokePattern)show.GetCurrentPattern(10000)).Invoke(); Thread.Sleep(200);
            return Log();
        });
        Step("grid cell (0,2) checkbox toggle", () =>
        {
            var g = (IUIAutomationGridPattern)Find(root, "grid")!.GetCurrentPattern(10006);
            var cell = g.GetItem(0, 2);
            var cb = cell.FindFirst(TreeScope.TreeScope_Descendants, U.CreatePropertyCondition(TypeProp, 50002));
            if (cb is null) return $"no checkbox in cell (cell patterns: {string.Join(",", Patterns.Where(x => cell.GetCurrentPattern(x.Id) is not null).Select(x => x.Name))})";
            ((IUIAutomationTogglePattern)cb.GetCurrentPattern(10015)).Toggle();
            Thread.Sleep(300);
            var show = Find(root, "showRows")!; ((IUIAutomationInvokePattern)show.GetCurrentPattern(10000)).Invoke(); Thread.Sleep(200);
            return Log();
        });
        // bound text box: does SetValue push the binding (LostFocus trigger)?
        Step("txtBound SetValue then show", () =>
        {
            ((IUIAutomationValuePattern)Find(root, "txtBound")!.GetCurrentPattern(10002)).SetValue("changed");
            Thread.Sleep(200);
            ((IUIAutomationInvokePattern)Find(root, "showBound")!.GetCurrentPattern(10000)).Invoke(); Thread.Sleep(200);
            return Log();
        });
        // popup: toggle opens a separate window?
        Step("popupToggle toggle -> windows", () => { ((IUIAutomationTogglePattern)Find(root, "popupToggle")!.GetCurrentPattern(10015)).Toggle(); Thread.Sleep(400); return Windows(pid) + $" / popupItem under main: {(Find(root, "popupItem") is null ? "no" : "yes")}"; });
        // expander / tab: hidden content
        Step("expChild before expand", () => Find(root, "expChild") is null ? "not in tree" : "in tree");
        Step("detailField before tab select", () => Find(root, "detailField") is null ? "not in tree" : "in tree");
        Step("rich value", () => (Find(root, "rich")!.GetCurrentPattern(10002) as IUIAutomationValuePattern)?.CurrentValue ?? "(no Value pattern)");
        Step("rich text pattern", () => (Find(root, "rich")!.GetCurrentPattern(10014) as IUIAutomationTextPattern)?.DocumentRange.GetText(100) ?? "(no Text pattern)");
        Step("tooltip on btnTip: HelpText / ToolTip", () => Find(root, "btnTip")!.GetCurrentPropertyValue(30013) as string ?? "");
        Step("img HelpText", () => Find(root, "img")?.GetCurrentPropertyValue(30013) as string ?? "(img not found)");
        Step("drawn in tree", () => Find(root, "drawn") is null ? "no" : "yes");
        Step("collapsed button in tree", () => Find(root, "btnCollapsed") is null ? "no" : "yes");
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);

    /// <summary>W-8: window styles of every visible top-level window of the target, after an action.</summary>
    static string WinStyles(int pid)
    {
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var wp);
            if (wp == pid && IsWindowVisible(h))
            {
                var c = new StringBuilder(256); GetClassName(h, c, 256);
                var t = new StringBuilder(256); GetWindowText(h, t, 256);
                long st = GetWindowLongPtr(h, -16).ToInt64(), ex = GetWindowLongPtr(h, -20).ToInt64();
                string cls = c.ToString(); int i = cls.IndexOf('['); if (i > 0) cls = cls[..i];
                list.Add($"'{t}' {cls}{(GetWindow(h, 4) != IntPtr.Zero ? " owned" : "")} style={st:X8} ex={ex:X8}" +
                    $" popup={((st & 0x80000000) != 0 ? 1 : 0)} caption={((st & 0x00C00000) == 0x00C00000 ? 1 : 0)} tool={((ex & 0x80) != 0 ? 1 : 0)} noactivate={((ex & 0x08000000) != 0 ? 1 : 0)} topmost={((ex & 0x8) != 0 ? 1 : 0)} layered={((ex & 0x80000) != 0 ? 1 : 0)}");
            }
            return true;
        }, IntPtr.Zero);
        return string.Join("\n    ", list);
    }

    static void Styles(IUIAutomationElement root, int pid)
    {
        void Show(string what) { Thread.Sleep(500); Console.WriteLine($"- {what}:\n    {WinStyles(pid)}"); }
        IUIAutomationExpandCollapsePattern Ec(string id) => (IUIAutomationExpandCollapsePattern)Find(root, id)!.GetCurrentPattern(10005);
        Show("start");
        Ec("cmb").Expand(); Show("combo open"); Ec("cmb").Collapse();
        Ec("menuFile").Expand(); Show("menu open"); Ec("menuFile").Collapse();
        Ec("dp").Expand(); Show("date picker open"); Ec("dp").Collapse();
        var tg = (IUIAutomationTogglePattern)Find(root, "popupToggle")!.GetCurrentPattern(10015); tg.Toggle(); Show("popup open"); tg.Toggle();
        ((IUIAutomationInvokePattern)Find(root, "openPlain")!.GetCurrentPattern(10000)).Invoke(); Show("plain owned window");
        ((IUIAutomationInvokePattern)Find(root, "openBorderless")!.GetCurrentPattern(10000)).Invoke(); Show("borderless owned window");
        // W-3: what the password box shows through the Text pattern
        ((IUIAutomationValuePattern)Find(root, "pwd")!.GetCurrentPattern(10002)).SetValue("secret");
        Thread.Sleep(200);
        var pwd = Find(root, "pwd")!;
        Console.WriteLine($"- pwd Value='{((IUIAutomationValuePattern)pwd.GetCurrentPattern(10002)).CurrentValue}' Text='{(pwd.GetCurrentPattern(10014) as IUIAutomationTextPattern)?.DocumentRange.GetText(100)}' IsPassword={pwd.GetCurrentPropertyValue(30019)}");
        // W-2: selection of a combo that was never opened, through the Selection pattern
        ((IUIAutomationValuePattern)Find(root, "txt")!.GetCurrentPattern(10002)).SetValue("x");
        var sel = (IUIAutomationSelectionPattern)Find(root, "cmbObj")!.GetCurrentPattern(10001);
        Console.WriteLine($"- cmbObj (never opened) selection count before: {sel.GetCurrentSelection().Length}");
        var pre = (IUIAutomationSelectionPattern)Find(root, "cmbPre")!.GetCurrentPattern(10001);
        var ps = pre.GetCurrentSelection();
        Console.WriteLine($"- cmbPre (selected by the app, never opened) selection: {ps.Length} {(ps.Length > 0 ? ps.GetElement(0).GetCurrentPropertyValue(NameProp) : "")}");
        var tabs = (IUIAutomationSelectionPattern)Find(root, "tabs")!.GetCurrentPattern(10001);
        var ts = tabs.GetCurrentSelection();
        Console.WriteLine($"- tabs selection: {ts.Length} {(ts.Length > 0 ? ts.GetElement(0).GetCurrentPropertyValue(NameProp) : "")}");
        var radioSel = Find(root, "radA")!.GetCurrentPropertyValue(30079);
        var radioToggleAvail = Find(root, "radA")!.GetCurrentPropertyValue(30041);
        var radioToggleState = Find(root, "radA")!.GetCurrentPropertyValue(30086);
        Console.WriteLine($"- radA IsSelected={radioSel} IsTogglePatternAvailable={radioToggleAvail} ToggleState={radioToggleState} ({radioToggleState?.GetType().Name})");
    }

    static IUIAutomationElement? Find2(IUIAutomationElement root, string aid, string name) =>
        Find(root, aid)?.FindFirst(TreeScope.TreeScope_Descendants, U.CreatePropertyCondition(NameProp, name));

    static string Count(IUIAutomationElement e, int type) => e.FindAll(TreeScope.TreeScope_Children, U.CreatePropertyCondition(TypeProp, type)).Length.ToString();

    static string Names(IUIAutomationElement e, bool expand)
    {
        if (expand && e.GetCurrentPattern(10005) is IUIAutomationExpandCollapsePattern ec) { ec.Expand(); Thread.Sleep(300); }
        var cond = U.CreateOrConditionFromArray(new[] { U.CreatePropertyCondition(TypeProp, 50007), U.CreatePropertyCondition(TypeProp, 50029) });
        var arr = e.FindAll(TreeScope.TreeScope_Children, cond);
        var l = new List<string>();
        for (int i = 0; i < arr.Length; i++) l.Add(arr.GetElement(i).GetCurrentPropertyValue(NameProp) as string ?? "");
        if (expand && e.GetCurrentPattern(10005) is IUIAutomationExpandCollapsePattern ec2) ec2.Collapse();
        return $"[{string.Join(", ", l)}]";
    }
}
