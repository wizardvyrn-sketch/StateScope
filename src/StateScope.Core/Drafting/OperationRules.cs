namespace StateScope.Core.Drafting;

/// <summary>
/// 人の操作のイベント 1 件(記録の <c>operation</c>、03 §3.2)。At はホストの時刻に直したもの。
/// Kind: UIA の invoked / selected / value / toggle / isSelected / expand、WinEvents の we:state / we:value / we:selection / we:name / we:focus / we:dialogStart / we:dialogEnd。
/// </summary>
public sealed record Operation(DateTimeOffset At, string Terminal, string Kind, string Element, string Control, string Name, string Value, string Owner);

/// <summary>下書きの 1 行: 操作(Action が click / type / select)か注記(Comment だけ)。ByName = AutomationId が無く Name で指した。</summary>
public sealed record DraftItem(DateTimeOffset At, string Terminal, string? Action, string? Element, string? Text, string? Comment, bool ByName = false)
{
    public bool IsAction => Action is not null;
}

/// <summary>
/// 操作のイベントから手順へ(1.48A、spec 06 §6.8 の表、[仮案-83])。1 つの端末のイベントを受け、時刻の順に規則を当てる。
/// S-12 で確かめた WPF・WinForms の形: 続く値の変化は 1 つの type、WPF のボタンは Invoked(300 ms 以内の重複はまとめる)、
/// WinForms のボタンは名前の変化、チェックは CHECKED の変わり目、コンボは閉じたときの最後の値、ダイアログのボタンは PRESSED か最後のフォーカス。
/// </summary>
public static class OperationRules
{
    private const int Pressed = 0x8, Checked = 0x10;
    private static readonly TimeSpan InvokeDuplicate = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ClickAfterDialog = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ButtonFocusWindow = TimeSpan.FromSeconds(2);

    public static List<DraftItem> Steps(IEnumerable<Operation> operations)
    {
        var evs = operations.OrderBy(e => e.At).ToList();
        // コンボ(どちらの経路でも): その項目の選択は手順にしない(開いた一覧でマウスを動かすだけで選択が変わる)
        var combos = evs.Where(e => IsCombo(e) && e.Element.Length > 0).Select(e => e.Element).ToHashSet(StringComparer.Ordinal);
        var items = new List<DraftItem>();
        bool inDialog = false;
        DateTimeOffset dialogAt = DateTimeOffset.MinValue;
        string? pressed = null, focusedInDialog = null;
        Operation? typing = null;
        (Operation First, string Element, string? Value)? combo = null;
        var lastInvoked = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var lastCheck = new Dictionary<string, bool>(StringComparer.Ordinal);
        Operation? focusedButton = null;

        void Add(DraftItem it)
        {
            if (items.Count > 0 && Same(items[^1], it)) return;
            items.Add(it);
        }
        void Flush()
        {
            if (typing is { } t) Add(new DraftItem(t.At, t.Terminal, "type", t.Element, t.Value, null));
            if (combo is { } c && c.Value is not null) Add(new DraftItem(c.First.At, c.First.Terminal, "select", c.Element, c.Value, null));
            typing = null;
            combo = null;
        }

        foreach (var ev in evs)
        {
            var e = ev;
            string key = e.Element.Length > 0 ? e.Element : e.Owner;
            // コンボ: 最後の項目(選んだ項目の名前か、コンボ自身の値)を覚え、閉じたときか次の手順の前に 1 つの select にする
            if (combos.Contains(key) && e.Kind is "selected" or "we:selection" or "value" or "we:value" or "isSelected" or "expand")
            {
                if (combo is null || combo.Value.Element != key) { Flush(); combo = (e, key, null); }
                if (e.Kind is "selected" or "we:selection" && e.Control is "ListItem" or "role 34") combo = combo.Value with { Value = e.Name };
                if (e.Kind is "value" or "we:value" && e.Value.Length > 0) combo = combo.Value with { Value = e.Value };
                if (e.Kind == "expand" && e.Value == "0") Flush();
                continue;
            }
            // 文字: 1 文字ごとに値の変化が出る(両方の経路) → 最後の値で 1 つの type
            if (e.Kind is "value" or "we:value" && e.Element.Length > 0)
            {
                if (typing is null || typing.Element != e.Element) Flush();
                typing = typing is null ? e : typing with { Value = e.Value };
                continue;
            }
            if (e.Kind == "focus" && e.Control == "Button") { focusedButton = e; continue; }
            // WPF: 押すと画面から消えるボタン(画面の切り替え)は、Invoked の送り主が窓になる(1.48A、サンプルの受付)。
            // 人が押すときは直前にそのボタンへフォーカスが移るので、2 秒以内にフォーカスのあったボタンのクリックとみなす
            if (e.Kind == "invoked" && e.Control is not "Button" && e.Element.Length == 0)
            {
                if (focusedButton is { } fb && e.At - fb.At < ButtonFocusWindow) e = fb with { At = e.At, Kind = "invoked" };
                else
                {
                    Flush();
                    Add(new DraftItem(e.At, e.Terminal, null, null, null, $"a button was pressed but cannot be identified (it left the screen; window '{e.Name}')"));
                    continue;
                }
            }
            // WPF: ダイアログを開くボタンの 1 回の押下で Invoked が 1〜3 回届いた(S-12)
            if (e.Kind == "invoked")
            {
                var k = e.Element + "|" + e.Name;
                bool dup = lastInvoked.TryGetValue(k, out var t0) && e.At - t0 < InvokeDuplicate;
                lastInvoked[k] = e.At;
                if (dup) continue;
            }
            if (e.Kind == "we:dialogStart") { inDialog = true; pressed = null; focusedInDialog = null; dialogAt = e.At; }
            if (inDialog && e.Control == "role 43")
            {
                // 標準のダイアログ(#32770)のボタン: マウスと Space は PRESSED。Enter では出ないので最後にフォーカスのあったボタンを覚える
                if (e.Kind == "we:state" && HasBit(e.Value, Pressed)) { pressed = e.Name; continue; }
                if (e.Kind == "we:focus" && e.Name.Length > 0) { focusedInDialog = e.Name; continue; }
            }

            DraftItem? it = e.Kind switch
            {
                "invoked" when e.Control == "Button" => Click(e),
                // WinForms: Button.OnClick がアクセシビリティ向けに名前の変化を出す(マウス・Space・Enter・Invoke のどれでも)
                "we:name" when e.Control == "role 43" && e.Element.Length > 0 && !inDialog => Click(e),
                "toggle" when e.Value.Length > 0 => Click(e),
                "selected" when e.Control is "ListItem" or "DataItem" && e.Owner.Length > 0 => new DraftItem(e.At, e.Terminal, "select", e.Owner, e.Name, null),
                "isSelected" when e.Control == "RadioButton" && e.Value == "True" => Click(e),
                "selected" when e.Control == "RadioButton" => Click(e),
                // WinForms(WinEvents): チェックは CHECKED の変わり目(押した瞬間の PRESSED つきは捨てる)、ラジオは CHECKED になった、一覧の項目の選択
                "we:state" when e.Control == "role 44" && e.Element.Length > 0 && !HasBit(e.Value, Pressed) && CheckChanged(lastCheck, e) => Click(e),
                "we:state" when e.Control == "role 45" && e.Element.Length > 0 && !HasBit(e.Value, Pressed) && HasBit(e.Value, Checked) => Click(e),
                "we:selection" when e.Control == "role 34" && e.Owner.Length > 0 => new DraftItem(e.At, e.Terminal, "select", e.Owner, e.Name, null),
                "we:dialogStart" => Note(e, $"dialog opened: '{e.Name}'"),
                "we:dialogEnd" => Note(e, pressed is not null ? $"dialog closed with '{pressed}'"
                    : focusedInDialog is not null ? $"dialog closed (focused button '{focusedInDialog}': Enter, or Esc / the close box)"
                    : "dialog closed (button unknown)"),
                _ => null,
            };
            if (e.Kind == "we:dialogEnd") inDialog = false;
            if (it is null) continue;
            Flush();
            // ダイアログを開いたクリックは、ダイアログの開始より数 ms 遅れて届くことがある: クリックを前に置く
            if (it.Action == "click" && items.Count > 0 && items[^1].Comment?.StartsWith("dialog opened", StringComparison.Ordinal) == true && e.At - dialogAt < ClickAfterDialog)
            {
                if (!(items.Count > 1 && Same(items[^2], it))) items.Insert(items.Count - 1, it with { At = items[^1].At });
                continue;
            }
            Add(it);
        }
        Flush();
        return items;
    }

    private static DraftItem Click(Operation e) =>
        e.Element.Length > 0 && !e.Element.All(char.IsDigit)
            ? new DraftItem(e.At, e.Terminal, "click", e.Element, null, null)
            : new DraftItem(e.At, e.Terminal, "click", e.Name, null, null, ByName: true);

    private static DraftItem Note(Operation e, string text) => new(e.At, e.Terminal, null, null, null, text);

    private static bool Same(DraftItem a, DraftItem b) =>
        a.Action == b.Action && a.Element == b.Element && a.Text == b.Text && a.Comment == b.Comment && a.ByName == b.ByName;

    private static bool IsCombo(Operation e) => e.Control is "ComboBox" or "role 46";

    private static bool CheckChanged(Dictionary<string, bool> last, Operation e)
    {
        bool now = HasBit(e.Value, Checked);
        bool changed = !last.TryGetValue(e.Element, out var before) || before != now;
        last[e.Element] = now;
        return changed;
    }

    /// <summary>WinEvents の状態の値 <c>state=0x…</c> にそのビットがあるか。</summary>
    public static bool HasBit(string value, int bit) =>
        value.StartsWith("state=0x", StringComparison.Ordinal)
        && int.TryParse(value.AsSpan(8), System.Globalization.NumberStyles.HexNumber, null, out var v) && (v & bit) != 0;
}
