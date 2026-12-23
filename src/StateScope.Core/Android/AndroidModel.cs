using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StateScope.Core.Accessibility;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;

namespace StateScope.Core.Android;

// 1.62A(adapter: android、spec 03 §3.1.6、検討 docs/proposals/android-support-2026-12-19.md §9):
// 橋渡し(エミュレータの中のテスト用 APK)が返す JSON の型と、要素の照合・窓の見分け・死に方の判定(純粋関数)。
// OS・adb・TCP はエージェントの側。ここは記録した JSON だけで単体テストできる。

/// <summary>橋渡しの節 1 つ(AccessibilityNodeInfo の写し)。</summary>
/// <param name="Ref">橋渡しが操作に使う参照(窓の id と子の位置の並び)。ここでは中身を見ない。</param>
/// <param name="ResId">資源の id(<c>com.example:id/btnOk</c>。Compose の testTag は接頭なしで出ることがある)。</param>
/// <param name="Ancestors">祖先の短い id(外側から。橋渡しの探索の結果だけ。木の写しでは空)。</param>
public sealed record BridgeNode(string Ref, string? ResId, string Cls, string? Text, string? Desc, string? Hint, int Flags,
    IReadOnlyList<BridgeNode> Children, int Window = 0, IReadOnlyList<string>? Ancestors = null, int? Rows = null)
{
    public const int Clickable = 1, Enabled = 2, Checked = 4, Checkable = 8, Selected = 16, Focused = 32, Password = 64, VisibleToUser = 128,
        Editable = 256, Scrollable = 512;

    public bool Has(int flag) => (Flags & flag) != 0;
}

/// <summary>
/// 橋渡しの窓 1 つ(AccessibilityWindowInfo)。Root は読めなかったとき null。Blocked = ルートの読みが時限(橋渡しの中で短い時限)を超えた
/// (主スレッドが止まったアプリ。A-1 の測定: 木の読みが約 5 秒止まる)。Package は読めなかったときも、前に読めた同じ窓の値。
/// </summary>
public sealed record BridgeWindow(int Id, int Type, int Layer, bool Active, bool Focused, string? Title, string? Package,
    int Width, int Height, BridgeNode? Root, bool Blocked = false)
{
    public const int TypeApplication = 1, TypeInputMethod = 2, TypeSystem = 3, TypeAccessibilityOverlay = 4;
}

/// <summary>窓の一覧 1 回分。Activity = 対象の前面の Activity(橋渡しが窓の状態のイベントから覚えたもの)。EventSeq = 橋渡しが数えた変化のイベントの通し番号。</summary>
public sealed record BridgeSnapshot(IReadOnlyList<BridgeWindow> Windows, int DisplayWidth, int DisplayHeight, string? Activity, long EventSeq);

/// <summary>橋渡しに渡す探し方(参照要素 1 つ)。Deep = 部分木も返す(count / items / selected を読む要素)。</summary>
public sealed record BridgeFindSpec(string Key, string? Id, string? Name, bool Deep);

/// <summary>橋渡しの操作の結果。ViaAncestor = 押せる祖先へ上った段数(上らなければ null)。</summary>
public sealed record BridgeActResult(bool Performed, int? ViaAncestor, string? Error);

public static class BridgeJson
{
    /// <summary>
    /// find の要求。値の無いキーは書かない(1.63B の再確認: 橋渡しの org.json は JSON の null を文字 "null" と読み、
    /// <c>"id": null</c> の name: の要素がすべて見つからなかった)。
    /// </summary>
    public static JsonObject FindRequest(IReadOnlyList<BridgeFindSpec> specs)
    {
        var arr = new JsonArray();
        foreach (var s in specs)
        {
            var o = new JsonObject { ["key"] = s.Key };
            if (s.Id is not null) o["id"] = s.Id;
            if (s.Name is not null) o["name"] = s.Name;
            if (s.Deep) o["deep"] = true;
            arr.Add(o);
        }
        return new JsonObject { ["op"] = "find", ["specs"] = arr };
    }

    /// <summary>act の要求(値の無いキーは書かない)。</summary>
    public static JsonObject ActRequest(string nodeRef, string action, string? text, int maxUp)
    {
        var o = new JsonObject { ["op"] = "act", ["ref"] = nodeRef, ["action"] = action, ["max_up"] = maxUp };
        if (text is not null) o["value"] = text;
        return o;
    }

    public static BridgeSnapshot Snapshot(JsonNode reply)
    {
        var wins = new List<BridgeWindow>();
        foreach (var w in reply["windows"]?.AsArray() ?? [])
        {
            if (w is null) continue;
            var (bw, bh) = Size(w["b"]?.GetValue<string>());
            int id = w["id"]?.GetValue<int>() ?? 0;
            wins.Add(new BridgeWindow(id, w["type"]?.GetValue<int>() ?? 0, w["layer"]?.GetValue<int>() ?? 0,
                w["active"]?.GetValue<bool>() ?? false, w["focused"]?.GetValue<bool>() ?? false,
                w["title"]?.GetValue<string>(), w["pkg"]?.GetValue<string>(), bw, bh,
                w["root"] is JsonObject r ? Node(r, id) : null, w["blocked"]?.GetValue<bool>() ?? false));
        }
        return new BridgeSnapshot(wins, reply["display"]?["w"]?.GetValue<int>() ?? 0, reply["display"]?["h"]?.GetValue<int>() ?? 0,
            reply["activity"]?.GetValue<string>(), reply["seq"]?.GetValue<long>() ?? 0);
    }

    public static BridgeNode Node(JsonObject o, int window = 0)
    {
        var kids = new List<BridgeNode>();
        foreach (var c in o["ch"]?.AsArray() ?? []) if (c is JsonObject co) kids.Add(Node(co, window));
        var anc = o["anc"]?.AsArray().Select(a => a?.GetValue<string>() ?? "").ToList();
        return new BridgeNode(o["ref"]?.GetValue<string>() ?? "", o["id"]?.GetValue<string>(), o["cls"]?.GetValue<string>() ?? "",
            o["text"]?.GetValue<string>(), o["desc"]?.GetValue<string>(), o["hint"]?.GetValue<string>(), o["st"]?.GetValue<int>() ?? 0,
            kids, o["win"]?.GetValue<int>() ?? window, anc, o["rows"]?.GetValue<int>());
    }

    /// <summary>探索の結果: 探し方の key → 候補の節(祖先の id つき)。</summary>
    public static Dictionary<string, List<BridgeNode>> Hits(JsonNode reply)
    {
        var map = new Dictionary<string, List<BridgeNode>>(StringComparer.Ordinal);
        if (reply["hits"] is JsonObject hits)
            foreach (var (k, v) in hits)
                map[k] = (v?.AsArray() ?? []).OfType<JsonObject>().Select(o => Node(o)).ToList();
        return map;
    }

    public static BridgeActResult Act(JsonNode reply) =>
        new(reply["performed"]?.GetValue<bool>() ?? false, reply["via_ancestor"]?.GetValue<int>(), reply["error"]?.GetValue<string>());

    private static (int W, int H) Size(string? bounds)
    {
        if (bounds is null) return (0, 0);
        var p = bounds.Split(',');
        if (p.Length != 4) return (0, 0);
        int[] v = p.Select(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0).ToArray();
        return (v[2] - v[0], v[3] - v[1]);
    }
}

/// <summary>節を Core の <see cref="AxNode"/> に写し、AT-SPI と同じ照合・属性の読み方を使う。</summary>
public static class AndroidAx
{
    /// <summary>資源の id の短い名前(<c>com.example:id/btnOk</c> → <c>btnOk</c>。接頭の無い testTag はそのまま)。</summary>
    public static string ShortId(string? resId)
    {
        if (string.IsNullOrEmpty(resId)) return "";
        int i = resId.IndexOf(":id/", StringComparison.Ordinal);
        return i < 0 ? resId : resId[(i + 4)..];
    }

    /// <summary>
    /// 写す。Id は祖先の短い id と自分の短い id を「.」でつないだ経路(AT-SPI の Qt の objectName の経路と同じ形。最後の区切りが自分の id、
    /// path: は祖先の並び)。Name は文字が先、無ければ content-desc(入力欄は hint・content-desc)。
    /// </summary>
    public static AxNode ToAx(BridgeNode n) => ToAx(n, n.Ancestors?.Where(a => a.Length > 0).ToList() ?? [], parentRole: 0);

    private static AxNode ToAx(BridgeNode n, List<string> chain, int parentRole)
    {
        string own = ShortId(n.ResId);
        var myChain = own.Length > 0 ? [.. chain, own] : chain;
        int role = Role(n, parentRole);
        bool editable = role is AxRole.Entry or AxRole.PasswordText;
        string name = editable ? n.Hint ?? n.Desc ?? "" : n.Text ?? n.Desc ?? "";
        var kids = n.Children.Select(c => ToAx(c, myChain, role)).ToList();
        string id = own.Length > 0 ? string.Join('.', myChain) : "";
        return new AxNode(n.Ref, id, name, role, States(n), editable ? n.Text ?? "" : null, null, kids);
    }

    private static uint[] States(BridgeNode n)
    {
        var bits = new uint[2];
        void Set(int s) => bits[s / 32] |= 1u << (s % 32);
        if (n.Has(BridgeNode.VisibleToUser)) { Set(AxState.Showing); Set(AxState.Visible); }
        if (n.Has(BridgeNode.Enabled)) Set(AxState.Sensitive);
        if (n.Has(BridgeNode.Checked)) Set(AxState.Checked);
        if (n.Has(BridgeNode.Selected)) Set(AxState.Selected);
        if (n.Has(BridgeNode.Focused)) Set(AxState.Focused);
        if (n.Has(BridgeNode.Editable)) Set(AxState.Editable);
        return bits;
    }

    /// <summary>クラス名(最後の区切り)とフラグから役割(AT-SPI の数に寄せる)。一覧の子は項目。</summary>
    public static int Role(BridgeNode n, int parentRole = 0)
    {
        string cls = n.Cls;
        int dot = cls.LastIndexOfAny(['.', '$']);
        string simple = dot < 0 ? cls : cls[(dot + 1)..];
        if (n.Has(BridgeNode.Editable) || simple is "EditText" or "AutoCompleteTextView" or "TextInputEditText")
            return n.Has(BridgeNode.Password) ? AxRole.PasswordText : AxRole.Entry;
        if (parentRole == AxRole.List) return AxRole.ListItem;
        return simple switch
        {
            "CheckBox" or "CheckedTextView" => AxRole.CheckBox,
            "Switch" or "SwitchCompat" or "SwitchMaterial" or "ToggleButton" => AxRole.ToggleButton,
            "RadioButton" => AxRole.RadioButton,
            "Spinner" or "AppCompatSpinner" => AxRole.ComboBox,
            "RecyclerView" or "ListView" or "GridView" => AxRole.List,
            "Button" or "ImageButton" or "MaterialButton" or "AppCompatButton" or "FloatingActionButton" => AxRole.PushButton,
            "SeekBar" or "RatingBar" => AxRole.Slider,
            "TabView" => AxRole.PageTab,
            "TextView" or "AppCompatTextView" or "MaterialTextView" => n.Has(BridgeNode.Clickable) ? AxRole.PushButton : AxRole.Label,
            _ => n.Has(BridgeNode.Checkable) ? AxRole.CheckBox : n.Has(BridgeNode.Clickable) ? AxRole.PushButton : AxRole.Filler,
        };
    }

    /// <summary>要素の定義の id を短い名前にする(<c>com.example:id/btnOk</c> と書いても <c>btnOk</c> で当てる)。</summary>
    public static ElementDef? Normalize(ElementDef? def)
    {
        if (def?.Id is not { } id || !id.Contains(":id/", StringComparison.Ordinal)) return def;
        return new ElementDef { Id = ShortId(id), Name = def.Name, Path = def.Path, All = def.All, Mask = def.Mask, In = def.In, Exact = def.Exact };
    }

    /// <summary>
    /// 候補(橋渡しの探索の結果)のうち、定義に当たる表示中のもの(候補の順)。
    /// name: は大文字・小文字を区別しない [仮案-95](Material のボタンは textAllCaps で "Greet" を "GREET" と返す、1.63A の手元確認)。
    /// 文字の値(text)は表示のまま。
    /// </summary>
    public static List<AxNode> Match(IEnumerable<BridgeNode> candidates, string key, ElementDef? def)
    {
        var nd = Normalize(def);
        return candidates.Select(ToAx).Where(n => n.Showing && (nd is { Name: { } name, Id: null }
            ? string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)
            : Ax.Matches(n, key, nd))).ToList();
    }

    /// <summary>
    /// am start -W の答えの "Activity: pkg/.Main" を、橋渡しと同じ完全なクラス名(pkg.Main)にする。無ければ null。
    /// </summary>
    public static string? LaunchedActivity(string amStartOutput)
    {
        foreach (var raw in amStartOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Activity:", StringComparison.Ordinal)) continue;
            var comp = line["Activity:".Length..].Trim();
            int slash = comp.IndexOf('/');
            if (slash <= 0 || slash == comp.Length - 1) return null;
            string pkg = comp[..slash], cls = comp[(slash + 1)..];
            return cls.StartsWith('.') ? pkg + cls : cls;
        }
        return null;
    }

    /// <summary>橋渡しに渡す探し方。id は短い名前で、name は文字か content-desc で探させる(当たりの決定は <see cref="Match"/>)。</summary>
    public static BridgeFindSpec Spec(string key, ElementDef? def, IEnumerable<string> attrs)
    {
        var nd = Normalize(def);
        string? id = nd?.Name is not null && nd.Id is null ? null : nd?.Id ?? key;
        bool deep = attrs.Any(a => a is "count" or "items" or "selected" or "selectedItems");
        return new BridgeFindSpec(key, id, nd?.Id is null ? nd?.Name : null, deep);
    }

    /// <summary>ダイアログの本文: 中の文字を空白でつないだもの(ダイアログの規則の text と比べる)。</summary>
    public static string BodyText(BridgeNode? root)
    {
        if (root is null) return "";
        var parts = new List<string>();
        void Walk(BridgeNode n)
        {
            if (!n.Has(BridgeNode.Editable) && n.Text is { Length: > 0 } t) parts.Add(t);
            foreach (var c in n.Children) Walk(c);
        }
        Walk(root);
        return string.Join(" ", parts);
    }

    public static IEnumerable<BridgeNode> Descendants(BridgeNode n)
    {
        foreach (var c in n.Children)
        {
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }
}

/// <summary>主ウィンドウとダイアログを決めた結果。Popups = ダイアログでない対象の小さな窓(Spinner の一覧など、中の要素は探せる)。</summary>
public sealed record AndroidView(BridgeWindow? Main, IReadOnlyList<(string Id, BridgeWindow Window)> Dialogs, IReadOnlyList<BridgeWindow> Popups);

/// <summary>
/// 窓の見分け(検討 §9.2、Q-9、[仮案-92])。題は言語で変わるので組み込みの名前には使わない。
/// </summary>
public static class AndroidWindows
{
    public const string Anr = "system.anr", Crash = "system.crash", Permission = "system.permission";
    public static readonly IReadOnlySet<string> BuiltInDialogs = new HashSet<string>(StringComparer.Ordinal) { Anr, Crash, Permission };

    private static readonly HashSet<string> PermissionPackages = new(StringComparer.Ordinal)
        { "com.android.permissioncontroller", "com.google.android.permissioncontroller", "com.android.packageinstaller" };

    /// <summary>
    /// 窓の一覧を、対象のパッケージの主ウィンドウ・ダイアログ・ポップアップに分ける。
    /// - SYSTEM の窓: 中身が読めない(ルートが null、S-17 の ANR)か、パッケージ android で <c>aerr_wait</c> があれば <c>system.anr</c>、
    ///   <c>aerr_close</c> / <c>aerr_restart</c> / <c>aerr_app_info</c> があれば <c>system.crash</c>。ほか(システム UI)は数えない。
    /// - APPLICATION の窓: 権限のコントローラのパッケージなら <c>system.permission</c>。対象のパッケージの窓は、main の題の規則があれば当たるもの、
    ///   無ければ画面の幅いっぱい(98% 以上)で高さ 60% 以上のものが主ウィンドウ。ほかの対象の窓は、題があればダイアログ(規則で名前、無ければ題)、
    ///   題が無ければポップアップ。ほかのアプリの窓は数えない。
    /// アプリのダイアログが開くと下の窓は一覧から消える(S-17)ので、そのとき Main は null。
    /// </summary>
    public static AndroidView Classify(BridgeSnapshot s, string package, MainWindowRule? main, IReadOnlyList<DialogRule> rules)
    {
        BridgeWindow? mainWin = null;
        var dialogs = new List<(string, BridgeWindow)>();
        var popups = new List<BridgeWindow>();
        foreach (var w in s.Windows.OrderByDescending(w => w.Layer))
        {
            if (w.Type == BridgeWindow.TypeSystem)
            {
                if (SystemDialog(w) is { } sid) dialogs.Add((sid, w));
                continue;
            }
            if (w.Type != BridgeWindow.TypeApplication) continue;
            if (w.Package is { } p && PermissionPackages.Contains(p)) { dialogs.Add((Permission, w)); continue; }
            if (w.Package != package) continue;
            bool isMain = main?.Title is { } mt ? w.Title is not null && Regex.IsMatch(w.Title, mt)
                : s.DisplayWidth > 0 && w.Width >= s.DisplayWidth * 0.98 && w.Height >= s.DisplayHeight * 0.6;
            if (isMain && mainWin is null) mainWin = w;
            else if (!string.IsNullOrEmpty(w.Title))
                dialogs.Add((ScreenResolver.DialogFor(rules, new DialogWindow(w.Title, "", () => AndroidAx.BodyText(w.Root))), w));
            else popups.Add(w);
        }
        return new AndroidView(mainWin, dialogs, popups);
    }

    private static string? SystemDialog(BridgeWindow w)
    {
        // A-1 の測定: ANR の窓の木は読め(9/9)、aerr_close / aerr_wait を押せた。読めない(S-17)ときは ANR とみなす(見張りを止めない)
        if (w.Root is null) return w.Blocked || w.Package is null or "android" ? Anr : null;
        if (w.Package != "android") return null;
        var ids = AndroidAx.Descendants(w.Root).Append(w.Root).Select(n => AndroidAx.ShortId(n.ResId)).ToHashSet(StringComparer.Ordinal);
        if (ids.Contains("aerr_wait")) return Anr;
        if (ids.Contains("aerr_close") || ids.Contains("aerr_restart") || ids.Contains("aerr_app_info")) return Crash;
        return null;
    }

    /// <summary>窓の一覧の変化の印(読み直すかを決める)。窓の数は使わない(ダイアログが開いても数は変わらなかった、S-17)。</summary>
    public static string Signature(BridgeSnapshot s) =>
        string.Join("|", s.Windows.OrderBy(w => w.Id).Select(w => $"{w.Id}:{w.Type}:{w.Package}:{w.Title}:{(w.Root is null ? 0 : 1)}")) + "|" + s.Activity;
}

/// <summary>
/// 死に方の判定(検討 §9.4、[仮案-93])。<c>adb logcat -b events</c> の行(threadtime の形)から、PID の終わり方を決める。
/// am_crash = crashed、am_kill の理由 <c>user request after error</c>(ANR・クラッシュのダイアログの「閉じる」、A-1 の測定)= crashed、
/// am_kill の理由 <c>stop …</c> = 閉じた(StateScope の印があれば closed、無ければ exited)、am_proc_died だけ = crashed(予期しない終わり)。
/// 当てはまる行が無ければ null(まだ決められない)。
/// </summary>
public static class AndroidDeath
{
    private static readonly Regex Line = new(@"\b(am_crash|am_kill|am_proc_died)\s*:\s*\[(.*)\]\s*$", RegexOptions.Compiled);

    public static (string? State, string? Reason) Classify(IEnumerable<string> lines, int pid, bool closedByUs)
    {
        bool crash = false, stop = false, died = false, afterError = false;
        foreach (var raw in lines)
        {
            var m = Line.Match(raw);
            if (!m.Success) continue;
            var f = m.Groups[2].Value.Split(',');
            // am_crash: [pid, user, name, ...]、am_kill: [user, pid, name, adj, reason]、am_proc_died: [user, pid, name, ...]
            int at = m.Groups[1].Value == "am_crash" ? 0 : 1;
            if (f.Length <= at || !int.TryParse(f[at].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) || p != pid) continue;
            switch (m.Groups[1].Value)
            {
                case "am_crash": crash = true; break;
                case "am_kill":
                    string why = f.Length >= 5 ? string.Join(",", f[4..]).Trim() : "";
                    if (why.StartsWith("stop ", StringComparison.Ordinal)) stop = true;
                    else if (why.Contains("user request after error", StringComparison.Ordinal)) afterError = true;
                    break;
                default: died = true; break;
            }
        }
        if (crash) return ("crashed", "crash");
        if (afterError) return ("crashed", "closed from the error dialog (ANR)");
        if (stop) return closedByUs ? ("closed", "force-stop") : ("exited", "stopped by another client");
        if (died) return ("crashed", "died without crash record");
        return (null, null);
    }
}

/// <summary>
/// 読み取りの計画(検討 §9.1、Q-7、[仮案-94]): 窓の一覧は毎周期。参照要素の値は、窓が変わった・変化のイベントが来た・前の読みから 1 秒、
/// 前の読みが失敗した、のどれかのときだけ読み直す。
/// </summary>
public sealed class AndroidReadPlan
{
    public static readonly TimeSpan SafetyInterval = TimeSpan.FromSeconds(1);
    /// <summary>
    /// 窓の一覧の印が変わってからこの間は、毎周期読み直す(1.63C)。画面の移り変わり(戻る・開く)の途中は、
    /// 新しい画面の要素がまだ読めないことがあり、次のイベントか 1 秒後まで古い値のまま残った(API 33 の back の直後に 0.7 秒の未定義)。
    /// </summary>
    public static readonly TimeSpan FollowUp = TimeSpan.FromSeconds(1);
    private string? _signature;
    private long _seq = -1;
    private TimeSpan? _lastRead;
    private TimeSpan? _changedAt;
    private bool _failed;

    public bool ShouldRead(BridgeSnapshot s, TimeSpan now) =>
        _failed || _lastRead is not { } last || now - last >= SafetyInterval || AndroidWindows.Signature(s) != _signature || s.EventSeq != _seq
        || InFollowUp(now);

    /// <summary>窓の一覧の印が変わってから <see cref="FollowUp"/> の間か。</summary>
    public bool InFollowUp(TimeSpan now) => _changedAt is { } c && now - c < FollowUp;

    /// <summary>最後に窓の一覧の印が変わった時刻(記録用)。</summary>
    public TimeSpan? ChangedAt => _changedAt;

    public void Read(BridgeSnapshot s, TimeSpan now, bool ok)
    {
        var sig = AndroidWindows.Signature(s);
        if (_signature is not null && sig != _signature) _changedAt = now;
        _signature = sig;
        _seq = s.EventSeq;
        _lastRead = now;
        _failed = !ok;
    }

    public void Reset() { _signature = null; _seq = -1; _lastRead = null; _changedAt = null; _failed = false; }
}
