using System.Runtime.InteropServices;
using System.Text;

namespace StateScope.Agent;

/// <summary>
/// 標準のダイアログ(#32770)を Win32 だけで読み・押す(1.37A、X-9 / X-10、03 §3.1.3・§3.1.4、決定 2.7-6)。
/// UIA を通さないので、対象の UIA が止まっている間(UIA の呼び出しの中で開いたモーダル)も使える(S-8)。
/// 押すのは <see cref="Press"/> だけで、ボタンへの WM_COMMAND の PostMessage(キー入力・マウスの偽装、フォーカスの移動はしない)。
/// </summary>
static class Win32Dialogs
{
    public const string DialogClass = "#32770";
    private const uint WmCommand = 0x0111;

    /// <summary>窓の子の1つ。</summary>
    public sealed record Child(IntPtr Handle, string ClassName, int Id, string Text, bool Enabled, bool Visible);

    /// <summary>子の窓(孫も含む、EnumChildWindows の順)。</summary>
    public static List<Child> Children(IntPtr dialog)
    {
        var list = new List<Child>();
        EnumChildWindows(dialog, (h, _) =>
        {
            list.Add(new Child(h, ClassOf(h), GetDlgCtrlID(h), TextOf(h), IsWindowEnabled(h), IsWindowVisible(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>本文: 子の Static の文字を空白でつないだもの(標準のダイアログ・MessageBox の本文。WPF で作った窓には無いので空)。</summary>
    public static string BodyText(IntPtr dialog) =>
        string.Join(" ", Children(dialog).Where(c => c.ClassName == "Static" && c.Visible && c.Text.Length > 0).Select(c => c.Text.Trim()));

    /// <summary>標準のダイアログのボタン(クラス Button、その ID)。無ければ null。</summary>
    public static Child? Button(IntPtr dialog, int id) =>
        ClassOf(dialog) == DialogClass ? Children(dialog).FirstOrDefault(c => c.ClassName == "Button" && c.Id == id) : null;

    /// <summary>
    /// ボタンを押す: 確かめてから <c>PostMessage(ダイアログ, WM_COMMAND, ID(BN_CLICKED), ボタン)</c>。
    /// 確かめること: ダイアログが <paramref name="pid"/> のプロセスの窓、クラスが #32770、ボタンが見えて押せる。
    /// </summary>
    public static void Press(IntPtr dialog, int pid, int id, string key)
    {
        GetWindowThreadProcessId(dialog, out uint owner);
        if (owner != pid) throw new InvalidOperationException($"element {key} does not belong to the target application");
        if (ClassOf(dialog) != DialogClass) throw new InvalidOperationException($"element {key}: the dialog is not a standard dialog (#32770)");
        var b = Button(dialog, id) ?? throw new InvalidOperationException($"element not found: {key} (no button {id} in the dialog)");
        if (!b.Visible || !b.Enabled) throw new InvalidOperationException($"element not enabled: {key}");
        // wParam: 下位 = ID、上位 = 通知コード BN_CLICKED(0)
        if (!PostMessage(dialog, WmCommand, (IntPtr)(id & 0xFFFF), b.Handle))
            throw new InvalidOperationException($"could not post to the dialog for {key} (error {Marshal.GetLastWin32Error()})");
    }

    /// <summary>窓の短い記述(記録・応答の window): <c>"題名" クラス "本文の先頭 80 字"</c>。</summary>
    public static string Describe(IntPtr hwnd)
    {
        var title = ProcessHost.Title(hwnd);
        var cls = ClassOf(hwnd);
        var body = cls == DialogClass ? BodyText(hwnd) : "";
        if (body.Length > 80) body = body[..80] + "…";
        return $"\"{title}\" {cls}" + (body.Length > 0 ? $" \"{body}\"" : "");
    }

    public static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }
    private static string TextOf(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
