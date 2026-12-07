# 03 状態記号と通信

## 3.1 状態記号（U-3）

エージェントが端末ごとに送る1件。型は `Core/Symbols/StateSymbol.cs`。

```json
{"kind":"diff","t":"2026-12-05T21:03:11.204+09:00","term":"reception","seq":42,
 "screen":"Done","dialog":null,"values":{"lblNumber.value":"A0001","btnHome.enabled":true}}
```

| 項目 | 内容 |
|---|---|
| `kind` | `full`（参照要素すべて）/ `diff`（前回から変わったものだけ）[仮案-02] |
| `t` | エージェントの時計。判定には使わず、ホストが受け取った時刻 `rt` を使う [仮案-10] |
| `term`, `seq` | 論理端末と、端末ごとの連番。ホストは連番の飛びを見つけたら、その記号を取り込まずに全体を要求する |
| `screen` | 画面 ID（プローブの申告 → 画面判定ルール の順）。決まらなければ null |
| `dialog` | 前面のダイアログの ID（名前づけに当てはまらなければタイトルそのもの）。無ければ null |
| `values` | 「要素.属性」→ 値。値はスカラー（真偽、数、文字列）か文字列の配列。`diff` で値が null のキーは「要素が消えた」[仮案-03] |

特別なキー `process.state`: `notStarted / starting / running / closed / exited / crashed`。`starting` はプロセスはあるがウィンドウ（ページ）がまだ無い状態。ログの端末（`adapter: log`）は、`launch.url` があればそれが応答するまで `starting`（1.10A [仮案-47]。起動し直した直後で、プローブがまだ値を申告していない間を、一致の規則などで食い違いと数えないため）。

全体（`full`）を送る時: 端末の設定直後、ホストとつながった直後、ホストの要求時（連番の飛び）。ホストの `SequenceTracker` は `full` を受けたら、その連番を基準に作り直す。

借りたプロセス（`attach`、1.4A）が終わったら `exited` にする（自分で起動していないプロセスは、終了後に終了コードを読むと例外になることがあるため、`crashed` と区別しない）。

### 3.1.1 送る契機

- 参照要素のポーリング（既定 100ms、`system.yaml` の `poll`）[仮案-04]。
- 変化のきざしがあれば周期を待たずに読む: ダイアログの見張り（下）、UIA のウィンドウが開いたイベント、Web の MutationObserver（20ms でまとめる）、プローブの申告。
- **一瞬だけのダイアログ**: UIA の端末では、対象プロセスのトップレベルのウィンドウを 25ms ごとに数える見張り（`EnumWindows` だけで UIA を通さないので、対象アプリに負荷をかけず、参照要素の探し直しでポーリングが遅れている間も動く）と、UIA のウィンドウが開いたイベント（ルートの Subtree。持ち主のあるダイアログは持ち主の子になるため）の両方で、新しく開いたダイアログを捕まえる。捕まえたダイアログは、次の読み取りで既に閉じていても、まずダイアログのある記号を1件送ってから今の状態を送る（S-2 の代わりに実装で対処、[仮案-07]）。ダイアログの ID はウィンドウのタイトルから決める（UIA の Name は WPF では中身の文字のことがある）。Web のダイアログ（alert など）は記録してから 0.3 秒後に閉じる。
- **主ウィンドウの選び方**（1.36A、X-2、[仮案-63]）: 対象のプロセスの表示中のトップレベルの窓（補助ウィンドウを除く）のうち、持ち主（Owner）の無いもの。`screens` の `main`（題名・クラスの正規表現、04 §4.2）があれば当てはまる窓だけ。無ければ題名のある窓を選び、題名のある窓が無ければ題名の無い窓を選ぶ（1.35A までは題名のある窓だけを待ったので、題名の無い主ウィンドウの対象は起動できなかった、S-8）。今の主ウィンドウは、規則に当てはまる・題名がある間は保つ（ほかの題名のある窓が手前に出ても乗り換えない）。題名の無い窓で始まり後から題名のある窓が出たら乗り換え、参照要素を探し直す。選び方は Core の純粋関数 `ScreenResolver.MainWindow`。起動（`launch`）は主ウィンドウが選べた時点で終わり、応答に `title` を付ける。時間切れの誤りには開いている窓の一覧（題名の先頭 40 字・クラス・持ち主の有無）を付ける。`main` に当てはまらない窓しか無いときは、記号の `dialog` にその窓の ID（ダイアログの名前づけ、無ければ題名）を入れ、`process.state` は `running` のまま（起動し直した後の確認窓が主ウィンドウとして扱われ、`screen=- dialog=-` で何の窓か分からなかった、試用 E）。
- **補助ウィンドウは数えない**（1.28B で足した）: 対象のプロセスのウィンドウでも、クラス名が次のものは、ダイアログにも主ウィンドウの候補にもしない。見張り・UIA のウィンドウが開いたイベント・状態の読み取りの、すべての経路で同じ一覧を使う。
  - `IME`、`MSCTFIME UI`（入力方式）、`tooltips_class32`（ツールチップ）
  - `PseudoConsoleWindow`、`ConsoleWindowClass`（コンソールのウィンドウ）: `python.exe` や `node.exe` のようなコンソールのプログラムを、コンソールを持たない親（トレイ常駐のエージェントなど）から起動すると、疑似コンソールのウィンドウが対象のプロセスのウィンドウとして見える（S-6）。試験の対象の画面になることは無い。
  - 一覧は固定（定義では変えられない）。ほかの補助ウィンドウが見つかったら、端末ごとに足す設定を考える（改善案の検討 §2.2）。

### 3.1.2 属性の読み方

| 属性 | UIA（WPF / WinForms） | Web |
|---|---|---|
| `exists` | 見つかり、かつ画面外でない | 見つかり、かつ表示されている |
| `visible` | `!IsOffscreen` | 大きさがある |
| `enabled` | `IsEnabled` | `!disabled` |
| `value` | ValuePattern の値、無ければ Name。パスワード欄は `filled` / `empty`（2.3-6） | input / textarea / select は value、それ以外は textContent。パスワードは `filled` / `empty` |
| `text` | Name | textContent |
| `checked` | TogglePattern | `checked` |
| `count` / `items` | 子の ListItem / DataItem / TreeItem の数・Name の並び | select は option、それ以外は子要素の数・textContent の並び |
| `selected` | 選ばれている子の Name | select の選択中の option |
| `covered` | （無い。書くと検証で誤り） | 1.25A（G-13）: 表示されているのに、中心の点で一番上にあるもの（`elementFromPoint`）がその要素でも子孫でもない（知らせやかぶせ物の下にあって押せない）。中心が表示域の外なら `false`（スクロールすれば押せるため）。`pointer-events: none` のかぶせ物は数えない（押すのを妨げないため）[仮案-51] |

要素名は、`screens/<端末>.yaml` の `elements` に書いた探し方（UIA: `id` / `name` / `path`、Web: `css`）、書かなければ AutomationId（UIA）/ `data-testid` か `id`（Web）。

Web の `css` が複数の要素に当たるときは、**最初の1つ**（文書の順）だけを読む。`items` / `count` はその要素の**子**の文字・数。行が入れ子の一覧（札・名前・図が1行にある SPA の一覧など）では、子の文字が混ざる（`100%billing-api` のように）。

- **当たったすべての要素**（1.19A、G-1）: 要素に `all: true` を書くと、`items` = 当たった各要素の文字、`count` = 当たった数、`exists` = どれかが表示されている。`:has()` で行を絞れば、条件で絞った一覧（赤い札の行の名前だけ）になる。ほかの属性（`text`、`enabled` など）は最初の要素。操作（click など）も最初の要素。
  - UIA（1.26A、G-1 の残り）: `id`（AutomationId）か `name` に当たる**すべての子孫**。`path` を書くと、経路の最後の要素（入れ物）の下だけを探す。`all` では、経路の各要素を**子孫**として順にたどり（`all` の無い要素の `path` は各段が子）、当たる要素も入れ物の子孫から探す（WPF の一覧は ScrollViewer などの AutomationId の無い要素の下にあり、行（ListItem）も AutomationId を持たないことが多く、行の中の文字は孫以下になるため）。`path` が無ければウィンドウ全体の下。`items` = 当たった各要素の Name（ツリーの順）、`count` = 当たった数、`exists` = どれかが画面外でない。WPF では DataTemplate の中の `x:Name` が行ごとの同じ AutomationId になる。行の数が変わるので、**読むたびに探し直す**（入れ物は保持する）[仮案-52]。UIA には `:has()` に当たる絞り込みは無い（条件で絞るには、対象側で行の状態に応じた AutomationId を付ける）。
- CSS のセレクタの一覧（`a, b`）は「どちらかに当たれば `exists` が true」として使える。
- 読み取りは1回の `EvaluateAsync` で全部のキーを読む。Playwright が返すオブジェクトに付く `$` で始まる項目（`$id` など、直列化の印）はキーとして扱わない。書き方に誤りのある CSS は、その要素だけ読み取りから外す（`querySelector` が例外を出すと全部の値が読めなくなるため）。

文字列の値にはマスクをかける（既定 `datetime`, `guid`。要素ごとに `digits` などを足せる）[仮案-08]。

### 3.1.3 UIA の参照要素の探し方（S-1 の結果）

- 一度見つけた要素は保持し、値は `GetCurrentPropertyValue` で読む（キャッシュ要求は使わない）[仮案-04]。
- 探し直すのは、ウィンドウのタイトル（画面）が変わったときと、見つかっていない要素があるとき。見つからない要素は 0.3 秒から倍々で最大 2 秒の間隔で探し直す（探索は対象アプリに負荷をかけるため）。ウィンドウが開いたイベントで間隔を戻す [仮案-05]。
- 探索は、経路（`path`）があれば `Children` でたどり、無いものは AutomationId / Name の OR 条件1回の `FindAllBuildCache` で探す。
- プローブが申告するキー（例: `app.sending`）の「要素」は UIA で探さない。
- ダイアログの中の要素: 参照要素は主ウィンドウの下を探す。**持ち主のあるダイアログ**（WPF の `Owner` を指定した `ShowDialog`、持ち主を渡した `MessageBox`）は UIA のツリーで持ち主の子になるので、今の探し方で中の要素を読み・操作できる（1.36A に S-8 で確かめた。題名の無いダイアログの中の欄への入力・ボタン・`MessageBox` のボタン）。持ち主の無いダイアログの中の要素は見つからない（未測定）[仮案-25]。
- UIA のウィンドウが開いたイベントの受け手は、`[ComVisible(true)]` の public クラスにする（COM から呼ばれるため）。
- 1.12A: 画面 ID（タイトル）が変わったら、保持した参照要素を捨てて探し直す（同じ AutomationId の要素がページごとにあると、前のページの要素を読み続けるため。自己試験で見つけた）。
- 1.26A: `all: true` の要素は、入れ物（`path` の最後の要素、無ければウィンドウ）だけを保持し、読むたびに入れ物の下を1回の `FindAllBuildCache`（Name と画面外かどうかを一緒に取る）で探す。探索の重さは入れ物の下の要素の数で決まる（S-1: ウィンドウ全体の探索は1回 1.5〜2.4ms で、その間対象アプリが1コアを使う）ので、`path` で一覧に絞ることを勧める [仮案-52]。
- WinForms の ListBox は、一覧の作り直し（`BeginUpdate` / `Items.Clear` / `AddRange`）の間に読むと一瞬（10〜16ms）空に見える。判定はこれを「一瞬だけの値」（`transientSettle`、05 §5.1）として扱う。

## 3.2 ホストとエージェントの通信

WebSocket（`ws://<address>/ws`）で、JSON のテキスト1件が1メッセージ（`Core/Protocol/Messages.cs`）。

1. ホストが接続し、`{"type":"hello","token":"…","version":"1.0A"}` を送る。エージェントはトークン（固定時間の比較）と接続元 IP（`--allow`）を確かめ、合わなければ切る。
2. エージェントが `{"type":"hello","data":{"agent":"…","time":"…"}}` を返す。
3. 以後、ホストは `{"type":"req","id":N,"op":"…","args":{…}}`、エージェントは `{"type":"res","id":N,"ok":true,"data":…}` か `{"ok":false,"error":"…"}`。
4. エージェントからは随時 `symbol`、`log`（ログ転送）、`cpu`（自身の CPU 使用率、5 秒ごと）を送る。

| op | args | 内容 |
|---|---|---|
| `ping` | | エージェントの時刻（時計のずれの記録） |
| `status` | | エージェント名、版、`interactive`、`screensaver`（1.4A）、設定済みの端末 |
| `configure` | `terminals: TerminalConfig[]` | 論理端末を作り直す（前の端末のアプリは閉じる） |
| `launch` / `close` | `term`, `args?`, `env?` | 対象アプリの起動・終了（Web は版を返す。U-8）。1.30A（T-3）: `launch` の `args`（文字列）・`env`（名前 → 値）は、ホストが system.yaml とシナリオの `launchWith` を重ねて置き換えまで済ませた**この起動だけの**値。エージェントは端末の設定の `launch` の `args` / `env` の代わりにそれを使う（設定は変えない。次の上書き無しの起動は設定どおり）。`path` / `workDir` / `url` は受け付けない。`uia` / `log` 以外の端末に来たら誤り |
| `act` | `term, action(click/type/select/goto/reload/probe), key, text?, waitMs?` | 操作。1.36A（X-5）: `waitMs` は要素が見つかり押せる（enabled）ようになるまで待つ上限（ホストがモデルの `settings.actWait` から渡す、既定 3000）。UIA は 100ms ごとに探し直し、上限で `element not found: <要素> (waited 3.0s)` / `element not enabled: <要素> (waited 3.0s)`。Web は Playwright の操作の上限にする（0 でも 100ms）。応答は `{ waitedMs }`（UIA で待った時間。待たなければ 0、Web は常に 0）。1.31A（T-2）: `probe`（`key` は空、`text` = 命令の 1 行）は、アダプタに渡さず `TerminalRuntime` が扱い、その端末に対応付く命令用のパイプの接続すべてに `{"cmd":<text>,"id":<連番>}` を書く。`uia` / `log` の端末だけ（ほかは誤り）。接続が無ければ 3 秒まで待ち（起動の直後のため）、無ければ誤り `no probe accepts commands on terminal '<端末>' (the probe must register a command handler)`。1 つの接続への書き込みが 2 秒で終わらなければ誤り。書けたら成功（対象がどう扱ったかは、続く `reach` で確かめる）[仮案-58]。起動したプロセスの、有効な要素だけ。1.23A: Web の端末の `goto`（`text` = 行き先。今のページの URL から解決し、`launch.url` と同じオリジンでなければ断る [仮案-50]）と `reload`（`key` は空）。1.25A（G-13）: Web の click / type / select が 3 秒で終わらないときの誤りは `element not found or not operable: <要素>` に続けて理由を括弧で付ける（`not found` / `not visible` / `not enabled` / `covered by <タグ#id.クラス> "<文字>"`。文字は空白を詰めて 60 字まで、マスクをかける） |
| `full` | `term` | 全体の記号を送らせる |
| `screenshot` / `tree` | `term` | 証拠（PNG の base64 / 要素ツリー。値にはマスクをかけ、パスワードは送らない） |
| `attach` | `term` | 1.4A。起動済みの同じ実行ファイル（`launch.path`）のプロセスを借りる。エージェントの `--allow-attach` が要る。閉じるときは手放すだけ（06 §6.1.1） |
| `kill` | `term` | 1.8A。故障の注入: 対象アプリを強制終了する（閉じた印を付けないので、状態は `crashed` になる）。その端末の設定の `faults` に `kill` があるときだけ受ける（無ければ誤り）。借りたプロセスには行わない。起動し直すのはホストが `launch` で行う。`restart` はホストが `close` → `launch` で行う（op は無い） |
| `inspect` | `InspectRequest`（`term, elements, keys`） | 1.4A。渡した探し方で要素を数え、値を読む（`statescope check`、06 §6.1.2）。`InspectResult`: プロセス、タイトル、URL、ダイアログ、プローブの画面、値、要素ごとの数と誤り、プローブが値を申告している要素の名前 `probeElements`（1.32A。これらは探さない） |

`TerminalConfig` は、ホストが system.yaml の端末から作る（`TerminalConfigs.For`。起動の設定は項目ごとに写すので、`launch` に項目を足したらここにも足す。1.23A で `locale` が届かなかった）。パスは、ホストで絶対パスにしてから送る [仮案-11]。別の PC のエージェントを使うときは、対象アプリのパスがホストの定義フォルダからの相対で同じになるように置くか、絶対パスで書く。

## 3.3 プローブ

| 版 | 経路 | 形式 |
|---|---|---|
| C# | 名前付きパイプ `statescope-probe`（同じ PC のエージェント） | 1行1件の JSON: `{"screen":"Board"}` / `{"key":"hub.state","value":"接続中"}` / `{"event":"ticket.issued","data":{"number":"A0001"}}`（1.5A） |
| JS | Playwright の `ExposeFunction`（`window.__statescopeProbe`） | 同上（`window.StateProbe.event(name, data)`） |
| Node.js（1.10A） | C# と同じパイプ（`probes/node/statescope-probe.js`） | C# と同じ |
| Python（1.31A） | C# と同じパイプ（`probes/python/statescope_probe.py`） | C# と同じ |
| 命令（1.31A、エージェント → 対象） | 命令用のパイプ `<パイプ名>.cmd`（エージェントは書くだけ） | 1行1件の JSON: `{"cmd":"key return","id":12}`。`id` は端末ごとの連番（今は返事を求めない。返事を足すときのために入れる） |

パイプの名前は既定 `statescope-probe`。エージェントの `--probe-pipe <名前>` で変えられ、エージェントが起動する対象には環境変数 `STATESCOPE_PROBE_PIPE` で渡す（プローブ SDK はこれを読む。1.12A、1 台の PC で2つのエージェントを動かす自己試験のため）。パイプ（`\\.\pipe\statescope-probe`）は対象からエージェントへの片方向で、エージェントは何も送り返さない（1.31A: エージェントからの命令は別のパイプ `<パイプ名>.cmd` で送る。プローブは受け口を登録したときだけそちらにつなぎ、読むだけで開く。読み側はすぐ終わるので、書き込み専用で開くか、読み側の終わりで閉じないこと。Node の `net.connect` では `allowHalfOpen: true` が要る。無いとつないだ直後に閉じる）。1行1件の JSON、UTF-8、改行 `\n`。値は真偽・数・文字列・null。どの端末の申告かは、つないできたプロセスが端末の起動したプロセスかその子孫かで決める（[02 §2.3](02-components.md)）。ほかの言語の部品も、この形で書ける（[../tailoring.md](../tailoring.md) §5.2）。

**有効になる条件と口（1.34A、U-1。C#・Node・Python の 3 つで同じ規則）**: 環境変数 `STATESCOPE_PROBE` で決める。`0` = 無効、`1` = 有効（`STATESCOPE_PROBE_PIPE` が無ければ既定のパイプ）、`auto` か未設定（それ以外の値も）= **`STATESCOPE_PROBE_PIPE` があるとき（エージェントが起動したとき）だけ有効**。ふだんの起動ではどのパイプにもつながない（同じ PC で別のエージェントが既定のパイプを開いていても、そこへ送らない）。1.33A までは未設定で有効だった（動きの変更）。手で起動したアプリを `run --attach` / `check --attach` で借りるときは、アプリを `STATESCOPE_PROBE=1` で起動する。起動中は変わらない。

| 意味 | Python | Node.js | C# |
|---|---|---|---|
| 有効か | `enabled()` | `probe.enabled` | `StateProbe.Enabled` |
| つながっているか（参考） | `connected()` | `probe.connected` | `StateProbe.Connected` |
| 待ち行列の行が書けるまで待つ（書けたら真。無効・未接続・時間切れは偽、未接続ならすぐ偽） | `flush(timeout=0.5)` | `await probe.flush(ms=500)` | `StateProbe.Flush(TimeSpan)` |
| テスト用の差し替え（最初の申告より前だけ。後は偽を返して何もしない） | `configure(enabled=, pipe=)` | `probe.configure({enabled, pipe})` | （無し） |

終わるときは、つながっていて送り残しがあれば最大 0.5 秒だけ送り切りを待つ（Python は `atexit`。捕まえていない例外の後も走る、`os._exit` では走らない。C# は `ProcessExit` と `UnhandledException`。Node は終了時に待てないので自動にはせず、`uncaughtException` の受け口で `await probe.flush()` を勧める）。測った効果: Python で約 2 MB の送り残しの直後に例外で落ちると、自動の flush 無しではクラッシュの出来事が 10 回中 2 回届かず、有りでは 10 回とも届いた。

借りた端末（attach）で、借りてから 5 秒たってもプローブから 1 行も来ず、その端末がプローブを待っていそう（モデルがプローブの出来事を参照している、または探し方を書いていない要素の値が無い）なら、エージェントはログに一度だけ `no probe connected for '<端末>'; an app started by hand needs STATESCOPE_PROBE=1` を出す（警告）。`check --attach` も、プローブがつながっておらず探し方を書いていない要素が見つからないときは、同じ文を `hint:` として出す（判定は `Core/Protocol/ProbeHint`）。

プローブの申告した画面は、画面判定ルールより優先する。申告した値は、モデルが参照するキー（watch）に入っているものだけを送る。

**エージェントに読ませるキー（watch）**: ホストが端末ごとに定義から集めて configure で渡す（`DefinitionSet.WatchKeys`）。集める先は、モデルの状態と禁止状態の `expect`、制約のきっかけ（`changes` / `adds` / `removes`）、制約の `then.expect`（1.9A）、制約の `data` の参照（`value` / `in` / `notIn` / `equalTo` / `contains`。`contains` は 1.8B まで漏れていて、値が来ないまま違反になった）、一致の規則の `a` / `b`、画面判定ルールの `exists`、探索の操作の `from`、シナリオの `capture` と `reach.expect`。ここに無いキーは読まないので、過去の記録を新しいモデルで判定し直すとき、そのときのモデルが参照していなかったキーは null になる。出来事（1.5A）は、モデルの `events` に `probe:` で書いた名前（configure の `probeEvents`）だけを、WebSocket の `{"type":"event","event":{term,t,name,data}}` で送り、ホストは記録の `probe.event`（`msg` = 名前、`data.data` = 値）に書く。エージェントは送る前の出来事を最大 1000 件持ち、あふれたら古いものから捨てる。

## 3.4 未決事項・仮案

- [仮案-02] JSON の項目名（kind / t / term / seq / screen / dialog / values）。第一版の実装はこの形で動いたので、確定してよいかを確認したい。
- [仮案-03] 要素が消えたら null の差分。
- [仮案-07] S-2（イベントとポーリングの併用）は独立のスパイクにせず、実装とサンプルのバグ `flash-dialog`（0.3 秒のダイアログ）で確かめた（07 §7.3）。
- [仮案-08] 既定のマスク。
- [仮案-25] ダイアログの中の要素は、主ウィンドウの下にあるもの（持ち主のあるダイアログ）だけ読める。持ち主の無いダイアログの中は読まない（1.36A で実際に合わせて書き直した。以前の「ダイアログの中の要素は読まない」は、持ち主のあるダイアログでは実際と違った）。代案: 要素の定義に `in: <ダイアログ>` を足してその窓の下を探す（検討 X-4、1.37A の候補）。
- [仮案-63] 主ウィンドウは題名のある窓を優先し、無ければ題名の無い窓（1.36A、X-2）。代案: 起動の直後に少し待って題名のある窓を待つ（題名の無い窓の対象の起動が遅くなる）/ 常に EnumWindows の最初の窓（手前の窓に乗り換えてしまう）。確かめ方: 起動の途中に題名の無い窓（スプラッシュなど）を出す対象で、乗り換えが参照要素の読み取りを乱さないか。
- [仮案-51] `covered` は要素の中心の1点だけで決める（1.25A、G-13）。代案: 四隅と中心のどれか / すべて、Playwright の試しの押し（`Trial`）で押せるかを調べる（速さ: 読み取りのたびには重い）。Uptime Kuma の知らせ（toast）では中心の点で足りた。ほかの題材の、端だけ覆うかぶせ物で確かめる。
- [仮案-58] プローブへの命令は、書けたら成功とし、対象の返事（ack）を待たない。接続が無ければ 3 秒まで待つ（1.31A、T-2）。代案: 返事を待って、知らない命令をすぐ失敗にする（`id` を入れてあるので後から足せる）/ 待たずにすぐ失敗にする（起動の直後に命令を送るシナリオが揺れる）。確かめ方: 運用試行の対象（Pygame）で、届いたかを続く `reach` で確かめる書き方で足りるか。
- [仮案-52] UIA の `all: true` の要素は、読むたびに入れ物の下を探し直す（1.26A、G-1 の残り）。代案: 一定の間隔（0.3 秒など）でだけ探し直す（行の増減の検出が遅れる）、UIA の構造の変化のイベント（StructureChanged）で探し直す（イベントが届かない UI があり、取りこぼしの確かめが要る）、`path` を必須にする（探索を必ず一覧に絞れるが、AutomationId の無い入れ物を経路に書けない）。デスクトップ画面の実行の一覧（数行）だけで確かめた。数百行の一覧で、対象アプリの CPU とポーリングの遅れを測る。
- 未決（機能案 P-14）: Web のページ遷移の間は、要素の値が一瞬 `null` になることがある。遷移の途中の記号で状態を決めない仕組み（遷移の間は記号を送らない、など）は無い。今は `undefinedSettle` と `transientSettle` で吸収している。
- 観察（第一版の評価）: C# プローブの値が、同じ瞬間の UIA の値より約 0.5 秒遅れて届いたことがある（原因は未調査。プローブの背景スレッドの待ちか、パイプの接続のし直しが疑わしい）。モデルでは、同じ瞬間を表す値を別の経路（プローブと UIA）から混ぜて1つの状態の条件にしない。
