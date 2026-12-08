namespace StateScope.Core.Judging;

/// <summary>
/// トップレベルの窓の種類を、窓のスタイルから決める(1.38A、W-8、spec 03 §3.1.1、[仮案-68])。OS に依らない純粋関数。
/// </summary>
public static class WindowKinds
{
    public const long WsPopup = 0x80000000L;
    public const long WsExToolWindow = 0x00000080L;
    public const long WsExNoActivate = 0x08000000L;

    /// <summary>
    /// ポップアップの窓か: <c>WS_POPUP</c> と <c>WS_EX_TOOLWINDOW</c> と <c>WS_EX_NOACTIVATE</c> をすべて持つ。
    /// WPF の Popup が作る窓(コンボの一覧・子メニュー・DatePicker のカレンダー・Popup・ツールチップ)が当たる。
    /// 題名の無いダイアログ・枠の無い窓(WindowStyle=None)は NOACTIVATE を持たないので当たらない(S-9 で測った)。
    /// </summary>
    public static bool IsPopup(long style, long exStyle) =>
        (style & WsPopup) != 0 && (exStyle & WsExToolWindow) != 0 && (exStyle & WsExNoActivate) != 0;
}
