using StateScope.Core.Accessibility;
using StateScope.Core.Definitions;

namespace StateScope.Core.Tests;

/// <summary>1.52A(Linux 対応 L-2): AT-SPI の木の写しから、要素の照合・属性・窓とダイアログを決める純粋関数(試作 S-14 の Qt の形で)。</summary>
public class AtspiTreeTests
{
    private static uint[] St(params int[] bits)
    {
        var w = new uint[2];
        foreach (var b in bits) w[b / 32] |= 1u << (b % 32);
        return w;
    }

    private static readonly uint[] On = St(AxState.Showing, AxState.Sensitive, AxState.Visible);
    private static readonly uint[] Off = St(AxState.Sensitive);

    private static AxNode N(string id, string name, int role, uint[] st, params AxNode[] kids) => new("r:" + id, id, name, role, st, null, null, kids);

    /// <summary>S-14 の Qt の受付画面の形: QWidget の窓は FILLER、隠れたページの下は SHOWING でない、QMessageBox は ALERT。</summary>
    private static AxNode QtApp(bool dialog = false, string number = "")
    {
        var home = N("QApplication.win.QStackedWidget.QWidget", "", AxRole.Filler, On,
            N("QApplication.win.QStackedWidget.QWidget.btnNew", "新規受付", AxRole.PushButton, On),
            N("QApplication.win.QStackedWidget.QWidget.chkPriority", "優先", AxRole.CheckBox, St(AxState.Showing, AxState.Sensitive, AxState.Checked)),
            N("QApplication.win.QStackedWidget.QWidget.cmbWindow", "窓口 1", AxRole.ComboBox, On,
                N("QApplication.win.QStackedWidget.QWidget.cmbWindow.QComboBoxListView", "", AxRole.List, Off,
                    N("QApplication.win.QStackedWidget.QWidget.cmbWindow.QComboBoxListView", "窓口 1", AxRole.ListItem, St(AxState.Showing, AxState.Selected)),
                    N("QApplication.win.QStackedWidget.QWidget.cmbWindow.QComboBoxListView", "窓口 2", AxRole.ListItem, On))));
        var edit = N("QApplication.win.QStackedWidget.QWidget", "", AxRole.Filler, Off,
            N("QApplication.win.QStackedWidget.QWidget.btnSubmit", "登録", AxRole.PushButton, Off));   // 隠れたページ: Qt は子も SHOWING でない(S-14)
        var done = N("QApplication.win.QStackedWidget.QWidget", "", AxRole.Filler, On,
            N("QApplication.win.QStackedWidget.QWidget.lblNumber", number, AxRole.Label, On));
        var win = N("QApplication.win", "受付", AxRole.Filler, On, N("QApplication.win.QStackedWidget", "", 30, On, home, edit, done));
        var kids = new List<AxNode> { win };
        if (dialog)
            kids.Add(N("QApplication.errorDialog", "エラー", AxRole.Alert, On,
                N("QApplication.errorDialog.qt_msgbox_label", "名前に使えない文字があります", AxRole.Label, On),
                N("QApplication.errorDialog.qt_msgbox_buttonbox.ok", "OK", AxRole.PushButton, On)));
        return N("QApplication", "qt_target", AxRole.Application, On, [.. kids]);
    }

    [Fact]
    public void Qt_quick_dialogs_inside_the_main_window_are_dialogs()
    {
        // 1.57A(試作 S-16): QML の Dialog は主ウィンドウ(FRAME)の子に役割 DIALOG で出る。閉じた(SHOWING でない)ものは無いのと同じ
        AxNode App(bool open) => N("QGuiApplication", "qml", AxRole.Application, On,
            N("QGuiApplication.receptionWindow", "受付", 23, On,
                N("QGuiApplication.receptionWindow.ApplicationWindowContentControl", "", AxRole.Filler, On,
                    N("QGuiApplication.receptionWindow.ApplicationWindowContentControl.btnSubmit", "登録", AxRole.PushButton, On)),
                N("QGuiApplication.receptionWindow.Dialog", "お知らせ", AxRole.Dialog, open ? On : Off,
                    N("QGuiApplication.receptionWindow.Dialog.lblNotice", "登録しました", AxRole.Label, On),
                    N("QGuiApplication.receptionWindow.Dialog.DialogButtonBox.Button", "OK", AxRole.PushButton, On))));
        var (main, dialogs) = Ax.Windows(App(open: true));
        var d = Assert.Single(dialogs);
        Assert.Equal("お知らせ", d.Name);
        Assert.Equal("登録しました", Ax.BodyText(d));
        Assert.Single(Ax.Find(main!, "btnSubmit", null));
        Assert.Empty(Ax.Find(main!, "lblNotice", null));                 // ダイアログの中は主ウィンドウの写しから外れる
        Assert.Single(Ax.Find(d, "x", new ElementDef { Name = "OK" }));  // ダイアログの下で見つかる
        var closed = App(open: false);
        var (main2, none) = Ax.Windows(closed);
        Assert.Empty(none);
        Assert.Single(Ax.Find(main2!, "btnSubmit", null));
        Assert.Same(closed.Children[0], main2);   // 外すものが無ければ写し直さない
    }

    [Fact]
    public void Qt_ids_match_by_the_last_segment_and_path_narrows_them()
    {
        var app = QtApp();
        var (main, _) = Ax.Windows(app);
        Assert.Single(Ax.Find(main!, "btnNew", null));
        Assert.Single(Ax.Find(main!, "x", new ElementDef { Id = "btnNew" }));
        Assert.Single(Ax.Find(main!, "x", new ElementDef { Id = "btnNew", Path = ["win", "QStackedWidget"] }));
        Assert.Empty(Ax.Find(main!, "x", new ElementDef { Id = "btnNew", Path = ["other"] }));
        Assert.Single(Ax.Find(main!, "x", new ElementDef { Name = "新規受付" }));
        Assert.Empty(Ax.Find(main!, "btnSubmit", null));   // 隠れたページ(SHOWING でない)の要素は見つからない
    }

    [Fact]
    public void The_main_window_is_the_first_shown_non_dialog_child_and_alerts_are_dialogs()
    {
        var (main, dialogs) = Ax.Windows(QtApp(dialog: true));
        Assert.Equal("受付", main!.Name);            // 役割は FILLER(Qt の QWidget の窓)
        var d = Assert.Single(dialogs);
        Assert.Equal("エラー", d.Name);
        Assert.Equal("名前に使えない文字があります", Ax.BodyText(d));
        Assert.Null(Ax.Windows(QtApp(dialog: true), "^違う$").Main);   // main.title の正規表現に当たらない
    }

    [Fact]
    public void Attributes_read_like_uia_terminals()
    {
        var (main, _) = Ax.Windows(QtApp(number: "A0001"));
        AxNode One(string k) => Ax.Find(main!, k, null).Single();
        Assert.True(Ax.Read(One("btnNew"), "enabled")!.GetValue<bool>());
        Assert.Equal("新規受付", Ax.Read(One("btnNew"), "text")!.GetValue<string>());
        Assert.Equal("A0001", Ax.Read(One("lblNumber"), "text")!.GetValue<string>());
        Assert.True(Ax.Read(One("chkPriority"), "checked")!.GetValue<bool>());
        var cmb = One("cmbWindow");
        Assert.Equal("窓口 1", Ax.Read(cmb, "value")!.GetValue<string>());
        Assert.Equal(2, Ax.Read(cmb, "count")!.GetValue<int>());       // 閉じたコンボの項目も数える
        Assert.Equal("窓口 1", Ax.Read(cmb, "selected")!.GetValue<string>());
        Assert.Equal(["窓口 1", "窓口 2"], Ax.Read(cmb, "items")!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.False(Ax.Read(null, "exists")!.GetValue<bool>());
        Assert.Null(Ax.Read(null, "text"));
    }

    [Fact]
    public void Text_inputs_read_text_and_password_fields_only_filled()
    {
        var entry = new AxNode("r", "a.txtName", "", AxRole.Text, On, "山田", null, []);
        Assert.Equal("山田", Ax.Read(entry, "text")!.GetValue<string>());
        Assert.True(Ax.Read(entry, "filled")!.GetValue<bool>());
        var pw = new AxNode("r", "a.txtPass", "", AxRole.PasswordText, On, "*", null, []);
        Assert.Null(Ax.Read(pw, "text"));
        Assert.Null(Ax.Read(pw, "value"));
        Assert.True(Ax.Read(pw, "filled")!.GetValue<bool>());
        var slider = new AxNode("r", "a.sld", "", AxRole.Slider, On, null, 42, []);
        Assert.Equal(42d, Ax.Read(slider, "value")!.GetValue<double>());
    }

    [Fact]
    public void Click_uses_the_action_name_of_the_toolkit()
    {
        Assert.Equal(0, Ax.ClickActionIndex(["Press", "Set Focus"]));       // Qt のボタン
        Assert.Equal(1, Ax.ClickActionIndex(["Set Focus", "Toggle"]));      // Qt のチェックボックス(Press が無い形)
        Assert.Equal(0, Ax.ClickActionIndex(["click"]));                    // GTK
        Assert.Equal(-1, Ax.ClickActionIndex(["Set Focus"]));
        Assert.Equal(-1, Ax.ClickActionIndex([]));                          // 押せない Qt のボタンは操作が 0 個(S-14)
    }

    [Fact]
    public void Atspi_terminals_validate_with_in_and_text_dialog_rules()
    {
        string linux = Path.Combine(Path.GetDirectoryName(CliTests.SampleDefs())!, "statescope-linux");
        var d = DefinitionSet.Load(linux);
        d.System.Terminals["qtr"] = new TerminalDef { Agent = "local", Adapter = "atspi", Launch = new LaunchDef { Path = "x" } };
        d.Screens["qtr"] = new ScreensDef
        {
            Terminal = "qtr",
            Dialogs = [new DialogRule { Id = "Err", Title = "^エラー", Text = "使えない" }],
            Elements = { ["ok"] = new ElementDef { Id = "ok", In = "Err" } },
        };
        Assert.Empty(d.Validate());
        d.System.Terminals["qtr"].Launch = null;
        Assert.Contains(d.Validate(), e => e.Contains("atspi terminal needs launch.path"));
    }
}
