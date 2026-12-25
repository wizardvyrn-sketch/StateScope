// S-9 target: the standard WPF controls in one window, each with a Name (= AutomationId), and a "log" TextBlock
// that shows the last event, so a scenario can see whether an operation reached the control.
// Args: [--title <t>]
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        int i = Array.IndexOf(args, "--title");
        var app = new Application();
        app.Run(new MainWin(i >= 0 && i + 1 < args.Length ? args[i + 1] : "S9 Controls"));
    }
}

public sealed class Fruit
{
    public string Name { get; set; } = "";
    public int Qty { get; set; }
    public bool Done { get; set; }
    public override string ToString() => "Fruit:" + Name; // what UIA shows when no DisplayMemberPath / template text is used
}

/// <summary>Drawn by OnRender only: no AutomationPeer, so UIA does not see it (like a chart or a game canvas).</summary>
sealed class Drawn : FrameworkElement
{
    public int Clicks;
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.LightYellow, new Pen(Brushes.Gray, 1), new Rect(0, 0, ActualWidth, ActualHeight));
        var ft = new FormattedText($"drawn {Clicks}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Black, 1.0);
        dc.DrawText(ft, new Point(4, 4));
    }
    protected override void OnMouseDown(MouseButtonEventArgs e) { Clicks++; InvalidateVisual(); }
}

sealed class MainWin : Window
{
    readonly TextBlock _log = new() { Name = "log", Text = "ready", FontWeight = FontWeights.Bold };
    readonly ObservableCollection<Fruit> _rows = new(new[] { "Apple", "Banana", "Cherry" }.Select((n, i) => new Fruit { Name = n, Qty = i + 1 }));
    int _added;

    void Log(string s) => _log.Text = s;

    public MainWin(string title)
    {
        Title = title; Width = 1280; Height = 860; Left = 0; Top = 0; WindowStartupLocation = WindowStartupLocation.Manual; ShowActivated = false;
        var root = new DockPanel();

        // menu + toolbar
        var menu = new Menu { Name = "menu" };
        var file = new MenuItem { Name = "menuFile", Header = "_File" };
        var open = new MenuItem { Name = "menuOpen", Header = "Open" }; open.Click += (_, _) => Log("menuOpen");
        var opt = new MenuItem { Name = "menuCheck", Header = "Option", IsCheckable = true }; opt.Click += (_, _) => Log($"menuCheck={opt.IsChecked}");
        file.Items.Add(open); file.Items.Add(opt); menu.Items.Add(file);
        var top = new MenuItem { Name = "menuHelp", Header = "Help" }; top.Click += (_, _) => Log("menuHelp"); menu.Items.Add(top);
        DockPanel.SetDock(menu, Dock.Top); root.Children.Add(menu);
        var tray = new ToolBarTray(); var tb = new ToolBar { Name = "toolbar" };
        var save = new Button { Name = "tbSave", Content = "Save" }; save.Click += (_, _) => Log("tbSave");
        tb.Items.Add(save); tray.ToolBars.Add(tb);
        DockPanel.SetDock(tray, Dock.Top); root.Children.Add(tray);
        var sb = new StatusBar { Name = "statusBar" };
        sb.Items.Add(new StatusBarItem { Content = new TextBlock { Name = "statusText", Text = "status ok" } });
        sb.Items.Add(new StatusBarItem { Content = _log });
        DockPanel.SetDock(sb, Dock.Bottom); root.Children.Add(sb);

        var wrap = new WrapPanel { Orientation = Orientation.Vertical };
        root.Children.Add(wrap);
        Content = root;

        // --- buttons and toggles
        var p = Box(wrap, "Buttons");
        var btn = new Button { Name = "btn", Content = "Button" }; btn.Click += (_, _) => Log("btn"); p.Children.Add(btn);
        var noId = new Button { Content = "No id button" }; noId.Click += (_, _) => Log("noId"); p.Children.Add(noId);
        var dis = new Button { Name = "btnDisabled", Content = "Disabled", IsEnabled = false }; p.Children.Add(dis);
        var hid = new Button { Name = "btnCollapsed", Content = "Collapsed", Visibility = Visibility.Collapsed }; p.Children.Add(hid);
        var tip = new Button { Name = "btnTip", Content = "With tooltip", ToolTip = "tooltip text" }; tip.Click += (_, _) => Log("btnTip"); p.Children.Add(tip);
        var rep = new RepeatButton { Name = "repeat", Content = "Repeat" }; rep.Click += (_, _) => Log("repeat"); p.Children.Add(rep);
        var tog = new ToggleButton { Name = "toggle", Content = "Toggle" }; tog.Click += (_, _) => Log($"toggle={tog.IsChecked}"); p.Children.Add(tog);
        var chk = new CheckBox { Name = "chk", Content = "Check" }; chk.Click += (_, _) => Log($"chk={chk.IsChecked}"); p.Children.Add(chk);
        var chk3 = new CheckBox { Name = "chk3", Content = "Three-state", IsThreeState = true }; chk3.Click += (_, _) => Log($"chk3={chk3.IsChecked?.ToString() ?? "null"}"); p.Children.Add(chk3);
        var ra = new RadioButton { Name = "radA", Content = "Radio A", GroupName = "g" }; ra.Checked += (_, _) => Log("rad=A"); p.Children.Add(ra);
        var rb = new RadioButton { Name = "radB", Content = "Radio B", GroupName = "g" }; rb.Checked += (_, _) => Log("rad=B"); p.Children.Add(rb);
        var linkText = new TextBlock(); var link = new Hyperlink(new Run("Hyperlink")) { Name = "link" }; link.Click += (_, _) => Log("link"); linkText.Inlines.Add(link); p.Children.Add(linkText);
        // owned non-modal windows, to tell real (untitled / borderless) dialogs from WPF Popup windows (W-8)
        var openPlain = new Button { Name = "openPlain", Content = "Open plain window" };
        openPlain.Click += (_, _) => new Window { Owner = this, Title = "", Width = 200, Height = 100, Left = 300, Top = 300, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, Content = new TextBlock { Name = "plainText", Text = "plain" } }.Show();
        p.Children.Add(openPlain);
        var openBorderless = new Button { Name = "openBorderless", Content = "Open borderless window" };
        openBorderless.Click += (_, _) => new Window { Owner = this, Title = "", WindowStyle = WindowStyle.None, ShowInTaskbar = false, Width = 200, Height = 100, Left = 300, Top = 420, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, Content = new TextBlock { Name = "borderlessText", Text = "borderless" } }.Show();
        p.Children.Add(openBorderless);
        var addRow = new Button { Name = "addRow", Content = "Add row" }; addRow.Click += (_, _) => { _rows.Add(new Fruit { Name = $"Added{++_added}", Qty = 9 }); Log($"rows={_rows.Count}"); }; p.Children.Add(addRow);

        // --- text
        p = Box(wrap, "Text");
        p.Children.Add(new Label { Name = "lbl", Content = "Label text" });
        p.Children.Add(new TextBlock { Name = "tblock", Text = "TextBlock text" });
        var txt = new TextBox { Name = "txt", Width = 160 }; txt.TextChanged += (_, _) => Log($"txt={txt.Text}"); p.Children.Add(txt);
        var ro = new TextBox { Name = "txtReadOnly", Text = "read only", IsReadOnly = true, Width = 160 }; p.Children.Add(ro);
        var multi = new TextBox { Name = "txtMulti", AcceptsReturn = true, Height = 40, Width = 160, Text = "line1\nline2" }; multi.TextChanged += (_, _) => Log($"txtMulti={multi.Text.Replace("\n", "|").Replace("\r", "")}"); p.Children.Add(multi);
        var pwd = new PasswordBox { Name = "pwd", Width = 160 }; pwd.PasswordChanged += (_, _) => Log($"pwd len={pwd.Password.Length}"); p.Children.Add(pwd);
        var rich = new RichTextBox { Name = "rich", Height = 40, Width = 160 }; rich.Document = new FlowDocument(new Paragraph(new Run("rich text")));
        rich.TextChanged += (_, _) => Log($"rich={new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text.Trim()}"); p.Children.Add(rich);
        var bound = new TextBox { Name = "txtBound", Width = 160 }; // binding updates on LostFocus (the WPF default for TextBox.Text)
        var holder = new Fruit { Name = "bound" };
        bound.SetBinding(TextBox.TextProperty, new Binding("Name") { Source = holder, Mode = BindingMode.TwoWay });
        var showBound = new Button { Name = "showBound", Content = "Show bound" }; showBound.Click += (_, _) => Log($"bound={holder.Name}");
        p.Children.Add(bound); p.Children.Add(showBound);

        // --- selection
        p = Box(wrap, "Selection");
        var cmb = new ComboBox { Name = "cmb", Width = 160, ItemsSource = new[] { "Apple", "Banana", "Cherry" } }; cmb.SelectionChanged += (_, _) => Log($"cmb={cmb.SelectedItem}"); p.Children.Add(cmb);
        p.Children.Add(new ComboBox { Name = "cmbPre", Width = 160, ItemsSource = new[] { "North", "South" }, SelectedIndex = 1 }); // selected by the app, never opened (W-2)
        var cmbEdit = new ComboBox { Name = "cmbEdit", Width = 160, IsEditable = true, ItemsSource = new[] { "Tokyo", "Osaka" } };
        cmbEdit.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Log($"cmbEdit={cmbEdit.Text}"))); p.Children.Add(cmbEdit);
        var cmbObj = new ComboBox { Name = "cmbObj", Width = 160, ItemsSource = _rows, DisplayMemberPath = "Name" }; cmbObj.SelectionChanged += (_, _) => Log($"cmbObj={(cmbObj.SelectedItem as Fruit)?.Name}"); p.Children.Add(cmbObj);
        var lst = new ListBox { Name = "lst", Height = 60, Width = 160, ItemsSource = new[] { "Red", "Green", "Blue" } }; lst.SelectionChanged += (_, _) => Log($"lst={lst.SelectedItem}"); p.Children.Add(lst);
        var lstMulti = new ListBox { Name = "lstMulti", Height = 60, Width = 160, SelectionMode = SelectionMode.Multiple, ItemsSource = new[] { "One", "Two", "Three" } };
        lstMulti.SelectionChanged += (_, _) => Log($"lstMulti={string.Join(",", lstMulti.SelectedItems.Cast<string>().OrderBy(s => s))}"); p.Children.Add(lstMulti);
        var lstObj = new ListBox { Name = "lstObj", Height = 60, Width = 160, ItemsSource = _rows }; // no DisplayMemberPath: items show ToString()
        lstObj.SelectionChanged += (_, _) => Log($"lstObj={(lstObj.SelectedItem as Fruit)?.Name}"); p.Children.Add(lstObj);

        // --- templated / virtualized lists
        p = Box(wrap, "Lists");
        var tpl = new DataTemplate();
        var sp = new FrameworkElementFactory(typeof(StackPanel)); sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var tn = new FrameworkElementFactory(typeof(TextBlock)); tn.SetValue(FrameworkElement.NameProperty, "rowName"); tn.SetBinding(TextBlock.TextProperty, new Binding("Name")); tn.SetValue(FrameworkElement.WidthProperty, 80.0); sp.AppendChild(tn);
        var del = new FrameworkElementFactory(typeof(Button)); del.SetValue(FrameworkElement.NameProperty, "rowDel"); del.SetValue(ContentControl.ContentProperty, "Del");
        del.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, _) => { var f = (Fruit)((FrameworkElement)s).DataContext; _rows.Remove(f); Log($"deleted {f.Name}"); })); sp.AppendChild(del);
        tpl.VisualTree = sp;
        var lstTpl = new ListBox { Name = "lstTpl", Height = 90, Width = 160, ItemsSource = _rows, ItemTemplate = tpl }; lstTpl.SelectionChanged += (_, _) => Log($"lstTpl={(lstTpl.SelectedItem as Fruit)?.Name}"); p.Children.Add(lstTpl);
        var many = Enumerable.Range(0, 1000).Select(i => $"Item {i:0000}").ToArray();
        var lstVirt = new ListBox { Name = "lstVirt", Height = 70, Width = 160, ItemsSource = many }; lstVirt.SelectionChanged += (_, _) => Log($"lstVirt={lstVirt.SelectedItem}"); p.Children.Add(lstVirt);
        var lv = new ListView { Name = "lv", Height = 90, Width = 180, ItemsSource = _rows };
        var gv = new GridView(); gv.Columns.Add(new GridViewColumn { Header = "Name", DisplayMemberBinding = new Binding("Name") }); gv.Columns.Add(new GridViewColumn { Header = "Qty", DisplayMemberBinding = new Binding("Qty") });
        lv.View = gv; lv.SelectionChanged += (_, _) => Log($"lv={(lv.SelectedItem as Fruit)?.Name}"); p.Children.Add(lv);

        // --- data grid + tree
        p = Box(wrap, "Grid / Tree");
        var grid = new DataGrid { Name = "grid", Height = 110, Width = 220, ItemsSource = _rows, AutoGenerateColumns = false, CanUserAddRows = false };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding("Name") });
        grid.Columns.Add(new DataGridTextColumn { Header = "Qty", Binding = new Binding("Qty") });
        grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Done", Binding = new Binding("Done") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });
        grid.SelectionChanged += (_, _) => Log($"grid={(grid.SelectedItem as Fruit)?.Name}");
        grid.CellEditEnding += (_, e) => Log($"grid edit {e.Column.Header}");
        // 1.68A: a button per row (cell: { column: Act } + row: in the step)
        var act = new FrameworkElementFactory(typeof(Button)); act.SetValue(FrameworkElement.NameProperty, "rowAct"); act.SetValue(ContentControl.ContentProperty, "Act");
        act.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, _) => Log($"act {((Fruit)((FrameworkElement)s).DataContext).Name}")));
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Act", CellTemplate = new DataTemplate { VisualTree = act } });
        // 1.69B: two buttons in a cell (refused with the candidates), a disabled one (not pressed)
        var two = new FrameworkElementFactory(typeof(StackPanel)); two.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        foreach (var n in new[] { "Up", "Down" })
        {
            var b = new FrameworkElementFactory(typeof(Button)); b.SetValue(ContentControl.ContentProperty, n);
            b.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, _) => Log($"{n} {((Fruit)((FrameworkElement)s).DataContext).Name}")));
            two.AppendChild(b);
        }
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Two", CellTemplate = new DataTemplate { VisualTree = two } });
        var off = new FrameworkElementFactory(typeof(Button)); off.SetValue(ContentControl.ContentProperty, "Off"); off.SetValue(UIElement.IsEnabledProperty, false);
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Off", CellTemplate = new DataTemplate { VisualTree = off } });
        p.Children.Add(grid);
        var showRows = new Button { Name = "showRows", Content = "Show rows" }; showRows.Click += (_, _) => Log("rows: " + string.Join(";", _rows.Select(r => $"{r.Name}/{r.Qty}/{r.Done}"))); p.Children.Add(showRows);
        var tree = new TreeView { Name = "tree", Height = 110, Width = 160 };
        var fr = new TreeViewItem { Name = "nodeFruits", Header = "Fruits" }; fr.Items.Add(new TreeViewItem { Header = "Apple" }); fr.Items.Add(new TreeViewItem { Header = "Banana" });
        var vg = new TreeViewItem { Name = "nodeVeg", Header = "Vegetables" }; vg.Items.Add(new TreeViewItem { Header = "Carrot" });
        tree.Items.Add(fr); tree.Items.Add(vg);
        tree.SelectedItemChanged += (_, _) => Log($"tree={(tree.SelectedItem as TreeViewItem)?.Header}");
        p.Children.Add(tree);

        // --- containers
        p = Box(wrap, "Containers");
        var tabs = new TabControl { Name = "tabs", Height = 90, Width = 200 };
        tabs.Items.Add(new TabItem { Name = "tabGeneral", Header = "General", Content = new TextBlock { Name = "generalText", Text = "general page" } });
        tabs.Items.Add(new TabItem { Name = "tabDetail", Header = "Detail", Content = new TextBox { Name = "detailField", Text = "detail" } });
        tabs.SelectionChanged += (s, e) => { if (e.Source == tabs) Log($"tabs={(tabs.SelectedItem as TabItem)?.Header}"); };
        p.Children.Add(tabs);
        var exp = new Expander { Name = "exp", Header = "Expander", Content = new TextBlock { Name = "expChild", Text = "expanded content" } };
        exp.Expanded += (_, _) => Log("exp=open"); exp.Collapsed += (_, _) => Log("exp=closed"); p.Children.Add(exp);
        var gb = new GroupBox { Name = "grp", Header = "Group", Content = new TextBlock { Text = "in group" } }; p.Children.Add(gb);
        var popBtn = new ToggleButton { Name = "popupToggle", Content = "Popup" };
        var popInner = new Button { Name = "popupItem", Content = "In popup" }; popInner.Click += (_, _) => { Log("popupItem"); popBtn.IsChecked = false; };
        var pop = new Popup { PlacementTarget = popBtn, Child = new Border { Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = popInner } };
        pop.SetBinding(Popup.IsOpenProperty, new Binding("IsChecked") { Source = popBtn });
        p.Children.Add(popBtn); p.Children.Add(pop);
        var ctxBox = new TextBox { Name = "ctxBox", Text = "right-click me", Width = 160 };
        var cm = new ContextMenu(); var cc = new MenuItem { Name = "ctxItem", Header = "Context item" }; cc.Click += (_, _) => Log("ctxItem"); cm.Items.Add(cc); ctxBox.ContextMenu = cm;
        p.Children.Add(ctxBox);

        // --- range / date
        p = Box(wrap, "Range / Date");
        var sld = new Slider { Name = "sld", Minimum = 0, Maximum = 100, Value = 10, Width = 160, IsSnapToTickEnabled = true, TickFrequency = 1 }; sld.ValueChanged += (_, _) => Log($"sld={sld.Value}"); p.Children.Add(sld);
        p.Children.Add(new ProgressBar { Name = "prog", Value = 40, Height = 12, Width = 160 });
        var sv = new ScrollViewer { Name = "scroller", Height = 40, Width = 160, Content = new TextBlock { Text = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"scroll line {i}")) } }; p.Children.Add(sv);
        var dp = new DatePicker { Name = "dp", Width = 160 }; dp.SelectedDateChanged += (_, _) => Log($"dp={dp.SelectedDate:yyyy-MM-dd}"); p.Children.Add(dp);
        var cal = new Calendar { Name = "cal", DisplayDate = new DateTime(2026, 12, 1) }; cal.SelectedDatesChanged += (_, _) => Log($"cal={cal.SelectedDate:yyyy-MM-dd}"); p.Children.Add(cal);

        // --- no automation peer
        p = Box(wrap, "Drawn");
        var drawn = new Drawn { Name = "drawn", Width = 160, Height = 30 }; p.Children.Add(drawn);
        var img = new Image { Name = "img", Width = 16, Height = 16, Source = new DrawingImage(new GeometryDrawing(Brushes.SteelBlue, null, new RectangleGeometry(new Rect(0, 0, 16, 16)))) };
        AutomationPropertiesHelp(img); p.Children.Add(img);
    }

    static void AutomationPropertiesHelp(UIElement e) => System.Windows.Automation.AutomationProperties.SetHelpText(e, "image help");

    static StackPanel Box(Panel parent, string header)
    {
        var sp = new StackPanel { Margin = new Thickness(2) };
        parent.Children.Add(new GroupBox { Header = header, Content = sp, Width = 240, Margin = new Thickness(2) });
        return sp;
    }
}
