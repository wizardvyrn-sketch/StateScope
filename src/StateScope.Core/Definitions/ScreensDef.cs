namespace StateScope.Core.Definitions;

/// <summary>
/// screens/&lt;端末&gt;.yaml: 画面判定ルール、ダイアログの名前づけ、参照要素の探し方(concept §6, 2.3-2)。
/// </summary>
public sealed class ScreensDef
{
    public int Schema { get; set; }

    /// <summary>この定義を使う論理端末。</summary>
    public string Terminal { get; set; } = "";

    /// <summary>
    /// 主ウィンドウの選び方(1.36A、X-2、uia)。書かなければ、対象のプロセスの持ち主の無い表示中の窓のうち、題名のあるもの、無ければ題名の無いもの。
    /// 書くと、当てはまる窓だけを主ウィンドウにする(起動し直した後の確認窓など、当てはまらない窓はダイアログとして記録する)。
    /// </summary>
    public MainWindowRule? Main { get; set; }

    /// <summary>画面判定ルール。上から順に調べ、最初に当てはまったものを画面 ID にする。プローブの申告が優先。</summary>
    public List<ScreenRule> Screens { get; set; } = new();

    /// <summary>ダイアログの名前づけ。当てはまらないダイアログはタイトルをそのまま ID にする。</summary>
    public List<DialogRule> Dialogs { get; set; } = new();

    /// <summary>
    /// 参照要素の探し方。キーはモデルの「要素」名。書かない要素は、キーをそのまま
    /// AutomationId(uia)/ data-testid か id(web)として探す。
    /// </summary>
    public Dictionary<string, ElementDef> Elements { get; set; } = new();

    /// <summary>全ての文字列の値にかけるマスク。既定は datetime と guid([仮案-08])。空のリストで無効。</summary>
    public List<string>? Masks { get; set; }
}

public sealed class ScreenRule
{
    public string Id { get; set; } = "";

    /// <summary>ウィンドウ(web はページ)のタイトルの正規表現。</summary>
    public string? Title { get; set; }

    /// <summary>URL の正規表現(web)。</summary>
    public string? Url { get; set; }

    /// <summary>存在しなければならない要素。</summary>
    public List<string> Exists { get; set; } = new();
}

/// <summary>主ウィンドウの見分け方(1.36A、X-2)。書いた条件をすべて満たす窓。</summary>
public sealed class MainWindowRule
{
    /// <summary>窓の題名の正規表現(題名の無い窓は空文字で比べる)。</summary>
    public string? Title { get; set; }

    /// <summary>窓のクラス名の正規表現(WPF は <c>HwndWrapper\[…</c>、WinForms は <c>WindowsForms10\.Window</c>…)。</summary>
    public string? Class { get; set; }
}

public sealed class DialogRule
{
    public string Id { get; set; } = "";

    /// <summary>ダイアログのタイトル(web は表示文)の正規表現。</summary>
    public string Title { get; set; } = "";
}

public sealed class ElementDef
{
    /// <summary>AutomationId(uia)。</summary>
    public string? Id { get; set; }

    /// <summary>Name(uia。AutomationId が無いときの代わり)。</summary>
    public string? Name { get; set; }

    /// <summary>親要素の AutomationId の並び。書くと、その経路を Children でたどって探す([仮案-05])。</summary>
    public List<string>? Path { get; set; }

    /// <summary>CSS セレクタ(web)。</summary>
    public string? Css { get; set; }

    /// <summary>
    /// 当たったすべての要素(1.19A、G-1、web): items は各要素の文字の一覧、count は当たった数、exists はどれかが見えるか。
    /// ほかの属性は最初の要素。入れ子の行の一覧を条件で絞る(赤い札の行の名前: <c>a.item:has(.badge.bg-danger) .name</c>)。
    /// 1.26A: uia では id / name に当たるすべての子孫。path を書くと、経路の各段を子孫としてたどった入れ物の下だけ([仮案-52])。
    /// </summary>
    public bool All { get; set; }

    /// <summary>この要素の値にかけるマスク(datetime / guid / digits)。</summary>
    public List<string>? Mask { get; set; }
}
