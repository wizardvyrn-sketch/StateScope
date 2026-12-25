namespace StateScope.Core.Definitions;

/// <summary>
/// system.yaml: 端末一覧、エージェント、許可する初期化コマンド、共有トークンの参照先(concept §6)。
/// 文字列の中の <c>${env:NAME}</c> はホストの環境変数に、<c>${defs}</c> は定義フォルダの絶対パスに置き換える。
/// </summary>
public sealed class SystemDef
{
    public int Schema { get; set; }

    /// <summary>対象システムの名前(記録とレポートに出す)。</summary>
    public string Name { get; set; } = "";

    /// <summary>共有トークンを書いたファイル(定義フォルダからの相対パス可)。トークンそのものは書かない(*.token は Git の対象外)。</summary>
    public string TokenFile { get; set; } = "secrets/agent.token";

    /// <summary>エージェント(1台のマシンに1つ。複数の論理端末を受け持てる、2.9-5)。</summary>
    public Dictionary<string, AgentDef> Agents { get; set; } = new();

    /// <summary>論理端末。キーが端末名(モデルとシナリオの <c>on</c> で使う)。</summary>
    public Dictionary<string, TerminalDef> Terminals { get; set; } = new();

    /// <summary>許可する初期化コマンド。シナリオの <c>setup.reset</c> はここに書いた名前だけを使える(2.7-4, 2.7-5)。</summary>
    public Dictionary<string, CommandDef> Commands { get; set; } = new();

    /// <summary>
    /// 1.64A: ステップの確認の http を送ってよい先(<c>http://ホスト:ポート</c>)。端末の launch.url・http.url と commands の http に出てくる先は書かなくてよい。
    /// </summary>
    public List<string> CheckOrigins { get; set; } = new();

    /// <summary>記録に残すだけのラベル(例: 仕込んだバグの一覧)。判定には使わない。</summary>
    public Dictionary<string, string> Labels { get; set; } = new();

    /// <summary>観測(statescope observe、手動試験の見張り)の既定(1.4A、機能案 P-2)。コマンド行の指定が優先する。</summary>
    public ObserveDef? Observe { get; set; }

    /// <summary>実行の終わりに知らせる(1.47A、spec 06 §6.7)。</summary>
    public NotifyDef? Notify { get; set; }
}

/// <summary>実行の終わりの通知(1.47A): commands の 1 つをホストで実行する。送り先・送り方はコマンドが決める。</summary>
public sealed class NotifyDef
{
    /// <summary>実行する commands の名前。</summary>
    public string Command { get; set; } = "";

    /// <summary>always(既定)/ notPassed / changed。</summary>
    public string When { get; set; } = "always";
}

/// <summary>
/// 観測の始め方: 初期化 → 起動 → 落ち着くのを待つ → 観測の開始の印。印より前に見つかったことは
/// 「観測の開始の時点で既にあった」として要確認にする(不合格にしない)。
/// </summary>
public sealed class ObserveDef
{
    /// <summary>始める前に行う初期化(commands の名前)。</summary>
    public List<string> Reset { get; set; } = new();

    /// <summary>起動する端末。</summary>
    public List<string> Launch { get; set; } = new();

    /// <summary>起動してから観測を始めるまでの待ち(画面が落ち着くまで)。既定 2s。</summary>
    public string? Settle { get; set; }
}

public sealed class AgentDef
{
    /// <summary>"host:port"。例: "192.168.1.21:7700"。</summary>
    public string Address { get; set; } = "";
}

public sealed class TerminalDef
{
    /// <summary>受け持つエージェントの名前。</summary>
    public string Agent { get; set; } = "";

    /// <summary>uia(WPF / WinForms)、web(Playwright)、log(ログ転送だけの論理端末、U-9)、http(API を読むだけのデータ源、1.6A)。</summary>
    public string Adapter { get; set; } = "uia";

    /// <summary>役割の説明(レポート用)。</summary>
    public string? Role { get; set; }

    /// <summary>
    /// 同じ種類の端末(1.14A、G-2): この端末の画面の見分け方(screens)とモデル(状態・禁止・出来事・操作)を、名前の端末と同じにする。
    /// 自分の screens / model のファイルがあれば、そちらを使う(共有しない)。起動の仕方(launch など)は共有しない。
    /// 端末間の制約・一致の規則は端末の名前で書くので写さない。
    /// </summary>
    public string? Like { get; set; }

    public LaunchDef? Launch { get; set; }

    /// <summary>ログ転送(adapter: log)の読み方。</summary>
    public LogSourceDef? Log { get; set; }

    /// <summary>データ源(adapter: http、1.6A)の読み方。</summary>
    public HttpSourceDef? Http { get; set; }

    /// <summary>1.62A(adapter: android): エミュレータと対象のパッケージ。</summary>
    public AndroidDef? Android { get; set; }

    /// <summary>参照要素のポーリング周期。既定 100ms([仮案-04])。</summary>
    public string? Poll { get; set; }

    /// <summary>
    /// 許可する故障の注入(1.8A): <c>restart</c>(閉じて起動し直す)、<c>kill</c>(強制終了して起動し直す)。
    /// 書いていない端末には、シナリオ・探索から故障を注入できない。
    /// </summary>
    public List<string> Faults { get; set; } = new();

    /// <summary>
    /// 1.37A(X-10、決定 2.7-6、uia): 標準のダイアログのボタン(screens の要素の button)を Win32 の WM_COMMAND で押してよい。既定 false。
    /// エージェントもこれを確かめる。
    /// </summary>
    public bool Win32Dialogs { get; set; }

    /// <summary>
    /// 1.23A: 画面(デスクトップの設定)で編集しない項目を、元の定義から写す。画面は自分の欄だけから定義を作り直すので、
    /// 写さないと保存のたびに消える(1.8A の faults、1.13A の log.stdout、1.14A の like、1.23A の locale / timezone が消えていた)。
    /// 定義に項目を足したら、画面で編集しないものはここにも足す。
    /// </summary>
    public static TerminalDef KeepUnedited(TerminalDef edited, TerminalDef? original)
    {
        if (original is null) return edited;
        edited.Like = original.Like;
        edited.Faults = new List<string>(original.Faults);
        edited.Win32Dialogs = original.Win32Dialogs;
        if (edited.Adapter == "http") edited.Http ??= original.Http;
        if (original.Launch is { } ol && (ol.Locale is not null || ol.Timezone is not null) && edited.Adapter == "web")
        {
            edited.Launch ??= new LaunchDef();
            edited.Launch.Locale = ol.Locale;
            edited.Launch.Timezone = ol.Timezone;
        }
        // 標準出力のログ(画面ではファイルの場所だけを編集する): 場所を書いていなければ、標準出力のまま残す
        if (edited.Adapter == "log" && edited.Log is null && original.Log is { Stdout: true } os)
            edited.Log = os.WithPath("");
        else if (edited.Log is { } el && original.Log is { } ol2) // 1.67A: 画面で編集しない項目
        {
            el.Encoding ??= ol2.Encoding;
            el.TimeFormat ??= ol2.TimeFormat;
        }
        return edited;
    }
}

public sealed class LaunchDef
{
    /// <summary>実行ファイル(uia / log)。相対パスは定義フォルダから。</summary>
    public string? Path { get; set; }

    public string? Args { get; set; }

    public string? WorkDir { get; set; }

    public Dictionary<string, string> Env { get; set; } = new();

    /// <summary>開く URL(web)。</summary>
    public string? Url { get; set; }

    /// <summary>msedge / chrome(端末にインストールされた通常版、U-8)/ firefox(Playwright 同梱版、R-6)/ chromium(Playwright の Chromium、1.51A。エージェントの環境変数 STATESCOPE_CHROMIUM で実行ファイルを指せる)。</summary>
    public string? Browser { get; set; }

    /// <summary>ブラウザを画面に出さずに動かす。</summary>
    public bool Headless { get; set; }

    /// <summary>起動してから準備ができるまで待つ上限。</summary>
    public string? Ready { get; set; }

    /// <summary>1.23A(P-6): Web のブラウザーの言語(例 en-US)。書かなければブラウザーの既定。</summary>
    public string? Locale { get; set; }

    /// <summary>
    /// 1.30A(T-3): この起動だけ args / env を差し替えた写し(エージェントがシナリオの上書きで起動するとき)。
    /// 項目を写し忘れないよう、まるごと写してから2つだけ変える。
    /// </summary>
    public LaunchDef With(string? args, Dictionary<string, string> env)
    {
        var c = (LaunchDef)MemberwiseClone();
        c.Args = args;
        c.Env = new Dictionary<string, string>(env, StringComparer.Ordinal);
        return c;
    }

    /// <summary>1.23A(P-6): Web のブラウザーの時間帯(IANA の名前、例 Asia/Tokyo)。書かなければブラウザーの既定。</summary>
    public string? Timezone { get; set; }
}

public sealed class LogSourceDef
{
    /// <summary>
    /// 追いかけるログファイル。相対パスは定義フォルダから。stdout: true なら書かない。
    /// 1.67A: ファイル名に <c>*</c>・<c>?</c> を書ける(<c>logs/app-*.log</c>)。日付ごとに替わるログを、替わっても追い続ける。
    /// </summary>
    public string Path { get; set; } = "";

    /// <summary>1.67A: 文字コード(<c>shift_jis</c> / <c>euc-jp</c> / <c>iso-2022-jp</c> / <c>utf-16</c> など)。既定は UTF-8。stdout: true にも効く。</summary>
    public string? Encoding { get; set; }

    /// <summary>
    /// 1.67A([仮案-100]): 時刻の書式(.NET の書き方、例 <c>yyyy/MM/dd HH:mm:ss,fff</c>)。日付の無い書式(<c>HH:mm:ss.fff</c>)なら、読んだ時刻に一番近い日とみなす。
    /// 省略時は .NET が読める形・時刻だけ・1970 年からの秒かミリ秒。
    /// </summary>
    public string? TimeFormat { get; set; }

    /// <summary>場所だけを変えた写し(項目を写し忘れないよう、まるごと写す)。</summary>
    public LogSourceDef WithPath(string path)
    {
        var c = (LogSourceDef)MemberwiseClone();
        c.Path = path;
        return c;
    }

    /// <summary>
    /// 起動したプロセスの標準出力と標準エラーをログとして読む(1.13A、G-7)。ログをファイルに書かず標準出力に出すアプリ
    /// (Node、コンテナ向けの多く)を、cmd /c … &gt;&gt; file で包まずに読む。launch.path が要る。借りたプロセス(--attach)は読めない。
    /// </summary>
    public bool Stdout { get; set; }

    /// <summary>json(1行1件の JSON)か text。</summary>
    public string Format { get; set; } = "json";

    public string TimeField { get; set; } = "time";
    public string LevelField { get; set; } = "level";
    public string MessageField { get; set; } = "msg";

    /// <summary>text のときの正規表現。名前付きグループ time / level / msg。</summary>
    public string? Pattern { get; set; }
}

/// <summary>
/// データ源(adapter: http、1.6A): 決まった周期で URL を GET し、JSON の応答から値を取り出して状態記号にする。
/// 対象のシステムの内部のデータ(DB の一覧など)を、画面の値と同じ形で記録し、一致の規則や制約で突き合わせる。読むだけ。
/// </summary>
public sealed class HttpSourceDef
{
    /// <summary>GET する URL(http / https)。</summary>
    public string Url { get; set; } = "";

    /// <summary>読む周期。既定 500ms。</summary>
    public string? Every { get; set; }

    /// <summary>「要素.属性」→ 取り出し方。</summary>
    public Dictionary<string, HttpValueDef> Values { get; set; } = new();
}

/// <summary>
/// JSON の応答からの値の取り出し方。<c>path</c> でたどり(省略時は応答全体)、配列なら <c>where</c> で絞り、
/// <c>count</c>(件数)/ <c>select</c>(各項目の値のリスト)/ <c>first</c>(最初の1つ)にする。配列でなければ <c>select</c> でたどる。
/// </summary>
public sealed class HttpValueDef
{
    /// <summary>"." 区切りのたどり方(例: "data.items")。</summary>
    public string? Path { get; set; }

    /// <summary>配列の項目の絞り込み: 項目の値(文字列として)がすべて等しいもの。</summary>
    public Dictionary<string, string>? Where { get; set; }

    /// <summary>各項目(配列でなければ値そのもの)から取り出す "." 区切りのたどり方。</summary>
    public string? Select { get; set; }

    /// <summary>リストではなく最初の1つ(無ければ null)。</summary>
    public bool First { get; set; }

    /// <summary>
    /// リストではなく最後の1つ(無ければ null。1.18A、G-8)。古い順に並ぶ履歴(監視の心拍など)の最新を取る。
    /// path の途中の添字は負でもよい(-1 = 最後)。
    /// </summary>
    public bool Last { get; set; }

    /// <summary>件数にする。</summary>
    public bool Count { get; set; }
}

public sealed class CommandDef
{
    /// <summary>ホストで実行するコマンド行(実行ファイルと引数)。</summary>
    public string? Run { get; set; }

    /// <summary>HTTP の要求で行う初期化。例: "POST http://localhost:5080/api/reset"。</summary>
    public string? Http { get; set; }

    public string? Timeout { get; set; }

    /// <summary>
    /// 端末を借りたとき(run --attach、1.4A)に代わりに行う初期化。アプリが動いたままでもできる方法を書く
    /// (例: DB のファイルを消す代わりに、サーバーの初期化の API を呼ぶ)。
    /// </summary>
    public AttachedCommandDef? Attached { get; set; }
}

public sealed class AttachedCommandDef
{
    /// <summary>この端末を借りたときに、この初期化を使う。</summary>
    public string Terminal { get; set; } = "";

    public string? Run { get; set; }

    public string? Http { get; set; }
}

/// <summary>
/// 1.62A(adapter: android、検討 docs/proposals/android-support-2026-12-19.md): エミュレータの上の対象アプリ。
/// エージェントは adb でつなぎ、エミュレータの中の StateScope の橋渡し(テスト用 APK)で読み・操作する(対象のアプリには何も入れない)。
/// </summary>
public sealed class AndroidDef
{
    /// <summary>adb の端末の名前(<c>emulator-5554</c>)。動いているエミュレータを使う。</summary>
    public string? Serial { get; set; }

    /// <summary>AVD の名前。書くとエージェントがエミュレータを窓なしで起動する(serial と両方なら、起動したものをその名前で待つ)。</summary>
    public string? Avd { get; set; }

    /// <summary>対象のアプリのパッケージ名(必須)。</summary>
    public string Package { get; set; } = "";

    /// <summary>起動する Activity(<c>.MainActivity</c> か完全な名前)。書かなければパッケージの既定の起動 Activity。</summary>
    public string? Activity { get; set; }

    /// <summary>橋渡しの導入: auto(無い・版が違えば入れる、既定)/ off(入れない。無ければ構成の誤り)。</summary>
    public string Bridge { get; set; } = "auto";

    /// <summary>起動を待つ上限(既定 30s)。エミュレータの起動は別に 180s。</summary>
    public string? Ready { get; set; }
}
