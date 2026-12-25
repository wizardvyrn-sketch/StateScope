namespace StateScope.Core.Definitions;

/// <summary>
/// model/*.yaml: あるべき状態モデル(concept §6.1)。端末別の状態、禁止状態、端末間の制約。
/// 複数のファイルに分けてよい(端末が重複したらエラー)。
/// </summary>
public sealed class ModelDef
{
    public int Schema { get; set; }

    public Dictionary<string, TerminalModel> Terminals { get; set; } = new();

    public List<ConstraintDef> Constraints { get; set; } = new();

    /// <summary>一致の規則(1.6A): 2つの値が、変わってから settle の間に一致しなければ違反。</summary>
    public List<AgreementDef> Agreements { get; set; } = new();

    /// <summary>起きてはいけない組み合わせ(1.65A): 端末をまたいだ値・状態・出来事の条件。当てはまったら不合格(forbidden)。</summary>
    public List<NeverDef> Never { get; set; } = new();

    public ModelSettings? Settings { get; set; }
}

/// <summary>
/// 起きてはいけない組み合わせ(1.65A、[仮案-98])。端末ごとの forbidden と違い、複数の端末の値を同じ時点で見る。
/// 書いた条件(<see cref="When"/>・<see cref="States"/>・<see cref="Event"/>)がすべて同時に成り立ち、<see cref="For"/> 以上続いたら違反。
/// 「〜の後 n 秒以内に」は制約(constraints)、「いつも同じ」は一致の規則(agreements)に書く。
/// </summary>
public sealed class NeverDef
{
    public string Name { get; set; } = "";

    /// <summary>「端末.要素.属性」→ 条件(すべて)。止まっている端末を条件にするときは <c>端末.process.state</c>。</summary>
    public Dictionary<string, ExpectValue>? When { get; set; }

    /// <summary>端末 → その端末がいる状態(すべて)。</summary>
    public Dictionary<string, string>? States { get; set; }

    /// <summary>「端末.出来事」(モデルの events)。この出来事が起きた時点で、ほかの条件が成り立っていたら違反(for は書かない)。</summary>
    public string? Event { get; set; }

    /// <summary>これより短いものは数えない。既定は、端末が 2 つ以上なら 500ms、1 つなら 0。</summary>
    public string? For { get; set; }

    /// <summary>ふだんは効かせず、シナリオの setup.never かステップの never で on にしたときだけ見る。</summary>
    public bool Off { get; set; }
}

public sealed class ModelSettings
{
    /// <summary>
    /// どの状態にも当てはまらない時間がこれ以上続いたら「未定義の状態」とする。画面の切り替わり途中の
    /// 一瞬の組み合わせを要確認にしないため。既定 500ms([仮案-09])。
    /// </summary>
    public string? UndefinedSettle { get; set; }

    /// <summary>
    /// 出来事が起きてからホストに届くまでの遅れの見込み(ログは 0.1 秒ごとに読む、など)。出来事をきっかけにする制約は、
    /// きっかけの時点からこの分だけさかのぼって相手の状態を見る。既定 500ms(1.5A、[仮案-36])。
    /// </summary>
    public string? EventLag { get; set; }

    /// <summary>
    /// 一瞬だけの値とみなす長さ(1.6A)。一覧の作り直しで一瞬空になる、など。一覧の増減(adds / removes)はこれ以上続いた値どうしで比べ、
    /// 禁止状態がこれより短く途切れて同じ中身で戻ったものは同じ発生の続きとみなす。既定 300ms([仮案-38])。
    /// </summary>
    public string? TransientSettle { get; set; }

    /// <summary>
    /// シナリオの最後のステップの後、期限の残る制約(きっかけは起きたが、まだ満たされず期限も来ていないもの)を待つ時間の上限(1.11A、G-5)。
    /// 満たされるか期限が来たら、上限より前でも終わる。上限で打ち切ると、その制約は要確認(constraint-open)。"0s" で待たない。既定 30s([仮案-48])。
    /// </summary>
    public string? DeadlineWait { get; set; }

    /// <summary>
    /// 到達の giveUpAfter の既定(1.35A、U-2(B))。既定は無し(within まで待つ)。値が遅れて揃う画面では早く止まりすぎるので opt-in。
    /// </summary>
    public string? ReachGiveUpAfter { get; set; }

    /// <summary>
    /// 操作の前の待ちの上限(1.36A、X-5、[仮案-59]): 操作する要素が見つかり押せる(enabled)ようになるまで、この時間まで待ってから操作する。
    /// 起動の直後など、窓は出たがまだ押せない間に操作して中断するのを防ぐ(固定の wait を書かずにすむ)。"0s" で待たない。既定 3s(Web の端末の操作と同じ)。
    /// </summary>
    public string? ActWait { get; set; }

    /// <summary>
    /// 起動中とみなす長さの上限(1.36A、X-1、[仮案-60])。画面を持つ端末は、プロセスが動き出してから最初の画面を認識するまでを「起動中」とし、
    /// 未定義の状態・一致の規則・制約の相手として扱わない。画面を認識しないままこの時間がたったら起動中を終える(その後は未定義として出る)。既定 10s。
    /// </summary>
    public string? StartupGrace { get; set; }
}

public sealed class TerminalModel
{
    /// <summary>状態。上から順に調べ、最初に当てはまったものをその時点の状態にする。</summary>
    public Dictionary<string, StateDef> States { get; set; } = new();

    /// <summary>途中でも検出する禁止状態(concept §8)。</summary>
    public List<ForbiddenDef> Forbidden { get; set; } = new();

    /// <summary>
    /// 出来事(1.5A): ログの行やプローブの申告を、名前と値(捕まえた値)を持つ「起きたこと」にする。
    /// 端末間の制約のきっかけ・相手、禁止状態に使える。ログの出来事は判定のときに記録のログの行から作る(再判定で直せる)。
    /// </summary>
    public Dictionary<string, EventDef> Events { get; set; } = new();

    /// <summary>
    /// ダイアログの扱い(1.45A、D-1、spec 04 §4.3): ダイアログの ID(screens の dialogs)→ 出たときの扱い。書かないダイアログは今までどおり
    /// (シナリオが扱い、予期しなければ未定義の状態)。シナリオの setup.dialogs とステップの dialogs で上書きする。
    /// </summary>
    public Dictionary<string, DialogHandleDef> Dialogs { get; set; } = new();
}

/// <summary>
/// ダイアログの扱い(1.45A、D-1)。YAML では <c>allow</c> / <c>off</c> の 1 語か、<c>{ wait: 30s }</c> / <c>{ do: { click: … }, max: 3 }</c> の形。
/// </summary>
public sealed class DialogHandleDef
{
    /// <summary>自分で閉じるのを待つ上限。閉じるまで操作と到達の待ちを延ばし、超えたら指摘。</summary>
    public string? Wait { get; set; }

    /// <summary>開いたら答える操作(click / type / select / probe)。答えるのはホスト。</summary>
    public ActionDef? Do { get; set; }

    /// <summary>do のダイアログが 1 シナリオで出てよい回数(既定 5)。超えたら答えず指摘。</summary>
    public int? Max { get; set; }

    /// <summary>出てもよい(何もしない)。</summary>
    public bool Allow { get; set; }

    /// <summary>上書きで扱いを無くす(シナリオ・ステップだけ)。</summary>
    public bool Off { get; set; }

    /// <summary>wait / do / allow / off、どれも無ければ null。</summary>
    public string? KindOf() => Off ? "off" : Wait is not null ? "wait" : Do is not null ? "do" : Allow ? "allow" : null;
}

/// <summary>出来事の定義。<c>log</c> か <c>probe</c> のどちらか1つ。</summary>
public sealed class EventDef
{
    /// <summary>ログの行(adapter: log の端末)。パターンの名前付きグループ(<c>(?&lt;num&gt;...)</c>)が出来事の値になる。</summary>
    public LogMatchDef? Log { get; set; }

    /// <summary>プローブの出来事の名前(<c>StateProbe.Event("ticket.issued", ...)</c>)。申告した値が出来事の値になる。</summary>
    public string? Probe { get; set; }
}

public sealed class StateDef
{
    /// <summary>画面 ID。書かなければ問わない。</summary>
    public string? Screen { get; set; }

    /// <summary>ダイアログ ID。書かなければ「ダイアログが無い」ことを求める。<c>"*"</c> で問わない。</summary>
    public string? Dialog { get; set; }

    /// <summary>「要素.属性」→ 期待値。</summary>
    public Dictionary<string, ExpectValue> Expect { get; set; } = new();

    /// <summary>この状態でできる操作(自動の探索が選ぶ候補。1.8A、ロードマップ C-1)。判定には使わない。</summary>
    public List<ExploreActionDef> Actions { get; set; } = new();
}

/// <summary>
/// 自動の探索の操作の候補(1.8A)。type → select → click の順に行う。入力の値は候補から乱数の種で選ぶ。
/// </summary>
public sealed class ExploreActionDef
{
    /// <summary>レポートと網羅の一覧に出す名前。省略時は操作から作る。</summary>
    public string? Name { get; set; }

    /// <summary>要素 → 入力する値の候補。</summary>
    public Dictionary<string, InputDef>? Type { get; set; }

    /// <summary>要素 → 選ぶ項目の候補。</summary>
    public Dictionary<string, InputDef>? Select { get; set; }

    /// <summary>最後に押す要素。</summary>
    public string? Click { get; set; }

    /// <summary>選ばれやすさ(既定 1)。</summary>
    public double Weight { get; set; } = 1;

    /// <summary>1.20A(G-12): この操作の後、この時間は次の操作をしない(探索の quiet の後に保つ)。ステップの <c>hold</c> になる。</summary>
    public string? Hold { get; set; }

    /// <summary>1.24A(P-6): Web の端末で、この URL(またはパス)へ行く。単独で書く(シナリオの do の goto と同じ)。</summary>
    public string? Goto { get; set; }

    /// <summary>1.24A(P-6): Web の端末で、ページを読み直す。単独で書く。</summary>
    public bool Reload { get; set; }
}

/// <summary>入力の値の候補。<c>values</c>(決まった値)か <c>from</c>(今の値「端末.要素.属性」。一覧なら項目の1つ)。</summary>
public sealed class InputDef
{
    public List<string>? Values { get; set; }

    /// <summary>今の値から選ぶ(例: admin.lstWaiting.items の番号の1つ)。値が無い・空の一覧なら、その操作は今は選べない。</summary>
    public string? From { get; set; }
}

public sealed class ForbiddenDef
{
    /// <summary>このダイアログが出たら禁止(正規表現ではなく ID の一致)。</summary>
    public string? Dialog { get; set; }

    /// <summary>プロセスの状態(crashed / exited)。</summary>
    public string? Process { get; set; }

    /// <summary>この画面に入ったら禁止。</summary>
    public string? Screen { get; set; }

    /// <summary>この値の組み合わせになったら禁止(すべて当てはまったとき)。</summary>
    public Dictionary<string, ExpectValue>? Expect { get; set; }

    /// <summary>ログの行(adapter: log の端末)。</summary>
    public LogMatchDef? Log { get; set; }

    /// <summary>この出来事(同じ端末の events の名前)が起きたら禁止(1.5A)。</summary>
    public string? Event { get; set; }

    /// <summary>
    /// 状態ごとの禁止(1.17A、G-10): その端末がこの状態のどれかにいるときだけ禁止にする。状態は、その時点で当てはまった状態、
    /// 無ければ(ダイアログが出ている間など)直前に当てはまった状態。dialog / screen / expect / process に書ける。
    /// 例: エラーの知らせ(toast)は監視の異常の知らせにも使われるので、端末全体では禁止にできないが、追加の画面では禁止にする。
    /// </summary>
    public List<string>? In { get; set; }

    /// <summary>レポートに出す名前。</summary>
    public string? Name { get; set; }
}

public sealed class LogMatchDef
{
    /// <summary>この重さ以上(Trace &lt; Debug &lt; Information &lt; Warning &lt; Error &lt; Critical)。</summary>
    public string? Level { get; set; }

    /// <summary>メッセージの正規表現。</summary>
    public string? Pattern { get; set; }
}

/// <summary>端末間の制約(K-5, 2.4-4)。時間は秒単位で判定する。</summary>
public sealed class ConstraintDef
{
    public string Name { get; set; } = "";

    public ConstraintWhen When { get; set; } = new();

    public ConstraintThen Then { get; set; } = new();

    public ConstraintData? Data { get; set; }
}

/// <summary>きっかけ。<c>enters</c> / <c>changes</c> / <c>event</c> のどれか1つ。</summary>
public sealed class ConstraintWhen
{
    public string Terminal { get; set; } = "";

    /// <summary>この状態に入ったとき(直前は別の状態)。</summary>
    public string? Enters { get; set; }

    /// <summary>この「要素.属性」の値が変わったとき(新しい値が null でないとき。1.5A、[仮案-22] の第2段階)。</summary>
    public string? Changes { get; set; }

    /// <summary>この出来事(端末の events の名前)が起きたとき(1.5A)。</summary>
    public string? Event { get; set; }

    /// <summary>このリストに項目が増えたとき(増えた項目ごと。1.6A)。data.value に同じキーを書くと、増えた項目を指す。</summary>
    public string? Adds { get; set; }

    /// <summary>このリストから項目が減ったとき(減った項目ごと。1.6A)。data.value に同じキーを書くと、減った項目を指す。</summary>
    public string? Removes { get; set; }
}

public sealed class ConstraintThen
{
    public string Terminal { get; set; } = "";

    /// <summary>この状態に到達する(書かなければ状態は問わず data だけを見る)。</summary>
    public string? Reaches { get; set; }

    /// <summary>
    /// この出来事が起きる(1.5A)。きっかけの前後 within の間に起きればよい(ログの書き込みと画面の更新は
    /// どちらが先に届くか決まらないため、順序は問わない、[仮案-35])。reaches とは一緒に書けない。
    /// </summary>
    public string? Event { get; set; }

    /// <summary>
    /// then の端末の値がこの条件を満たす(1.9A、Uptime Kuma の評価の案 G-3)。状態(画面)に依らない条件で、
    /// 相手がどの画面を開いていても見られる値(サイドバーの一覧など)に使う。reaches・data と一緒に書けば、すべてを同時に満たすこと。
    /// event とは一緒に書けない。
    /// </summary>
    public Dictionary<string, ExpectValue>? Expect { get; set; }

    /// <summary>"2s" など。</summary>
    public string Within { get; set; } = "";
}

/// <summary>
/// データの一致。<c>value</c> は when の側の値: 端末の「端末.要素.属性」(入った瞬間の値)か、
/// 出来事の値 <c>event.&lt;名前&gt;</c>。比べる先も同じ書き方で then の側を指す。
/// </summary>
public sealed class ConstraintData
{
    public string Value { get; set; } = "";
    public string? In { get; set; }
    public string? NotIn { get; set; }
    public string? EqualTo { get; set; }

    /// <summary>then の側の文字が value を含む(1.5A、題名の飾り「#1 ...」など)。</summary>
    public string? Contains { get; set; }
}

/// <summary>
/// 一致の規則(1.6A、全体の整合)。<c>a</c> と <c>b</c>(「端末.要素.属性」)が、両方の端末が動いている間、
/// 食い違ったまま <c>settle</c> を超えたら違反(食い違いの始まりの時点で1件)。操作の順序を書かずに、
/// 画面どうし・画面と内部のデータが食い違わないことを見張る。
/// </summary>
public sealed class AgreementDef
{
    public string Name { get; set; } = "";
    public string A { get; set; } = "";
    public string B { get; set; } = "";

    /// <summary>食い違いを許す時間(伝わるまでの時間)。既定 2s。</summary>
    public string? Settle { get; set; }

    /// <summary>リストを並びを問わずに比べる(同じ項目が同じ数だけあればよい)。</summary>
    public bool IgnoreOrder { get; set; }
}
