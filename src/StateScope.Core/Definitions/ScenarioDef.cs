namespace StateScope.Core.Definitions;

/// <summary>scenarios/*.yaml: 回帰試験のシナリオ(concept §6.2)。</summary>
public sealed class ScenarioDef
{
    public int Schema { get; set; }

    /// <summary>シナリオ ID(コマンド行で選ぶときの名前)。省略時はファイル名。</summary>
    public string Scenario { get; set; } = "";

    public string? Title { get; set; }

    public SetupDef Setup { get; set; } = new();

    public List<StepDef> Steps { get; set; } = new();

    /// <summary>そのシナリオを夜間の一括実行から外す。</summary>
    public bool Skip { get; set; }

    /// <summary>
    /// 不合格が確定したら止める(1.35A、U-2(A)、D-2-1)。途中の判定で不合格の種類の指摘(forbidden / constraint / agreement)が
    /// 確定したら、そのときの待ちを打ち切り、後ろのステップを行わずに終わる。省略時は true(コマンド行の --stop-on-failure /
    /// --no-stop-on-failure が優先)。最後まで流したいシナリオだけ false を書く。観測(observe)には効かない。
    /// </summary>
    public bool? StopOnFailure { get; set; }

    /// <summary>
    /// 自動の探索(1.8A、ロードマップ C-1): steps の後に、モデルの状態ごとの actions から乱数の種で操作を選んで流す。
    /// 選んだ操作は普通のステップとして記録するので、記録から再現用のシナリオを作れる。
    /// </summary>
    public ExploreDef? Explore { get; set; }
}

/// <summary>自動の探索の設定(1.8A)。</summary>
public sealed class ExploreDef
{
    /// <summary>選ぶ操作の数(上限)。既定 30。</summary>
    public int Steps { get; set; } = 30;

    /// <summary>乱数の種。コマンド行の --seed が優先。どちらも無ければ実行のたびに決めて記録する。</summary>
    public int? Seed { get; set; }

    /// <summary>操作する端末(空ならモデルに actions を書いたすべての端末)。</summary>
    public List<string> Terminals { get; set; } = new();

    /// <summary>注入する故障(<c>{ restart: server }</c> / <c>{ kill: display }</c>)。system.yaml の端末の faults で許可したものだけ。</summary>
    public List<ActionDef> Faults { get; set; } = new();

    /// <summary>1回の選択で故障を選ぶ割合(0〜1)。既定 0.1。</summary>
    public double FaultRate { get; set; } = 0.1;

    /// <summary>2つの端末の操作を同時に出す割合(0〜1、ロードマップ C-4)。既定 0。</summary>
    public double Parallel { get; set; }

    /// <summary>各操作の後、状態記号が来なくなってからこの時間待つ(落ち着く待ち、最大 5 秒)。既定 500ms。</summary>
    public string? Quiet { get; set; }

    /// <summary>不合格の指摘が確定したら探索をやめる(再現の手順を短くする)。既定 true。</summary>
    public bool StopOnFailure { get; set; } = true;
}

public sealed class SetupDef
{
    /// <summary>system.yaml で許可した初期化コマンドの名前。</summary>
    public List<string> Reset { get; set; } = new();

    /// <summary>起動する端末(順に)。シナリオの終わりに逆順に閉じる。</summary>
    public List<string> Launch { get; set; } = new();

    /// <summary>
    /// 1.30A(T-3): このシナリオだけの起動の上書き(端末 → args / env)。uia / log の端末だけ。
    /// args は system.yaml の args を置き換え、env は重ねる。${defs} / ${env:NAME} は起動するときに置き換える(<see cref="LaunchOverrides"/>)。
    /// </summary>
    public Dictionary<string, LaunchOverrideDef>? LaunchWith { get; set; }

    /// <summary>1.45A(D-1): 端末 → ダイアログの ID → 扱い。このシナリオの間、モデルの dialogs を上書きする(off で無くす)。</summary>
    public Dictionary<string, Dictionary<string, DialogHandleDef>>? Dialogs { get; set; }
}

/// <summary>起動の上書き1つ(1.30A)。実行ファイル・作業フォルダ・URL は変えられない。</summary>
public sealed class LaunchOverrideDef
{
    /// <summary>system.yaml の args の代わりに使う引数。</summary>
    public string? Args { get; set; }

    /// <summary>system.yaml の env に重ねる環境変数(同じ名前はこちらが勝つ)。</summary>
    public Dictionary<string, string>? Env { get; set; }
}

public sealed class StepDef
{
    /// <summary>操作する端末。</summary>
    public string? On { get; set; }

    /// <summary>操作。click / type / select のどれか1つ。</summary>
    public ActionDef? Do { get; set; }

    /// <summary>到達を待つ状態。</summary>
    public ReachDef? Reach { get; set; }

    /// <summary>このステップの後に値を変数に取る(以降の type などで <c>${名前}</c> と書ける)。キーは変数名、値は「要素.属性」。</summary>
    public Dictionary<string, string>? Capture { get; set; }

    /// <summary>ただ待つ("1s" など)。</summary>
    public string? Wait { get; set; }

    /// <summary>
    /// 1.20A(G-12): このステップを終えた後(到達・capture の後)、この時間は次のステップに進まない("3s" など)。
    /// その間も状態記号の記録と判定は続く。対象が変化を検出する間隔より短く状態を戻すと、対象がその変化を見ないことがあるので、その間を保つ。
    /// 到達しなかった(中断する)ステップでは待たない。parallel の中には書けない(parallel のステップに書く)。
    /// </summary>
    public string? Hold { get; set; }

    /// <summary>到達しなくても中断せずに続ける(U-5)。</summary>
    public bool ContinueOnFailure { get; set; }

    /// <summary>レポートに出す説明。</summary>
    public string? Note { get; set; }

    /// <summary>
    /// 同時に出す操作(1.8A、ロードマップ C-4)。中のステップは on / do / wait だけ(到達はこのステップ自身の reach で待つ)。
    /// すべての操作が終わってから、このステップの reach / quiet に進む。
    /// </summary>
    public List<StepDef>? Parallel { get; set; }

    /// <summary>
    /// 1.43A(N-3): parallel の操作を同じ時刻に呼ぶ。ホストは各端末に操作の準備(要素を探し押せると確かめる)をさせ、
    /// すべての準備ができたら、時計のずれで直した同じ時刻 T に呼ばせる。中のステップは on と、要素への操作を 1 つだけ書いた do(と note)。
    /// 端末はすべて別。判定には触れない(操作の出し方だけ。記録の action に data.sync / data.lateMs)。
    /// </summary>
    public bool Sync { get; set; }

    /// <summary>
    /// on の端末がこの状態のときだけ行い、違えば飛ばす(1.8A)。探索が作るステップに付く(操作を選んだときの状態)。
    /// 縮めた再現の手順で前の手順を抜いても、前提の崩れた操作で中断せずに先へ進める。
    /// </summary>
    public string? OnlyIn { get; set; }

    /// <summary>操作の後、状態記号が来なくなってからこの時間待つ(落ち着く待ち、最大 5 秒。1.8A)。到達の状態が決まっていない操作の後に使う。</summary>
    public string? Quiet { get; set; }

    /// <summary>1.45A(D-1): ダイアログの ID → 扱い。このステップの間、on の端末のモデル・シナリオの扱いを上書きする(off で無くす)。</summary>
    public Dictionary<string, DialogHandleDef>? Dialogs { get; set; }

    /// <summary>
    /// 1.61A: 確認。このステップの操作・到達・capture の後に、system.yaml の commands の 1 つをホストで実行し、その結果で合否を決める
    /// (04 §4.4、05 §5.2)。不合格は check-failed、決められない(起動できない・時間切れ・約束の外の出力)は中断。parallel の中には書けない。
    /// </summary>
    public CheckDef? Check { get; set; }
}

/// <summary>1.61A: ステップの確認(<see cref="StepDef.Check"/>)。</summary>
public sealed class CheckDef
{
    /// <summary>system.yaml の commands の名前(run を持つもの)。実行してよいのは commands に書いたものだけ(2.7-5)。</summary>
    public string Command { get; set; } = "";

    /// <summary>
    /// 合否の約束。<c>exit0</c>(既定): 終了コード 0 = 合格、1 = 不合格、ほか = 決められない。
    /// <c>true</c>: 標準出力の最後の(空でない)行が True = 合格、False = 不合格(大文字小文字は問わない)、ほか = 決められない
    /// (PowerShell の -File は $false を返しても終了コードが 0 なので、True / False を出すスクリプトはこちら)。
    /// </summary>
    public string? Pass { get; set; }

    /// <summary>合格するまで、この時間まで <see cref="Every"/> ごとに実行し直す("5s" など)。省略時は 1 回だけ。</summary>
    public string? Within { get; set; }

    /// <summary>実行し直す間隔(既定 1s)。</summary>
    public string? Every { get; set; }

    /// <summary>
    /// コマンドに渡す環境変数(名前 → 値)。値には <c>${変数}</c>(capture)と <c>${secret:名前}</c> を書ける。
    /// コマンド行の文字列には埋め込まない(引用符の崩れと、画面の値でコマンドが変わることを避ける)。記録には置き換える前の値を残す。
    /// </summary>
    public Dictionary<string, string>? Env { get; set; }
}

/// <summary>
/// 操作。type → select → click の順に、書いたものをすべて行う(1.8A: 以前は1つだけ)。
/// 故障の注入 restart / kill は単独で書き、on は要らない(system.yaml の端末の faults で許可したものだけ、1.8A)。
/// </summary>
public sealed class ActionDef
{
    /// <summary>押す要素。</summary>
    public string? Click { get; set; }

    /// <summary>要素 → 入力する文字列。</summary>
    public Dictionary<string, string>? Type { get; set; }

    /// <summary>
    /// 要素 → 選ぶ項目の表示名。1.39A(W-7、UIA): 項目を " &gt; " でつなぐと経路(途中を開いて最後を選ぶ、ツリー)[仮案-70]。
    /// </summary>
    public Dictionary<string, string>? Select { get; set; }

    /// <summary>1.39A(W-7、UIA だけ): 要素 → 今の選択を残して足す項目(複数選択の一覧、AddToSelection)[仮案-71]。</summary>
    public Dictionary<string, string>? AddSelect { get; set; }

    /// <summary>1.39A(W-6、UIA だけ): 開く要素(ExpandCollapse。ツリーのノード・Expander・コンボ・メニュー)。type などより先に行う。</summary>
    public string? Expand { get; set; }

    /// <summary>1.39A(W-6、UIA だけ): 閉じる要素。click の後に行う。</summary>
    public string? Collapse { get; set; }

    /// <summary>故障の注入: この端末の対象アプリを閉じて起動し直す(1.8A)。</summary>
    public string? Restart { get; set; }

    /// <summary>故障の注入: この端末の対象アプリを強制終了してから起動し直す(落ちたときの復旧を試す。1.8A)。</summary>
    public string? Kill { get; set; }

    /// <summary>1.23A(P-6): Web の端末で、この URL(または今のページからの相対のパス)へ行く。単独で書く。同じオリジンだけ [仮案-50]。</summary>
    public string? Goto { get; set; }

    /// <summary>1.23A(P-6): Web の端末で、ページを読み直す。単独で書く。</summary>
    public bool Reload { get; set; }

    /// <summary>1.63B(android): 戻る(GLOBAL_ACTION_BACK、合成の入力でない)。android の端末だけ、単独で書く。</summary>
    public bool Back { get; set; }

    /// <summary>
    /// 1.31A(運用試行の改善案 T-2): 対象のプローブの命令の受け口へ送る1行。uia / log の端末だけ、単独で書く。
    /// ${変数} と ${secret:} は type と同じく置き換える。届いたかは続く reach で確かめる。
    /// </summary>
    public string? Probe { get; set; }

    /// <summary>
    /// 書いた操作を行う順に(expand → type → select → addSelect → click → collapse → goto / reload / probe、1.8A・1.39A)。
    /// goto / reload / probe は Key が空で Text が値。故障の注入は入らない。
    /// </summary>
    public List<(string Action, string Key, string? Text)> Ordered()
    {
        var list = new List<(string, string, string?)>();
        if (Expand is { } ex) list.Add(("expand", ex, null));
        if (Type is { } t) list.AddRange(t.Select(p => ("type", p.Key, (string?)p.Value)));
        if (Select is { } se) list.AddRange(se.Select(p => ("select", p.Key, (string?)p.Value)));
        if (AddSelect is { } ads) list.AddRange(ads.Select(p => ("addSelect", p.Key, (string?)p.Value)));
        if (Click is { } c) list.Add(("click", c, null));
        if (Collapse is { } co) list.Add(("collapse", co, null));
        if (Goto is { } g) list.Add(("goto", "", g));
        if (Reload) list.Add(("reload", "", null));
        if (Back) list.Add(("back", "", null));
        if (Probe is { } pr) list.Add(("probe", "", pr));
        return list;
    }

    /// <summary>要素への操作(click / type / select / addSelect / expand / collapse)があるか。</summary>
    [YamlDotNet.Serialization.YamlIgnore, System.Text.Json.Serialization.JsonIgnore] // 1.45A: 計算した値は書かない(like の写しで読み直すため)
    public bool HasElementAction => Click is not null || Type is not null || Select is not null || AddSelect is not null || Expand is not null || Collapse is not null;

    /// <summary>UIA の端末だけの操作(1.39A: addSelect / expand / collapse)があるか。</summary>
    [YamlDotNet.Serialization.YamlIgnore, System.Text.Json.Serialization.JsonIgnore] // 1.45A: 計算した値は書かない(like の写しで読み直すため)
    public bool HasUiaOnlyAction => AddSelect is not null || Expand is not null || Collapse is not null;

    /// <summary>故障の注入か。</summary>
    [YamlDotNet.Serialization.YamlIgnore, System.Text.Json.Serialization.JsonIgnore] // 1.45A: 計算した値は書かない(like の写しで読み直すため)
    public bool IsFault => Restart is not null || Kill is not null;

    /// <summary>ページの移動(goto / reload)か。</summary>
    [YamlDotNet.Serialization.YamlIgnore, System.Text.Json.Serialization.JsonIgnore] // 1.45A: 計算した値は書かない(like の写しで読み直すため)
    public bool IsNavigation => Goto is not null || Reload || Back;
}

public sealed class ReachDef
{
    /// <summary>到達を待つ端末。省略時は <c>on</c> の端末。</summary>
    public string? Terminal { get; set; }

    public string State { get; set; } = "";

    public string Within { get; set; } = "5s";

    /// <summary>このステップだけの追加の期待値(状態の expect に加える)。</summary>
    public Dictionary<string, ExpectValue>? Expect { get; set; }

    /// <summary>
    /// 早めにあきらめる(1.35A、U-2(B)): 目当ての状態の画面にいるのに期待値が外れたまま、端末の値が1つも変わらずにこの時間たったら、
    /// within を待たずに到達しなかったことにする。省略時はモデルの settings.reachGiveUpAfter、それも無ければ within まで待つ。
    /// </summary>
    public string? GiveUpAfter { get; set; }

    /// <summary>
    /// 1.36A(X-1、Q-1、[仮案-62]): 故障の注入(restart / kill)の後の到達は、ふつうは注入より後に端末の状態が変わってから満たしたものだけを数える
    /// (注入の直後の、まだ何も気づいていない前の状態で通らないように)。故障に関係しない端末が「変わらないまま」であることを確かめるときは true。
    /// </summary>
    public bool AllowUnchanged { get; set; }
}
