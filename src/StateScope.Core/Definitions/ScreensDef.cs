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

    /// <summary>1.62A(android): 前面の Activity のクラス名の正規表現(橋渡しの窓の一覧の activity)。</summary>
    public string? Activity { get; set; }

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
    public string? Title { get; set; }

    /// <summary>窓のクラス名の正規表現(1.37A、X-3、uia。標準のダイアログは <c>#32770</c>)。</summary>
    public string? Class { get; set; }

    /// <summary>本文の正規表現(1.37A、X-3、uia。窓の子の Win32 の Static の文字を空白でつないだもの)。</summary>
    public string? Text { get; set; }
}

public sealed class ElementDef
{
    /// <summary>AutomationId(uia)。1.69A: web では HTML の id(css があればそちら)。</summary>
    public string? Id { get; set; }

    /// <summary>Name(uia。AutomationId が無いときの代わり)。</summary>
    public string? Name { get; set; }

    /// <summary>親要素の AutomationId の並び。書くと、その経路を Children でたどって探す([仮案-05])。</summary>
    public List<string>? Path { get; set; }

    /// <summary>CSS セレクタ(web)。</summary>
    public string? Css { get; set; }

    /// <summary>
    /// 1.69A([仮案-102]): web での探し方。css が無ければ id を HTML の id として使う(窓の中の Web 画面では、HTML の id が AutomationId になる。
    /// 同じ screens を窓とブラウザーの両方に使える)。どちらも無ければ null(要素の名前を data-testid か id として探す)。
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string? WebSelector => Css ?? (Id is null ? null : $"[id=\"{Id.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"]");

    /// <summary>
    /// 当たったすべての要素(1.19A、G-1、web): items は各要素の文字の一覧、count は当たった数、exists はどれかが見えるか。
    /// ほかの属性は最初の要素。入れ子の行の一覧を条件で絞る(赤い札の行の名前: <c>a.item:has(.badge.bg-danger) .name</c>)。
    /// 1.26A: uia では id / name に当たるすべての子孫。path を書くと、経路の各段を子孫としてたどった入れ物の下だけ([仮案-52])。
    /// </summary>
    public bool All { get; set; }

    /// <summary>この要素の値にかけるマスク(datetime / guid / digits)。</summary>
    public List<string>? Mask { get; set; }

    /// <summary>
    /// ダイアログの規則の ID(1.37A、X-4、uia)。主ウィンドウの下でなく、その ID に当たるダイアログの窓の下を探す
    /// (持ち主の無いダイアログの中の要素は主ウィンドウの下に無い、S-8)。
    /// </summary>
    public string? In { get; set; }

    /// <summary>
    /// 標準のダイアログ(#32770)のボタンの ID(1.37A、X-10、uia、<see cref="In"/> と組)。UIA でなく Win32 で読み(exists / enabled / text)、
    /// WM_COMMAND を送って押す。端末の win32Dialogs が要る([仮案-66])。
    /// </summary>
    public int? Button { get; set; }

    /// <summary>
    /// 1.40A(W-9、uia): <c>text</c> で、項目(一覧・コンボ・表・ツリー)の名前を項目の Name でなく中の最初の文字の要素(Text)の Name にする。
    /// オブジェクトにバインドした項目の Name は ToString() になるため(S-9)。items / selected / selectedItems / 選択の value と select の探し方に効く([仮案-72])。
    /// </summary>
    public string? ItemName { get; set; }

    /// <summary>1.40A(W-10、uia): id / name / path で指した表(Grid パターン)の中のセル 1 つ([仮案-73])。</summary>
    public CellDef? Cell { get; set; }

    /// <summary>
    /// 1.62A(android、検討の Q-8): click で、要素そのものが押せないときに押せる祖先へ上らない(既定は 3 段まで上り、結果に viaAncestor を書く)。
    /// </summary>
    public bool Exact { get; set; }

    /// <summary>1.68A: 表のセルの行だけを変えた写し。</summary>
    public ElementDef WithRow(string row)
    {
        var c = (ElementDef)MemberwiseClone();
        c.Cell = new CellDef { Row = row, Column = Cell?.Column ?? "" };
        return c;
    }
}

/// <summary>
/// 表のセルの指し方(1.40A、W-10)。行・列とも、0 からの番号か名前(行は項目の名前、列は見出しの文字)。
/// 1.68A: 行は条件でも書ける(<c>row: { column: 番号, equal: A0001 }</c> / <c>{ selected: true }</c>。<see cref="ItemPick"/> の文字で持つ)。
/// 行を書かない要素は、ステップの do の <c>row</c> で行を決めて操作する(行ごとのボタンなど。値は読まない)。web では &lt;table&gt; と role=grid / table。
/// </summary>
public sealed class CellDef
{
    public string Row { get; set; } = "";
    public string Column { get; set; } = "";
}
