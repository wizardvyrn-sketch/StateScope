using System.Text.Json.Nodes;
using StateScope.Core.Definitions;

namespace StateScope.Core.Accessibility;

/// <summary>
/// 1.52A(Linux 対応 L-2、spec 03 §3.1.5): AT-SPI(Linux のアクセシビリティ)の木の写し 1 つ分。エージェントの atspi のアダプタが D-Bus で読んで作り、
/// 要素の照合・属性の値・窓とダイアログの見分けは、ここの純粋関数で決める(OS に依らず単体テストできるように)。
/// </summary>
/// <param name="Ref">エージェントが操作に使う参照(バスの名前とオブジェクトのパス)。ここでは中身を見ない。</param>
/// <param name="Id">AT-SPI の accessible id。Qt 6 は objectName を親からつないだ経路(<c>QApplication.win.QWidget.btnNew</c>、S-14)。</param>
/// <param name="Role">役割の数(<see cref="AxRole"/>)。役割の名前の文字は道具ごとに違うので使わない(Qt は "alert message"、S-14)。</param>
/// <param name="States">状態のビット(AT-SPI の GetState の 2 語)。</param>
/// <param name="Text">Text インターフェースの文字(入力欄だけ読む。ほかは null)。</param>
/// <param name="Value">Value インターフェースの値(スライダー・数の入力など。読んだときだけ)。</param>
public sealed record AxNode(string Ref, string Id, string Name, int Role, uint[] States, string? Text, double? Value, IReadOnlyList<AxNode> Children)
{
    public bool Has(int state) => state / 32 < States.Length && (States[state / 32] & (1u << (state % 32))) != 0;
    public bool Showing => Has(AxState.Showing);
    public bool Sensitive => Has(AxState.Sensitive);

    /// <summary>accessible id の最後の区切り(Qt の objectName)。</summary>
    public string Key => Ax.LastSegment(Id);

    public IEnumerable<AxNode> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }
}

/// <summary>AT-SPI の役割の数(AtspiRole)。使うものだけ。</summary>
public static class AxRole
{
    public const int Alert = 2, CheckBox = 7, ComboBox = 11, Dialog = 16, FileChooser = 19, Filler = 20, Frame = 23, Label = 29, List = 31, ListItem = 32,
        MenuItem = 35, PageTab = 37, PasswordText = 40, PushButton = 43, RadioButton = 44, Slider = 51, SpinButton = 52, Table = 55, TableCell = 56,
        Text = 61, ToggleButton = 62, Tree = 65, Window = 69, Application = 75, Entry = 79, TreeItem = 91, ListBox = 98, Notification = 101;

    /// <summary>文字を Text インターフェースから読む役割(ラベルなどは名前が文字)。</summary>
    public static bool IsTextInput(int role) => role is Text or Entry or PasswordText or SpinButton;

    /// <summary>一覧の項目(items / count / selected で数えるもの)。</summary>
    public static bool IsItem(int role) => role is ListItem or TableCell or TreeItem or PageTab or MenuItem;
}

/// <summary>AT-SPI の状態のビットの番号(AtspiStateType)。</summary>
public static class AxState
{
    public const int Active = 1, Checked = 4, Editable = 7, Expandable = 9, Expanded = 10, Focused = 12, Modal = 16, Selected = 23, Sensitive = 24,
        Showing = 25, Visible = 30, Indeterminate = 32;
}

public static class Ax
{
    public static string LastSegment(string id)
    {
        int i = id.LastIndexOf('.');
        return i < 0 ? id : id[(i + 1)..];
    }

    /// <summary>
    /// 要素の定義に当たるか。<c>id</c>(書かなければ要素の名前)は accessible id の全体・最後の区切りのどちらかと同じなら当たる。
    /// <c>name</c> は AT-SPI の名前と同じなら。<c>path</c> は、accessible id の区切りに、その並びが順に入っていれば(Qt の objectName の経路)。
    /// </summary>
    public static bool Matches(AxNode n, string key, ElementDef? def)
    {
        if (def?.Name is { } name && def.Id is null) return n.Name == name;
        string want = def?.Id ?? key;
        if (n.Id != want && n.Key != want) return false;
        if (def?.Path is { Count: > 0 } path)
        {
            var segs = n.Id.Split('.');
            int at = 0;
            foreach (var s in segs[..^1])
                if (at < path.Count && s == path[at]) at++;
            if (at < path.Count) return false;
        }
        return true;
    }

    /// <summary>表示中(SHOWING)の当たる要素(木の順)。</summary>
    public static List<AxNode> Find(AxNode root, string key, ElementDef? def) =>
        Self(root).Where(n => n.Showing && Matches(n, key, def)).ToList();

    private static IEnumerable<AxNode> Self(AxNode root) => new[] { root }.Concat(root.Descendants());

    /// <summary>ダイアログの窓か(役割が ALERT・DIALOG・FILE_CHOOSER か、MODAL の状態)。</summary>
    public static bool IsDialog(AxNode n) => n.Role is AxRole.Alert or AxRole.Dialog or AxRole.FileChooser || n.Has(AxState.Modal);

    /// <summary>
    /// アプリの直下の表示中の窓を、主ウィンドウ(ダイアログでない最初の窓。<paramref name="mainTitle"/> の正規表現があれば題名が当たるもの)と、
    /// ダイアログに分ける。Qt の QWidget の窓の役割は FILLER のこともあるので(S-14)、役割では主ウィンドウを決めない。
    /// </summary>
    public static (AxNode? Main, List<AxNode> Dialogs) Windows(AxNode app, string? mainTitle = null)
    {
        var shown = app.Children.Where(c => c.Showing).ToList();
        var dialogs = shown.Where(IsDialog).ToList();
        var others = shown.Where(c => !IsDialog(c));
        var main = mainTitle is null ? others.FirstOrDefault()
            : others.FirstOrDefault(c => System.Text.RegularExpressions.Regex.IsMatch(c.Name, mainTitle));
        if (main is null) return (main, dialogs);
        // 1.57A(試作 S-16): Qt Quick の Dialog は、アプリの直下でなく主ウィンドウの中に役割 DIALOG で出る。表示中の DIALOG / ALERT を
        // (一番外側のものだけ)ダイアログに足し、主ウィンドウの写しからはその枝を外す(中の要素はダイアログの下で探す。モーダルの下を押さない規則も効く)
        var inner = new List<AxNode>();
        var pruned = Prune(main, inner);
        return (pruned, [.. dialogs, .. inner]);
    }

    /// <summary>ダイアログの枝を外した写し。外すものが無い枝は元のまま返す(周期ごとに木を写し直さない)。</summary>
    private static AxNode Prune(AxNode n, List<AxNode> found)
    {
        List<AxNode>? kids = null;
        for (int i = 0; i < n.Children.Count; i++)
        {
            var c = n.Children[i];
            AxNode? keep = c.Showing && InnerDialog(c) ? null : Prune(c, found);
            if (keep is null) found.Add(c);
            if (kids is null && !ReferenceEquals(keep, c)) kids = n.Children.Take(i).ToList();
            if (kids is not null && keep is not null) kids.Add(keep);
        }
        return kids is null ? n : n with { Children = kids };
    }

    private static bool InnerDialog(AxNode n) => n.Role is AxRole.Alert or AxRole.Dialog;

    /// <summary>ダイアログの本文: 中のラベル・文字の名前を空白でつないだもの(ダイアログの規則の text と比べる)。</summary>
    public static string BodyText(AxNode dialog) =>
        string.Join(" ", dialog.Descendants().Where(d => d.Role is AxRole.Label or AxRole.Notification && d.Name.Length > 0).Select(d => d.Name));

    /// <summary>一覧の項目(子孫のうち項目の役割のもの、表示中に限らない: 閉じたコンボの項目も数える)。</summary>
    public static List<AxNode> Items(AxNode container) => container.Descendants().Where(d => AxRole.IsItem(d.Role)).ToList();

    /// <summary>
    /// 要素の属性の値(UIA の端末と同じ名前、03 §3.1.2)。要素が無ければ exists = false、ほかは null。
    /// text: 入力欄は Text、ほかは名前(パスワード欄は読まない: filled を使う)。value: 数の値か、コンボ・入力欄の文字。
    /// </summary>
    public static JsonNode? Read(AxNode? n, string attr)
    {
        if (attr == "exists") return n is not null;
        if (n is null) return null;
        switch (attr)
        {
            case "visible": return n.Showing;
            case "enabled": return n.Sensitive;
            case "focused": return n.Has(AxState.Focused);
            case "text":
                if (n.Role == AxRole.PasswordText) return null;
                return AxRole.IsTextInput(n.Role) ? n.Text ?? "" : n.Name;
            case "filled":
                return n.Role == AxRole.PasswordText || AxRole.IsTextInput(n.Role) ? (n.Text ?? "").Length > 0 : null;
            case "value":
                if (n.Value is { } v) return v;
                if (n.Role == AxRole.PasswordText) return null;
                return AxRole.IsTextInput(n.Role) ? n.Text ?? "" : n.Name;
            case "checked":
                if (n.Has(AxState.Indeterminate)) return "indeterminate";
                return n.Has(AxState.Checked);
            case "expanded": return n.Has(AxState.Expandable) ? n.Has(AxState.Expanded) : null;
            case "count": return Items(n).Count;
            case "items": return new JsonArray(Items(n).Select(i => (JsonNode?)i.Name).ToArray());
            case "selected":
                if (AxRole.IsItem(n.Role)) return n.Has(AxState.Selected);
                return Items(n).FirstOrDefault(i => i.Has(AxState.Selected))?.Name;
            case "selectedItems": return new JsonArray(Items(n).Where(i => i.Has(AxState.Selected)).Select(i => (JsonNode?)i.Name).ToArray());
            case "name": return n.Name;
            default: return null;
        }
    }

    /// <summary>押す操作の名前のうち、押す(click)に当たるもの。Qt は Press / Toggle、GTK は click(S-13・S-14)。</summary>
    public static int ClickActionIndex(IReadOnlyList<string> actionNames)
    {
        string[] order = ["click", "press", "activate", "toggle", "jump"];
        foreach (var want in order)
            for (int i = 0; i < actionNames.Count; i++)
                if (string.Equals(actionNames[i], want, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
