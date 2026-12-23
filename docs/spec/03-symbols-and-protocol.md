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

特別なキー `window.state`（1.44A、D-3、`uia` の端末だけ）: 主ウィンドウの状態 `normal / minimized / maximized / hidden`（Win32 の `IsWindowVisible` / `IsIconic` / `IsZoomed` で読む。UIA を通さない。隠れているが先）。モデル・シナリオがこのキーを書いたときだけ送る。要素の名前 `window` / `ui` / `process` は予約（エージェントが自分で読む値の名前。`screens` の `elements` に書くと検証で誤り）。

全体（`full`）を送る時: 端末の設定直後、ホストとつながった直後、ホストの要求時（連番の飛び）。ホストの `SequenceTracker` は `full` を受けたら、その連番を基準に作り直す。

借りたプロセス（`attach`、1.4A）が終わったら `exited` にする（自分で起動していないプロセスは、終了後に終了コードを読むと例外になることがあるため、`crashed` と区別しない）。

### 3.1.1 送る契機

- 参照要素のポーリング（既定 100ms、`system.yaml` の `poll`）[仮案-04]。
- 変化のきざしがあれば周期を待たずに読む: ダイアログの見張り（下）、UIA のウィンドウが開いたイベント、Web の MutationObserver（20ms でまとめる）、プローブの申告。
- **一瞬だけのダイアログ**: UIA の端末では、対象プロセスのトップレベルのウィンドウを 25ms ごとに数える見張り（`EnumWindows` だけで UIA を通さないので、対象アプリに負荷をかけず、参照要素の探し直しでポーリングが遅れている間も動く）と、UIA のウィンドウが開いたイベント（ルートの Subtree。持ち主のあるダイアログは持ち主の子になるため）の両方で、新しく開いたダイアログを捕まえる。捕まえたダイアログは、次の読み取りで既に閉じていても、まずダイアログのある記号を1件送ってから今の状態を送る（S-2 の代わりに実装で対処、[仮案-07]）。ダイアログの ID はウィンドウのタイトルから決める（UIA の Name は WPF では中身の文字のことがある）。Web のダイアログ（alert など）は記録してから 0.3 秒後に閉じる。
- **主ウィンドウの選び方**（1.36A、X-2、[仮案-63]）: 対象のプロセスの表示中のトップレベルの窓（補助ウィンドウを除く）のうち、持ち主（Owner）の無いもの。`screens` の `main`（題名・クラスの正規表現、04 §4.2）があれば当てはまる窓だけ。無ければ題名のある窓を選び、題名のある窓が無ければ題名の無い窓を選ぶ（1.35A までは題名のある窓だけを待ったので、題名の無い主ウィンドウの対象は起動できなかった、S-8）。今の主ウィンドウは、規則に当てはまる・題名がある間は保つ（ほかの題名のある窓が手前に出ても乗り換えない）。題名の無い窓で始まり後から題名のある窓が出たら乗り換え、参照要素を探し直す。選び方は Core の純粋関数 `ScreenResolver.MainWindow`。起動（`launch`）は主ウィンドウが選べた時点で終わり、応答に `title` を付ける。時間切れの誤りには開いている窓の一覧（題名の先頭 40 字・クラス・持ち主の有無）を付ける。`main` に当てはまらない窓しか無いときは、記号の `dialog` にその窓の ID（ダイアログの名前づけ、無ければ題名）を入れ、`process.state` は `running` のまま（起動し直した後の確認窓が主ウィンドウとして扱われ、`screen=- dialog=-` で何の窓か分からなかった、試用 E）。
- **隠れた主ウィンドウを保つ**（1.44A、D-3、[仮案-76]）: 今の主ウィンドウが表示されなくなっても（`Hide()`）、窓がまだあり（`IsWindow`、同じプロセス）、ほかに主ウィンドウに選べる窓が無いか、選べる窓がダイアログの規則（`dialogs`）で名前づけされる間は、主ウィンドウとして保つ。名前づけされない窓が選べるなら、今までどおり乗り換える（隠して残すスプラッシュから本当の主ウィンドウへ）。規則は Core の純粋関数 `ScreenResolver.KeepHiddenMain`。隠れている間: 隠れた窓の要素は UIA の木に出ない（S-11）ので UIA を呼ばず、画面と参照要素の値は最後の値のまま保つ（`ui.blocked` は付けない）。記号の `dialog` は表示中の窓から決め、表示中の窓はすべてダイアログとして見張る。`window.state` は `hidden`。主ウィンドウの要素への操作は、戻るまで `actWait` まで待ち、上限で誤り `main window is hidden (dialog '<ID>' is open)`（`in:` の要素は待たずに操作する）。`check` は要素を探さず窓だけ返す。戻ったら要素を探し直す。エージェントのログに `main window hidden; kept as the main window (open: …)` / `main window shown again`。1.43A までは、ログインの窓などで主ウィンドウを隠す対象で、持ち主の無いダイアログが主ウィンドウに選ばれ、画面もダイアログも `-` になった（S-11 の M-3）。
- **補助ウィンドウは数えない**（1.28B で足した）: 対象のプロセスのウィンドウでも、クラス名が次のものは、ダイアログにも主ウィンドウの候補にもしない。見張り・UIA のウィンドウが開いたイベント・状態の読み取りの、すべての経路で同じ一覧を使う。
  - `IME`、`MSCTFIME UI`（入力方式）、`tooltips_class32`（ツールチップ）
  - `PseudoConsoleWindow`、`ConsoleWindowClass`（コンソールのウィンドウ）: `python.exe` や `node.exe` のようなコンソールのプログラムを、コンソールを持たない親（トレイ常駐のエージェントなど）から起動すると、疑似コンソールのウィンドウが対象のプロセスのウィンドウとして見える（S-6）。試験の対象の画面になることは無い。
  - 一覧は固定（定義では変えられない）。ほかの補助ウィンドウが見つかったら、端末ごとに足す設定を考える（改善案の検討 §2.2）。
- **ポップアップの窓も数えない**（1.38A、W-8、[仮案-68]）: スタイルに `WS_POPUP` と、拡張スタイルに `WS_EX_TOOLWINDOW` と `WS_EX_NOACTIVATE` の両方を持つ窓。WPF の `Popup` が作る窓で、コンボの一覧・メニューの子メニュー・DatePicker のカレンダー・`Popup`・ツールチップがこれに当たる（S-9 で測った。どれも持ち主のある題名なしの `HwndWrapper`）。1.37A までは、これらが開くたびに `untitled HwndWrapper` のダイアログとして記録され、未定義の状態になった。題名の無いダイアログ（`Owner` 付きの `Window`）と枠の無い窓（`WindowStyle=None`）は `WS_EX_NOACTIVATE` を持たないので、今までどおりダイアログになる。ポップアップの窓は、ダイアログ・主ウィンドウの候補・操作の呼び出しの間に開いた窓（§3.1.4 の `pending` とふさがり）のどれにもしない。中の要素は UIA の木で持ち主の窓の下に出るので、今までどおり読め、操作できる。ポップアップが開いたことは見張り（25ms ごと）で知り、見つかっていない要素の探し直しの間隔を戻してすぐ探す（ダイアログでなくなったので、戻さないと子メニューの中の要素が最大 2 秒見つからなかった、S-9）。証拠の画像（スクリーンショット）と要素の木には含める。判定は Core の純粋関数 `WindowKinds.IsPopup`。WinForms のドロップダウン・Win32 のメニュー（`#32768`）は測っていない。

### 3.1.2 属性の読み方

| 属性 | UIA（WPF / WinForms） | Web |
|---|---|---|
| `exists` | 見つかり、かつ画面外でない | 見つかり、かつ表示されている |
| `visible` | `!IsOffscreen` | 大きさがある |
| `enabled` | `IsEnabled` | `!disabled` |
| `value` | ValuePattern の値、無ければ Name。パスワード欄は `filled` / `empty`（2.3-6）。1.38A（W-3）: Value が空でも Text パターンの文字（伏せ字）があれば `filled`（WPF の PasswordBox は Value を常に空で返す、S-9）。1.39A（W-4）: ValuePattern が無いときは、次の順で最初にあるもの: RangeValue の値（数。Slider・ProgressBar）→ Selection パターンの選択の最初の Name（編集できないコンボ・一覧。選択が無ければ `""`）→ Text パターンの文字（RichTextBox。末尾の改行は落とす）→ Name | input / textarea / select は value、それ以外は textContent。パスワードは `filled` / `empty` |
| `text` | Name | textContent |
| `checked` | TogglePattern（オン `true`、オフ `false`、中間 `"indeterminate"`）。1.38A（W-1）: TogglePattern が無ければ SelectionItem の `IsSelected`（ラジオボタン・タブ・一覧の項目）。どちらも無ければ `null`（1.37A までは ToggleState をそのまま読み、ラジオボタンは選ばれていても `false`、三状態の中間も `false` だった、S-9）[仮案-69] | `checked` |
| `expanded` | 1.39A（W-5）: ExpandCollapse パターンの状態。開いている（一部を含む）`true`、閉じている `false`、子の無いノード（LeafNode）とパターンの無い要素は `null`。Expander・ツリーのノード・コンボ・子のあるメニューの項目 | （無い。`null`） |
| `count` / `items` | 子の ListItem / DataItem / TreeItem の数・Name の並び | select は option、それ以外は子要素の数・textContent の並び |
| `selected` | 1.38A（W-2）: Selection パターンの選択の最初の Name（タブ・閉じたままのコンボ・カレンダーも読める）。Selection パターンが無ければ、子の ListItem / DataItem / TreeItem のうち選ばれているものの Name（1.37A までの読み方。タブは子の種類が違い、閉じたままのコンボは子が木に無いので `null` だった、S-9） | select の選択中の option |
| `selectedItems` | 1.38A（W-2）: Selection パターンの選択のすべての Name（ツリーの順）。複数選択の一覧用。選択が無ければ `[]`、Selection パターンが無ければ `null` | select の選択中のすべての option、select でなければ `null` |
| `covered` | （無い。書くと検証で誤り） | 1.25A（G-13）: 表示されているのに、中心の点で一番上にあるもの（`elementFromPoint`）がその要素でも子孫でもない（知らせやかぶせ物の下にあって押せない）。中心が表示域の外なら `false`（スクロールすれば押せるため）。`pointer-events: none` のかぶせ物は数えない（押すのを妨げないため）[仮案-51] |

要素名は、`screens/<端末>.yaml` の `elements` に書いた探し方（UIA: `id` / `name` / `path`、Web: `css`）、書かなければ AutomationId（UIA）/ `data-testid` か `id`（Web）。

Web の `css` が複数の要素に当たるときは、**最初の1つ**（文書の順）だけを読む。`items` / `count` はその要素の**子**の文字・数。行が入れ子の一覧（札・名前・図が1行にある SPA の一覧など）では、子の文字が混ざる（`100%billing-api` のように）。

- **当たったすべての要素**（1.19A、G-1）: 要素に `all: true` を書くと、`items` = 当たった各要素の文字、`count` = 当たった数、`exists` = どれかが表示されている。`:has()` で行を絞れば、条件で絞った一覧（赤い札の行の名前だけ）になる。ほかの属性（`text`、`enabled` など）は最初の要素。操作（click など）も最初の要素。
  - UIA（1.26A、G-1 の残り）: `id`（AutomationId）か `name` に当たる**すべての子孫**。`path` を書くと、経路の最後の要素（入れ物）の下だけを探す。`all` では、経路の各要素を**子孫**として順にたどり（`all` の無い要素の `path` は各段が子）、当たる要素も入れ物の子孫から探す（WPF の一覧は ScrollViewer などの AutomationId の無い要素の下にあり、行（ListItem）も AutomationId を持たないことが多く、行の中の文字は孫以下になるため）。`path` が無ければウィンドウ全体の下。`items` = 当たった各要素の Name（ツリーの順）、`count` = 当たった数、`exists` = どれかが画面外でない。WPF では DataTemplate の中の `x:Name` が行ごとの同じ AutomationId になる。行の数が変わるので、**読むたびに探し直す**（入れ物は保持する）[仮案-52]。UIA には `:has()` に当たる絞り込みは無い（条件で絞るには、対象側で行の状態に応じた AutomationId を付ける）。
- 1.40A（W-9・W-10、`uia`）: 要素の `itemName: text` は、項目の名前（`items` / `selected` / `selectedItems` / 選択から読む `value`）を項目の中の最初の文字の要素から取る。要素の `cell: { row, column }` は表の 1 つのセルを読む（04 §4.2）。
- CSS のセレクタの一覧（`a, b`）は「どちらかに当たれば `exists` が true」として使える。
- 読み取りは1回の `EvaluateAsync` で全部のキーを読む。Playwright が返すオブジェクトに付く `$` で始まる項目（`$id` など、直列化の印）はキーとして扱わない。書き方に誤りのある CSS は、その要素だけ読み取りから外す（`querySelector` が例外を出すと全部の値が読めなくなるため）。

文字列の値にはマスクをかける（既定 `datetime`, `guid`。要素ごとに `digits` などを足せる）[仮案-08]。

### 3.1.3 UIA の参照要素の探し方（S-1 の結果）

- 一度見つけた要素は保持し、値は `GetCurrentPropertyValue` で読む（キャッシュ要求は使わない）[仮案-04]。
- 探し直すのは、ウィンドウのタイトル（画面）が変わったときと、見つかっていない要素があるとき。見つからない要素は 0.3 秒から倍々で最大 2 秒の間隔で探し直す（探索は対象アプリに負荷をかけるため）。ウィンドウが開いたイベントで間隔を戻す [仮案-05]。
- 探索は、経路（`path`）があれば `Children` でたどり、無いものは AutomationId / Name の OR 条件1回の `FindAllBuildCache` で探す。
- プローブが申告するキー（例: `app.sending`）の「要素」は UIA で探さない。
- ダイアログの中の要素: 参照要素は主ウィンドウの下を探す。**持ち主のあるダイアログ**（WPF の `Owner` を指定した `ShowDialog`、持ち主を渡した `MessageBox`）は UIA のツリーで持ち主の子になるので、今の探し方で中の要素を読み・操作できる（1.36A に S-8 で確かめた。題名の無いダイアログの中の欄への入力・ボタン・`MessageBox` のボタン）。持ち主の無いダイアログ（WPF の `Owner` を付けない `ShowDialog` など）の中の要素は主ウィンドウの下に無い（1.37A の前に S-8 で確かめた。WPF はその窓に隠れた持ち主を付けるので、主ウィンドウには選ばれずダイアログとして数わる）。1.37A（X-4）: 要素の定義に `in: <ダイアログの ID>` を書くと、その ID に当たるダイアログの窓の下を探す（04 §4.2）。ダイアログが無い間は見つからない扱い（`exists` は false）。
- 1.37A（X-10、利用者の決定 2.7-6）: 要素の定義の `button: <ID>`（`in:` と組で）は、UIA でなく Win32 で扱う。`in` に当たるダイアログの窓のうちクラスが `#32770`（標準のダイアログ）で、子にクラス `Button` でその ID（`GetDlgCtrlID`）の窓があるもの。読める属性は `exists`（見えている）・`enabled`・`text`（窓の文字）。押す（`click`）は `PostMessage(ダイアログ, WM_COMMAND, ID, ボタン)`。キー入力・マウスの偽装、フォーカスの移動はしない。system.yaml の端末に `win32Dialogs: true` があるときだけ（エージェントも確かめる。無ければ誤り `win32 dialog buttons are not allowed on terminal '<端末>' (win32Dialogs)`）。ID は Windows の決まり（1 OK、2 キャンセル、6 はい、7 いいえ。OK だけの `MessageBox` の OK は 2）[仮案-66]
- 1.40A: 消えかけている要素（コンボの一覧が閉じる最中など）では UIA の `FindAll` が null を返すことがある。null は「当たり無し」とし、1 つの値の読み取りの誤り（null・型の違い）はその値だけを null にして、ほかの値は読み続ける（1.39A までは、その周期の読み取り全体が失われ、全部の値が null の記号になった。S-9）。読み取りの誤りはエージェントのログに例外の種類と一番上の呼び出し元を出す。
- UIA のウィンドウが開いたイベントの受け手は、`[ComVisible(true)]` の public クラスにする（COM から呼ばれるため）。
- 1.12A: 画面 ID（タイトル）が変わったら、保持した参照要素を捨てて探し直す（同じ AutomationId の要素がページごとにあると、前のページの要素を読み続けるため。自己試験で見つけた）。
- 1.26A: `all: true` の要素は、入れ物（`path` の最後の要素、無ければウィンドウ）だけを保持し、読むたびに入れ物の下を1回の `FindAllBuildCache`（Name と画面外かどうかを一緒に取る）で探す。探索の重さは入れ物の下の要素の数で決まる（S-1: ウィンドウ全体の探索は1回 1.5〜2.4ms で、その間対象アプリが1コアを使う）ので、`path` で一覧に絞ることを勧める [仮案-52]。
- 1.42A（N-2）: **操作する要素も先に探し、操作に使い回す** [仮案-74]。ホストは端末ごとに操作する要素のキー（モデルの探索の操作の `click` / `type` / `select`、シナリオの `do` の `click` / `type` / `select` / `addSelect` / `expand` / `collapse`。`DefinitionSet.ActionKeys`）を configure の `targets` で渡す。エージェントは、参照要素を探すとき（画面が変わったとき、見つかっていない参照要素を探し直すとき）に、見つかっていない `targets` も同じ1回の探索の条件に足す。`targets` だけのために探すのは、画面（タイトル・画面 ID）が変わったときと、その後の 3 回（0.3・0.6・1.2 秒の間隔）だけ（タイトルが先に変わり中の要素が後からできる画面のため。ほかの画面の要素を探し続けて対象に負荷をかけないように）。操作（`act`）は、保持している要素（参照要素・先に探した要素・前の操作で見つけた要素）があればまず使う。使う前に1回の `BuildUpdatedCache` で、プロセス ID・押せるか（enabled）・画面外でないかを読み、プロセスが違う・画面外・COM の誤り（要素が消えた）なら捨てて今までどおり探す。`in` / `all` / `cell` の要素は使い回さない（いつも探す）。操作で新しく探した要素も保持する。保持した要素は画面（タイトル）が変わると捨てる（参照要素と同じ）。画面外を確かめるのは、同じタイトルのまま隠れた（WPF の Collapsed）要素を押さないため（探し直しでは見つからない要素）。ねらい: 2 台の構成の VM で、操作の時間の大部分が要素を探す時間だった（1.41A で測った。`reception2` の `click btnSubmit` は 550 ms のうち find 455 ms、PC では 15〜18 ms）。応答の `reused: true` = 保持した要素を使った。
- WinForms の ListBox は、一覧の作り直し（`BeginUpdate` / `Items.Clear` / `AddRange`）の間に読むと一瞬（10〜16ms）空に見える。判定はこれを「一瞬だけの値」（`transientSettle`、05 §5.1）として扱う。

### 3.1.4 ふさがない操作とふさがり（1.37A、X-8・X-9）

対象が UIA の呼び出しの処理の中でモーダルを開くと（WPF の欄への入力の変更の処理、WinForms のボタンの処理など）、その呼び出しはモーダルが閉じるまで戻らず、**対象のプロセスの UIA 全体が止まる**（S-8。別のプロセスからの読み取りも戻らない）。1.36A までは操作が 15 秒で時間切れになり中断し、その間その端末の読み取りも止まった。

- 操作（`click` / `type` / `select`）の UIA の呼び出しは、専用のスレッドで行う。次のどれかで応答を返す: (1) 呼び出しが戻った、(2) 呼び出しの間に対象のプロセスに新しいトップレベルの窓が出た（Win32 の `EnumWindows` で見る）。1.38A（W-8）: ポップアップの窓（§3.1.1）は数えない（コンボの `select` が一覧を開くたびに `pending` にならないよう）、(3) 1 秒たった。(2)(3) は応答を `pending: true`（(2) では開いた窓の記述 `window` も）にして、ホストはステップを続ける。呼び出しが後で戻ったら、エージェントは `action` のメッセージ（下）を送る [仮案-64]。1.36A までの「WinForms の Invoke は 2 秒で戻らなければ押せたものとする」はこれに置き換えた
- **ふさがり**: 操作の呼び出しが戻らない間と、呼び出しの間に開いた窓がまだ開いている間（呼び出しが時間切れで戻った後も）は、その端末を「ふさがり」とし、対象の UIA を呼ばない（止まった読み取りでポーリングの周期全体が遅れるため）。その間の記号は、画面と参照要素の値を最後の値のまま保ち、`ui.blocked: true` を足す（ふさがりが終われば `null`）。ダイアログは Win32（窓の題名・クラス・本文）で決める。Win32 の `button` の要素（上）は読み続ける。`tree`（要素ツリーの証拠）はふさがりの間は誤り `target UI is blocked by a modal dialog` を返す（スクリーンショットは撮る）[仮案-65]
- エージェントは UIA の呼び出しの時間切れ（`IUIAutomation2.TransactionTimeout`、プロセス全体に効く）を 5 秒にする。ふさがりが始まったとき既に読み取りの途中だった呼び出しも、これで戻る（S-8 の追加の測定: 上限 1.5 秒で 1.6 秒の `UIA_E_TIMEOUT`）。大きな画面の探索を時間切れにしないよう、測った値より長くとる [仮案-65]
- **モーダルの下を押さない**（1.44A、D-0、[仮案-77]）: 操作（`click` / `type` / `select` / `addSelect` / `expand` / `collapse`）の前に、要素の入ったトップレベルの窓が Win32 で無効（`IsWindowEnabled` が false）なら、要素の UIA の `IsEnabled` が true でも「押せない」とし、押せるようになるまで `actWait` まで待つ（上限で今までどおり操作の失敗＝中断）。WPF はモーダル（`ShowDialog`）の間、持ち主の窓を Win32 で無効にするだけで UIA の `IsEnabled` は変えないので、1.43A までは人には押せないモーダルの下のボタンを押せてしまい、処理も動き、シナリオは誤って合格した（S-11 の M-1・M-2）。要素の窓は、要素から親へ（Raw view）たどって最初に窓のハンドルを持つものの `GA_ROOT`（持ち主のあるダイアログの中の要素は UIA の木で持ち主の子になるので、探した根の窓とは限らない）。たどれなければ探した根の窓（主ウィンドウか `in:` のダイアログ）。対象のプロセスの表示中の窓がすべて有効なら UIA を呼ばない（いつもの操作では手間が増えない）。読み取りの `enabled` 属性は UIA の値のまま（WPF のモーダルの下のボタンは灰色にならず、人の見た目と同じ）。
- **待ちの理由を名指す**（1.44A、D-2）: 操作の前の待ちの誤りの文に、開いているダイアログを付ける。窓が無効: `element not enabled: <要素> (window '<題名の先頭 40 字>' is disabled while dialog '<ID>' is open) (waited 3.0s)`。要素が見つからない・UIA で押せない: `element not found: <要素> (dialog '<ID>' is open)` / `element not enabled: <要素> (dialog '<ID>' is open)`。ダイアログは主ウィンドウ（無効な窓）以外の表示中の窓のうち、押せる窓を先に選び、ID はダイアログの名前づけ（無ければ題名）。待った後に通った操作は、エージェントのログに `<操作> <要素> waited <ms>ms: <理由>`。
- **埋め込まれたブラウザーの要素も操作する**（1.49A、[仮案-85]）: 操作する要素は、対象のプロセス自身の要素か、**対象のプロセスの子孫のプロセスの要素**（WebView2・CEF・Electron のように、対象の窓の中に別のプロセスが描く画面）。要素はいつも対象の窓（主ウィンドウか `in:` のダイアログ）の UIA の木から探すので、「対象の窓の中にある」と「対象が起動した子孫」の両方がそろったときだけ通る。子孫かどうかは、要素のプロセス ID から親をたどって決める（プローブの対応付けと同じ `Ancestors`、16 段まで）。子孫と確かめたプロセスは対象のプロセスが同じ間だけ覚え、違うと分かったプロセスは覚えない（PID は使い回されうる）。初めて子孫のプロセスの要素を操作するとき、エージェントのログに `<端末>: operating elements of child process <名前> pid=<n> (inside the target window)` を出す。1.48A までは対象のプロセス自身の要素だけで、WebView2 の画面のボタンは `element <key> does not belong to the target application` で中断した（読み取りはできた）。変えないもの: 標準のダイアログへの `WM_COMMAND`（1.37A、対象のプロセスの窓だけ）、操作の記録（`observe --draft`、対象のプロセスのイベントだけ）
- 判定でのふさがりの扱いは 05 §5.1.1

### 3.1.5 AT-SPI の端末（`adapter: atspi`、1.52A、Linux 対応 L-2）[仮案-88]

試作 S-13（GTK）・S-14（Qt）で確かめた形。エージェント（Linux）が AT-SPI の D-Bus を直接呼ぶ（`AtspiBus`、Tmds.DBus.Protocol、MIT）。判断は Core の `Accessibility/AxTree`（純粋関数）。

- **つなぐ**: セッションのバスの `org.a11y.Bus.GetAddress` → AT-SPI のバス。無ければ構成の誤り（「デスクトップのセッションで動かすか、`scripts/linux-session.sh`」）。
- **対象のアプリ**: レジストリの子のうち、バスの名前の持ち主の PID（`GetConnectionUnixProcessID`）が、起動した（借りた）プロセスかその子孫のもの。ほかのアプリの要素は読まない・押さない。
- **木の写し**: 読むたびにアプリの木を写す（役割の数・状態・accessible id・名前、入力欄は Text、スライダー・数の入力は Value、パスワード欄は入力の有無だけ）。表示中（SHOWING）でない枝の下は読まない。ただしコンボ・一覧の子は読む（閉じたコンボの items を数えるため）。上限 3,000 個。**1.57A（試作 S-16）から幅優先で、段ごとにその段の全部の要素への呼び出しを並べて投げる**（往復を待つ回数が段の数になる。500 要素で約 70 ms、2,000 要素で約 0.7 秒、表 1,000 行で約 0.3 秒）。上限は浅い段から使う（1.56A までの深さ優先では、大きな表のスクロールの外のセルが上限を使い切り、表の後ろの要素を取り逃した）。**役割は数で比べる**（`GetRoleName` の文字は道具で違う、S-14）。
- **主ウィンドウとダイアログ**: アプリの直下の表示中の窓のうち、ダイアログ（役割 ALERT・DIALOG・FILE_CHOOSER、または MODAL）でない最初のもの（`main.title` があれば題名が当たるもの）が主ウィンドウ、ダイアログはダイアログの規則（題名と本文）で名前を付ける。Qt の QWidget の窓の役割は FILLER のことがあるので、役割では主ウィンドウを決めない。**1.57A（試作 S-16）: 主ウィンドウの中の表示中の DIALOG / ALERT もダイアログ**（Qt Quick の `Dialog` はアプリの直下でなく主ウィンドウの子に出る。一番外側のものだけ）。その枝は主ウィンドウの写しから外す（中の要素はダイアログの下で探し、モーダルの下を押さない規則も同じに効く）。並びはアプリの直下のダイアログが先。
- **要素**: `id`（書かなければ要素の名前）が accessible id の全体か最後の区切りと同じもの。`path` は id の区切りにその並びが順に入っているもの。`name` は名前。表示中のものだけ。`in` があればそのダイアログの下、無ければ主ウィンドウの下。
- **属性**: uia と同じ名前（03 §3.1.2）。`text` は入力欄は Text、ほかは名前（パスワード欄は null、`filled` を使う）。`value` は Value か文字。`checked` は CHECKED（INDETERMINATE は `"indeterminate"`）。`count` / `items` は子孫の項目（一覧の項目・表のセル・ツリーの項目・タブ・メニュー）、`selected` は項目なら SELECTED、入れ物なら選ばれた最初の項目の名前。
- **操作**: `click` は Action の名前で選ぶ（click / press / activate / toggle / jump の順。Qt は Press・Toggle、GTK は click）。`type` は EditableText の SetTextContents、`select` は項目を名前で探して親の Selection の SelectChild。押せる（SENSITIVE）まで `actWait` まで待つ。**モーダルのダイアログが開いている間は、主ウィンドウの要素を押さない**（`in` の要素は押せる）。合成の入力（キー・マウス）は使わない。
- **プローブ（1.53A）**: プローブの画面・値が AT-SPI より優先（uia と同じ）。プローブが申告する要素は AT-SPI で探さない。プローブへの命令（`do: { probe: … }`）も書ける。
- **ダイアログの扱い（1.54A）**: `dialogs:`（04 §4.3）を書ける。ホストが答える仕組みは uia と同じ。エージェントは、`in` の無い要素が主ウィンドウに無ければ開いているダイアログの中を探す（`do` のボタン。ダイアログの中で見つけた要素はモーダルの間も押せる）。`wait` のダイアログが開いている間は、操作の待ちを「見た時刻 + 上限」まで延ばす。到達の待ちの延長は Core の判定（uia と同じ）。
- **証拠の画像**（1.56A、試作 S-15、[仮案-90]）: X11 の上の対象のプロセス（とその子孫）の窓を、libxcb（MIT/X11 のライセンス、OS のもの。同梱しない）の P/Invoke で撮る（エージェントの `X11Capture`）。窓はルートの直下（ウィンドウマネージャーがあればその枠）を単位に、深さ 3 までの子の `_NET_WM_PID` で見分け、表示中のものを上（手前）から撮る（ダイアログ・開いたコンボの一覧も別の画像。題は `_NET_WM_NAME`、無ければ `WM_NAME`）。**どこから撮るか**: 基本はルートの同じ範囲（見えているとおり）。対象でない窓が上に重なっていれば、その窓は窓そのものから撮る（隠れた部分は黒、ほかのアプリの中身を写さない）。決め方は Core の `Imaging/CaptureSource`、画素の変換（32・24 ビット/画素、LSB / MSB、視覚の色のマスク）は `Imaging/Pixels`、PNG は `Imaging/Png`（依存なし）。`DISPLAY` が無い・つながらない・libxcb が無い・扱えない画素の形・対象の窓が X11 に無い（Wayland のそのままの窓）ときは画像なしで、理由をエージェントのログに 1 回だけ。
- **確かめた Qt**（試作 S-14・S-16）: PySide6 6.12 の Widgets と Qt Quick（`objectName` が id の経路に出る）、C++ の Qt 6.4.2 の Widgets（**accessible id が空**。`name:` で当てる）。Qt Quick の ListView は木に出ず項目だけ（id は型の名前）、閉じた ComboBox は項目を持たない。
- **まだ無いもの**: Wayland のそのままの窓の画像（ポータル。L-4）、要素の使い回し（[仮案-74] の保持。毎回写す。まだ無い要素の出現を知るのに写し直しが要るので、AT-SPI のイベントで写し直す仕組みと一緒に、試作 S-16 の結果 §4）、イベントでの起こし（ポーリングだけ）、プローブ（Linux のパイプ）。
- [仮案-88]: 上の照合・窓の決め方・木の写し方（表示中の枝だけ、毎回、1.57A から幅優先・並べて投げる）。確定の条件: C++ の Qt・GTK4・大きな画面（数百要素）で、照合の誤りと読み取りの時間が問題にならないこと。S-16（2026-12-13）: C++ の Qt 6.4 は照合は `name:` で成り立つ、500 要素までは周期（100 ms）に収まる、2,000 要素で約 0.7 秒（残る。使い回しで解く）。GTK4 は未確認。

### 3.1.6 Android の端末（`adapter: android`、1.62A）[仮案-92][仮案-93][仮案-94]

検討 [android-support-2026-12-19.md](../proposals/android-support-2026-12-19.md)（§9 が S-17 の結果を受けた形、Q-1〜Q-10 は利用者の決定）。エミュレータの上の対象アプリを、**対象のアプリには何も入れず**、エミュレータに入れる StateScope の**橋渡し**（テスト用 APK、`UiAutomation`、root 不要）で読み・操作する（要件 2.9-5 を 2026-12-19 に見直し）。流れと判断は Core の `Android/`（`AndroidSession`・`AndroidAx`・`AndroidWindows`・`AndroidDeath`・`AndroidReadPlan`。adb と橋渡しは差し替えられ、単体テストは偽物）、エージェントの `AndroidAdapter`・`Adb`・`BridgeClient`・`EmulatorHost`（Windows・Linux の両方の TFM）は本物をつなぐだけ。

- **つなぐ**: adb は利用者が入れる（Android SDK の platform-tools。同梱しない。場所は `STATESCOPE_ADB` → `ANDROID_HOME` / `ANDROID_SDK_ROOT` → PATH）。`android.serial` は動いているエミュレータ、`android.avd` はエージェントが `emulator -avd … -no-window -no-audio -no-boot-anim -no-snapshot-save` で起動し、`sys.boot_completed` を待つ（180 秒。止めるのは自分で起動したものだけ）。
- **橋渡し**: `dev.statescope.bridge` が入っていなければ入れる（`android.bridge: auto`、既定。`off` なら誤り）。APK は `STATESCOPE_BRIDGE_APK` か、エージェントの隣の `tools/android/statescope-bridge.apk`。`adb shell am instrument -w -e port 7720 -e token <起動ごとの乱数> dev.statescope.bridge/.Bridge` で起動し、`adb forward tcp:0 tcp:7720` の PC の側のポート（127.0.0.1）に TCP でつなぐ。1 行 1 件の JSON、最初に `{"op":"hello","token":…}` → `{"ok":true,"protocol":1}`（版が違えば `auto` は入れ直す）。要求: `windows`（窓の一覧: `id` / `type` / `layer` / `active` / `focused` / `title` / `pkg` / `b`、全体に `display` `{w,h}`・前面の `activity`・変化のイベントの通し番号 `seq`）、`find`（`specs: [{key, id, name, deep}]` → `hits: {key: [節]}`。候補を返すだけで、当たりは Core が決める。1.63D: 値の無いキーは送らない。橋渡しは JSON の null を「無い」と読む — Android の `org.json` の `optString` は null を文字 `"null"` にするので、1.63B までは `"id": null` を送った `name:` の要素がすべて見つからなかった）、`tree`（窓ごとの木の全体。証拠・`explore`）、`act`（`ref` / `action`: click・set_text / `value` / `max_up` → `performed` / `via_ancestor` / `error`）、`back`。節は `ref` / `id`（資源の id）/ `cls` / `text` / `desc` / `hint` / `st`（clickable 1・enabled 2・checked 4・checkable 8・selected 16・focused 32・password 64・visibleToUser 128・editable 256・scrollable 512）/ `win` / `anc`（祖先の短い id、外側から）/ `ch`。応答は 1 回で書く（S-17: 2 回に分けると遅延 ACK で遅くなる。こちらも `TCP_NODELAY`）。1 回の呼び出しの時限 5 秒、超えた接続は捨てて次の呼び出しでつなぎ直す。1.63A: 橋渡しは `android/bridge/`（Java・依存なし、`build.py` で Gradle なしに作る。PC ごとの鍵で署名し、別の鍵の橋渡しが入っていればエージェントが消して入れ直す）。1.63A の手元確認で API 35・33 のエミュレータで動いた（約束 35/35・33/35）。 1.63A で足した約束（A-1 の測定を受けて）: `windows` に `pkg`（前面の Activity を返すパッケージ）を渡す。窓のルートは橋渡しの中で 300 ms の時限で読み、超えた窓は `blocked: true`（主スレッドが止まったアプリは木の読みが約 5 秒止まる）、パッケージは前に読めた値。前面の `activity` は窓の状態の変化のイベントのクラス名（Dialog・Popup・`android.widget.`・`android.view.` は除く）。1.63B: そのパッケージのイベントがまだ無ければ、橋渡しが `dumpsys activity activities` の `ResumedActivity` の行から完全なクラス名を求める（1 秒に 1 回まで。ほかのパッケージなら返さない）。`windows` が木を付けるのは SYSTEM の窓と画面より小さい APPLICATION の窓（ダイアログ: 本文で名前を付ける）だけ。`find` / `tree` / `act` は先に `UiAutomation.clearCache()`（Compose は捨てないと古い値: A-1 で 1/20。費用は 1 部品 約 45 ms・木 約 43 ms）、応答の `fresh` はそれができたか（古い API レベルには無い）。1.63B: `clearCache()` が無い API レベル（33 以前。手元確認で床は API 34）では、`find` は当たった節（`deep` なら子孫も）を `AccessibilityNodeInfo.refresh()` で読み直してから返す（手元確認: API 33 で `refresh()` は効く）。応答に `how`（`clear` / `refresh` / `cache`）、`fresh` はキャッシュを捨てたか読み直したら true。木のたどり自体はキャッシュのままなので、当たりの判定は古い文字で行い、返す値は読み直したもの（最終の当たりは Core が読み直した値で決める）。`tree`（証拠・`explore`）は読み直さない（`fresh: false` のまま）。節の `rows` は一覧の `collectionInfo` の行数（木に出るのは見えている行だけ）。`find` は枠組みの id の探し方を使わず木をたどる（Compose の testTag が見えないため）。
- **読み取り**（[仮案-94]、検討 §9.1）: 窓の一覧は毎周期（S-17 で 3〜4 ms）。参照要素の値は、窓の一覧の印（窓の id・種類・パッケージ・題・読めるか、前面の Activity。窓の**数**は使わない）が変わった・`seq` が進んだ・前の読みから 1 秒・前の読みが失敗した、のどれかのときだけ `find` で読み直す。1.63D: 窓の一覧の印が変わってから 1 秒の間は毎周期読み直す（画面の移り変わりの途中は新しい画面の要素がまだ読めないことがあり、API 33 で `back` の直後に 0.7 秒の未定義になった）。その間に見つかった要素の数が変わるたびに、エージェントのログに `after a window change +<ms>: <見つかった数>/<探した数> elements found`（数だけ）。1.63E [仮案-96]: **主ウィンドウ（の窓の id）が替わったのに前面の Activity がまだ前のまま**の間は、画面の移り変わりの途中とみなし、要素を読まずに最後の画面と値を保つ（1.63D の再確認: 2 つ目の画面へ移るとき、前の窓が消えてから新しい Activity の出来事が届くまでの 0.5〜0.6 秒が未定義になった、80 回中 4 回）。Activity が替われば終わり、1 秒を過ぎたら今の窓を同じ画面として読む（同じ Activity が窓を作り直した場合）。始めと受け入れはエージェントのログに 1 行ずつ（`holding the last screen` / `reading it as the same screen`）。主ウィンドウが無い間（ダイアログで隠れる）は数えない（木の全体を毎回読まない: 画面が変わった直後の最初の読みが 0.35〜2.6 秒、S-17）。読めない（時限）か、主ウィンドウが `blocked` のときは、要素を読まずに最後の値のまま `ui.blocked: true`（uia のふさがりと同じ意味）。一覧の `count` は `rows`（全体の行数）、`items` は見えている行だけ。
- **窓**（[仮案-92]、検討 §9.2）: 対象のパッケージの APPLICATION の窓のうち、`main.title` があれば当たるもの、無ければ画面の幅の 98% 以上・高さ 60% 以上のものが主ウィンドウ。題のあるほかの対象の窓はダイアログ（`dialogs:` の規則で名前、無ければ題）、題の無いものはポップアップ（Spinner の一覧など。中の要素は探せる）。**組み込みのダイアログ**: 権限のコントローラのパッケージの窓 = `system.permission`、SYSTEM の窓で中身が読めない（S-17 の ANR）かパッケージ `android` で `aerr_wait` がある = `system.anr`、`aerr_close` / `aerr_restart` / `aerr_app_info` がある = `system.crash`（題は言語で変わるので使わない）。A-1 の測定で ANR の窓の木は読め（9/9）、`aerr_close`（閉じる）・`aerr_wait`（待つ）を `in: system.anr` の要素として押せる（読めないときも ANR とみなす）。システム UI・ほかのアプリの窓は数えない。アプリのダイアログが開くと下の窓は一覧から消える（S-17）ので、その間は画面と、見つからない参照要素の値を最後の値のまま保つ（消えたのでなく読めない）。
- **要素**: `id`（書かなければ要素の名前）は資源の id の短い名前（`com.example:id/btnOk` → `btnOk`。完全な形で書いてもよい。Compose の `testTag` は `testTagsAsResourceId` を有効にしたときだけ id に出る）、`path` は祖先の短い id の並び、`name` は文字か content-desc で、**大文字・小文字を区別しない** [仮案-95]（1.63B。Material のボタンは `textAllCaps` で `Greet` を `GREET` と返す。id は区別する。読んだ `text` の値は表示のまま）。照合と属性の読み方は AT-SPI と同じ `AxTree`（節を `AxNode` に写す。役割はクラス名とフラグから、一覧の子は項目）。`in` はダイアログ（組み込みの名前も）の下だけ。表示中（visibleToUser）のものだけ。
- **操作**: 意味の操作だけ（合成の入力・座標のタップは使わない、検討 Q-3）。`click`（`ACTION_CLICK`。要素そのものが押せなければ押せる祖先へ 3 段まで上り、応答・記録の `act` に `viaAncestor`。要素に `exact: true` なら上らずに誤り `element does not accept click`）、`type`（`ACTION_SET_TEXT`）、`select`（Spinner を押して一覧を開き、文字の項目を押す）、`back`（`GLOBAL_ACTION_BACK`。シナリオでは `do: { back: true }`、1.63B）、`goto`（文字が URI なら `am start -a VIEW -d`、ほかは Activity）。主ウィンドウがダイアログに隠れている間は、主ウィンドウの要素の操作は `dialog '<ID>' is open` で待つ（`actWait` まで）。
- **起動・終了・死に方**（[仮案-93]、検討 §9.4）: 起動は `am force-stop` → `am start -W -n <パッケージ>/<Activity>`（`android.activity` が無ければ `cmd package resolve-activity --brief`）→ `pidof` → 主ウィンドウ（`android.ready`、既定 30 秒）。1.63B: 橋渡しへは `am start` の**前**につなぐ（起動の窓のイベントを聞き逃すと前面の Activity が空のまま残り、`activity:` の画面が決まらなかった: 1.63A の手元確認）。それでも橋渡しが Activity を知らない間は、`am start -W` の答えの `Activity:`（`pkg/.Main` → `pkg.Main`）を使い、そのことをエージェントのログに 1 行書く（橋渡しが知れば橋渡しが勝つ）。失敗したら止めて `notStarted` に戻す。閉じるは `am force-stop`（`closed`）、故障の注入 `kill` も強制停止で `crashed`。プロセスが消えたら（1 秒ごとの `pidof`）`logcat -b events -d` の `am_crash` = `crashed`、`am_kill`（`user request after error`: ANR・クラッシュのダイアログで閉じた）= `crashed`、`am_kill`（`stop …`）= StateScope が閉じたなら `closed`・ほかは `exited`、`am_proc_died` だけ = `crashed`（記録が無ければ `exited`、理由をエージェントのログに）。
- **証拠**: 画像は `adb exec-out screencap -p`（端末の画面全体）、要素ツリーは `tree`（文字はマスク、パスワード欄の文字は入れない）。
- **まだ無いもの**: 1.63B の直しのエミュレータでの再確認（手元の PC）、プローブ（A-4）、借りる（`--attach`）、`launchWith`、見えない行への移動（RecyclerView の `ACTION_SCROLL_TO_POSITION`・Compose のページ送り、A-2）、イベントでの起こし（ポーリングだけ、`seq` で読み直すだけ）、配布物への APK の同梱。

## 3.2 ホストとエージェントの通信

WebSocket（`ws://<address>/ws`）で、JSON のテキスト1件が1メッセージ（`Core/Protocol/Messages.cs`）。

1. ホストが接続し、`{"type":"hello","token":"…","version":"1.0A"}` を送る。エージェントはトークン（固定時間の比較）と接続元 IP（`--allow`）を確かめ、合わなければ切る。
2. エージェントが `{"type":"hello","data":{"agent":"…","time":"…"}}` を返す。
3. 以後、ホストは `{"type":"req","id":N,"op":"…","args":{…}}`、エージェントは `{"type":"res","id":N,"ok":true,"data":…}` か `{"ok":false,"error":"…"}`。
4. エージェントからは随時 `symbol`、`log`（ログ転送）、`cpu`（自身の CPU 使用率、5 秒ごと）を送る。1.37A: `action`（`data`: `term`、`action`、`key`、`ms` = 呼び出しにかかった時間、`timedOut`（UIA の時間切れで戻った）、`error`）は、`pending` で返した操作の呼び出しが後で戻ったとき（§3.1.4）。1.48A: `operation`（`operation`: `term`、`t`、`kind`、`el`、`ctrl`、`name`、`value`、`owner`）は、configure の `recordOperations: true` の uia の端末で人が操作したときのイベント（06 §6.8）。`kind` は UIA の `invoked` / `selected` / `value` / `toggle` / `isSelected` / `expand` / `focus`（ボタンだけ）、WinEvents の `we:state` / `we:value` / `we:selection` / `we:name` / `we:focus` / `we:dialogStart` / `we:dialogEnd`。`el` = 要素の AutomationId（WinEvents の子の項目は空）、`ctrl` = コントロールの種類（UIA の名前か WinEvents の `role N`）、`name` = 名前、`value` = 値（WinEvents の状態は `state=0x…`。パスワード欄は `filled` / `empty`）、`owner` = 持ち主の AutomationId。古いホストは知らない種類を捨てる。

| op | args | 内容 |
|---|---|---|
| `ping` | | エージェントの時刻（時計のずれの記録） |
| `status` | | エージェント名、版、`interactive`、`screensaver`（1.4A）、設定済みの端末 |
| `configure` | `terminals: TerminalConfig[]` | 論理端末を作り直す（前の端末のアプリは閉じる） |
| `launch` / `close` | `term`, `args?`, `env?` | 対象アプリの起動・終了（Web は版を返す。U-8）。1.30A（T-3）: `launch` の `args`（文字列）・`env`（名前 → 値）は、ホストが system.yaml とシナリオの `launchWith` を重ねて置き換えまで済ませた**この起動だけの**値。エージェントは端末の設定の `launch` の `args` / `env` の代わりにそれを使う（設定は変えない。次の上書き無しの起動は設定どおり）。`path` / `workDir` / `url` は受け付けない。`uia` / `log` 以外の端末に来たら誤り |
| `act` | `term, action(click/type/select/goto/reload/probe), key, text?, waitMs?` | 操作。1.36A（X-5）: `waitMs` は要素が見つかり押せる（enabled）ようになるまで待つ上限（ホストがモデルの `settings.actWait` から渡す、既定 3000）。UIA は 100ms ごとに探し直し、上限で `element not found: <要素> (waited 3.0s)` / `element not enabled: <要素> (waited 3.0s)`。1.44A: 要素の窓が Win32 で無効な間（モーダルの下、§3.1.4）と主ウィンドウが隠れている間（§3.1.1）も待つ。文に開いているダイアログを付ける（§3.1.4 の D-2）。1.45A（D-1）: `act` / `prepare` の任意の `dialogWaits: { <ダイアログの ID>: <ミリ秒> }`（ホストがその時点で有効な `wait` の扱いから作る、04 §4.3）。待つ理由が「窓が無効」「主ウィンドウが隠れている」で、開いているダイアログがこの中にあれば、待ちの期限を「そのダイアログを待ちの中で最初に見た時点 + 上限」まで延ばす（UIA の端末だけ）。ホストの要求の待ちも最大の上限だけ延ばす。Web は Playwright の操作の上限にする（0 でも 100ms）。応答は `{ waitedMs }`（UIA で待った時間。待たなければ 0、Web は常に 0）。1.41A（N-1）: 応答に操作の時間の内訳を足す（判定には使わない。遅さの切り分け用）: `findMs`（UIA。要素を探し、押せると分かるまで。待った時間を含む）、`callMs`（呼び出しの時間。UIA は Invoke / SetValue などが戻るまで、`pending` のときは pending で返すまで、Win32 のボタンはダイアログが閉じるのを待つまで。Web は Playwright の操作の全体）、`readMs`（その端末の直前の読み取り 1 回にかかった時間。読み取りと操作は同じ対象の UI スレッドに問い合わせるので、読み取りが重いと操作が待たされる）。1.37A: UIA の呼び出しが 1 秒以内に戻らないか、その間に窓が開いたら `{ waitedMs, pending: true, window? }`（`window` は開いた窓の記述 `"<題名>" <クラス> "<本文の先頭 80 字>"`、§3.1.4）。Win32 の `button` の要素への `click` は `WM_COMMAND` の送付で、応答は `{ waitedMs, method: "win32" }`（§3.1.3）。1.31A（T-2）: `probe`（`key` は空、`text` = 命令の 1 行）は、アダプタに渡さず `TerminalRuntime` が扱い、その端末に対応付く命令用のパイプの接続すべてに `{"cmd":<text>,"id":<連番>}` を書く。`uia` / `log` の端末だけ（ほかは誤り）。接続が無ければ 3 秒まで待ち（起動の直後のため）、無ければ誤り `no probe accepts commands on terminal '<端末>' (the probe must register a command handler)`。1 つの接続への書き込みが 2 秒で終わらなければ誤り。書けたら成功（対象がどう扱ったかは、続く `reach` で確かめる）[仮案-58]。起動したプロセスの、有効な要素だけ。1.23A: Web の端末の `goto`（`text` = 行き先。今のページの URL から解決し、`launch.url` と同じオリジンでなければ断る [仮案-50]）と `reload`（`key` は空）。1.25A（G-13）: Web の click / type / select が 3 秒で終わらないときの誤りは `element not found or not operable: <要素>` に続けて理由を括弧で付ける（`not found` / `not visible` / `not enabled` / `covered by <タグ#id.クラス> "<文字>"`。文字は空白を詰めて 60 字まで、マスクをかける） |
| `prepare` | `act` と同じ（要素への操作だけ） | 1.43A（N-3、04 §4.4 の `sync`）。操作の準備: `act` と同じに要素を探し、押せる（enabled）と確かめる（`waitMs` の待ち・保持した要素の使い回し・`in` / `all` / `cell` も同じ）が、呼ばずにその端末の準備として保持する（前の準備は捨てる）。応答は `{ waitedMs, findMs?, reused?, readMs? }`。`probe` / `goto` / `reload` は誤り。Web の端末は何も探さず、操作を覚えるだけ（Playwright は探すと呼ぶを分けない）。Win32 の `button` の要素は準備では探さず、`fire` で探して押す |
| `fire` | `term, at` | 1.43A（N-3）。その端末の準備を、エージェントの時計の時刻 `at` に呼ぶ（ホストが自分の時刻を、接続のときに測ったずれで直した値）。`at` の 20 ms 手前まで眠り、残りは `Stopwatch` を回して待つ（S-10）。`at` を過ぎていればすぐ呼ぶ。`at` が 5 秒より先なら誤り（時計のずれの誤り）。準備が無ければ誤り `nothing is prepared on this terminal`。応答は `act` と同じ（`findMs` / `reused` / `waitedMs` は準備のときの値）に `lateMs`（呼び始めた時刻 − `at`、ミリ秒、0 以上）を足したもの。準備した要素がその間に消えていたら、呼び出しの誤り（操作の失敗） |
| `full` | `term` | 全体の記号を送らせる |
| `screenshot` / `tree` | `term` | 証拠（PNG の base64 / 要素ツリー。値にはマスクをかけ、パスワードは送らない） |
| `attach` | `term` | 1.4A。起動済みの同じ実行ファイル（`launch.path`）のプロセスを借りる。エージェントの `--allow-attach` が要る。閉じるときは手放すだけ（06 §6.1.1） |
| `kill` | `term` | 1.8A。故障の注入: 対象アプリを強制終了する（閉じた印を付けないので、状態は `crashed` になる）。その端末の設定の `faults` に `kill` があるときだけ受ける（無ければ誤り）。借りたプロセスには行わない。起動し直すのはホストが `launch` で行う。`restart` はホストが `close` → `launch` で行う（op は無い） |
| `inspect` | `InspectRequest`（`term, elements, keys`） | 1.4A。渡した探し方で要素を数え、値を読む（`statescope check`、06 §6.1.2）。`InspectResult`: プロセス、タイトル、URL、ダイアログ、プローブの画面、値、要素ごとの数と誤り、プローブが値を申告している要素の名前 `probeElements`（1.32A。これらは探さない） |

1.48A: `TerminalConfig` の `recordOperations`（既定 false）は、`observe --draft` のときホストが uia の端末に付ける。古いエージェントは無視する（操作は記録されず、下書きは空になる。ホストは操作が 1 件も来なければ注意を出す）。

`TerminalConfig` は、ホストが system.yaml の端末から作る（`TerminalConfigs.For`。起動の設定は項目ごとに写すので、`launch` に項目を足したらここにも足す。1.23A で `locale` が届かなかった）。パスは、ホストで絶対パスにしてから送る [仮案-11]。別の PC のエージェントを使うときは、対象アプリのパスがホストの定義フォルダからの相対で同じになるように置くか、絶対パスで書く。

## 3.3 プローブ

| 版 | 経路 | 形式 |
|---|---|---|
| C# | 名前付きパイプ `statescope-probe`（同じ PC のエージェント） | 1行1件の JSON: `{"screen":"Board"}` / `{"key":"hub.state","value":"接続中"}` / `{"event":"ticket.issued","data":{"number":"A0001"}}`（1.5A） |
| JS | Playwright の `ExposeFunction`（`window.__statescopeProbe`） | 同上（`window.StateProbe.event(name, data)`） |
| Node.js（1.10A） | C# と同じパイプ（`probes/node/statescope-probe.js`） | C# と同じ |

- **Linux（1.53A）**: エージェントは Linux でも受け口を開く。.NET の名前付きパイプは Linux では Unix ソケット `{一時フォルダ（TMPDIR か /tmp）}/CoreFxPipe_<名前>`（命令は `<名前>.cmd`）。起動したアプリには `STATESCOPE_PROBE_PIPE`（名前）に加えて `STATESCOPE_PROBE_SOCKET`（ソケットの場所）を渡す。C# の SDK は同じ名前付きパイプで、Python・Node のプローブは Linux ではそのソケットへつなぐ（無ければ TMPDIR と名前から作る）。つないできた相手の PID は `SO_PEERCRED` で調べ、端末を決める規則（起動したプロセスかその子孫）は Windows と同じ。3 つのプローブの「有効になる規則」は Windows と Linux で同じ（ほかの OS では無効）。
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

**エージェントに読ませるキー（watch）**: ホストが端末ごとに定義から集めて configure で渡す（`DefinitionSet.WatchKeys`）。集める先は、モデルの状態と禁止状態の `expect`、制約のきっかけ（`changes` / `adds` / `removes`）、制約の `then.expect`（1.9A）、制約の `data` の参照（`value` / `in` / `notIn` / `equalTo` / `contains`。`contains` は 1.8B まで漏れていて、値が来ないまま違反になった）、一致の規則の `a` / `b`、画面判定ルールの `exists`、探索の操作の `from`、シナリオの `capture` と `reach.expect`。1.42A（N-2）: configure の `targets` は操作する要素のキー（読まない。先に探して操作に使い回すだけ、§3.1.3）。古いエージェントは `targets` を無視する。ここに無いキーは読まないので、過去の記録を新しいモデルで判定し直すとき、そのときのモデルが参照していなかったキーは null になる。出来事（1.5A）は、モデルの `events` に `probe:` で書いた名前（configure の `probeEvents`）だけを、WebSocket の `{"type":"event","event":{term,t,name,data}}` で送り、ホストは記録の `probe.event`（`msg` = 名前、`data.data` = 値）に書く。エージェントは送る前の出来事を最大 1000 件持ち、あふれたら古いものから捨てる。

## 3.4 未決事項・仮案

- [仮案-02] JSON の項目名（kind / t / term / seq / screen / dialog / values）。第一版の実装はこの形で動いたので、確定してよいかを確認したい。
- [仮案-03] 要素が消えたら null の差分。
- [仮案-07] S-2（イベントとポーリングの併用）は独立のスパイクにせず、実装とサンプルのバグ `flash-dialog`（0.3 秒のダイアログ）で確かめた（07 §7.3）。
- [仮案-08] 既定のマスク。
- [仮案-64] 操作の UIA の呼び出しは、戻るか、新しい窓が出るか、1 秒で応答を返し、戻らないものは `pending`（1.37A、X-8）。代案: 窓が出るまで待つ（窓を出さずに長く処理する操作で止まる）/ 上限を設定にする（`settings.actPending`）。確かめ方: 1 秒を超えて戻る普通の操作（重い保存のボタンなど）を `pending` と記録してよいか、運用試行の対象で見る。
- [仮案-65] ふさがり（操作の呼び出しが戻らない間と、その間に開いた窓が開いている間）は対象の UIA を呼ばず、値を最後の値で保つ。UIA の時間切れは 5 秒（1.37A、X-9）。代案: ふさがりの間も上限を短くして読み続ける（止まった読み取りのたびに周期が上限だけ遅れる）/ 時間切れを設定にする。確かめ方: 数千の要素の画面で 5 秒の時間切れにかかる探索が無いか。
- [仮案-66] 標準のダイアログのボタンは、要素の定義の `button: <ID>` と `in: <ダイアログ>` で書き、Win32 の `WM_COMMAND` で押す（1.37A、X-10、利用者が案 B に決めた）。代案: ボタンの文字（`OK` / `はい`）で指定する（言語で変わる）/ `click` の操作の側に書く（`do: { click: { dialog: …, button: 2 } }`。要素の定義と状態の条件で同じ名前を使えない）。
- [仮案-68] ポップアップの窓は、`WS_POPUP` + `WS_EX_TOOLWINDOW` + `WS_EX_NOACTIVATE` の窓とし、ダイアログ・主ウィンドウ・操作の間に開いた窓のどれにもしない（1.38A、W-8）。代案: クラス名（`HwndWrapper`）と題名なしで見分ける（題名の無いダイアログと区別できない）/ ポップアップを `popup` という別の項目で記号に出す（開いているかを判定に使える。今は `expanded` の属性で代わりにする予定、W-5）。確かめる条件: WinForms・Win32 のドロップダウンとメニュー、サードパーティのコントロールの窓で当たるか
- [仮案-69] `checked` の三状態の中間は文字列 `"indeterminate"`（1.38A、W-1）。代案: `null`（要素が無いのと区別できない）/ `false`（1.37A までの読み方。中間と未選択を区別できない）。確かめる条件: 実際の対象で三状態のチェックボックスを確かめる書き方として困らないか
- [仮案-76] 隠れた主ウィンドウは、窓が残っていて、ほかに選べる窓が無いか、選べる窓がダイアログの規則に当たる間は保つ（1.44A、D-3）。代案: 窓が残っている間は必ず保つ（隠して残すスプラッシュの後の本当の主ウィンドウがダイアログ扱いになる）/ 一定時間だけ保つ（ログインの窓は人の操作の間ずっと開いている）。確かめる条件: 実際の対象のログインの窓・ウィザード・トレイに入れる対象で、ダイアログの規則を書かない場合の乗り換えが困らないか。
- [仮案-85] 操作してよい要素は、対象のプロセスか、その子孫のプロセスのもの（対象の窓の UIA の木から探したもの。§3.1.4、1.49A）。代案: 端末ごとに許す子のプロセス名を書く（`children: [msedgewebview2]`）/ 要素の窓（`GA_ROOT`）が対象の窓かだけで決める。確定の条件: WebView2 以外（Electron・CEF）の対象で、意図しないプロセスの要素を押さないこと
- [仮案-77] 操作の前に、要素の入ったトップレベルの窓が Win32 で無効なら押せないとして待つ。読み取りの `enabled` は UIA の値のまま（1.44A、D-0）。代案: 読み取りの `enabled` もモーダルの間は false にする（状態の条件の値が変わり、既存のモデルに響く）/ 待たずにすぐ中断する（自分で閉じる「処理中」の窓で中断する）。確かめる条件: WinForms・Win32 の窓（S-11 は WPF だけ）、モーダルを出さずに窓を無効にする対象。
- [仮案-63] 主ウィンドウは題名のある窓を優先し、無ければ題名の無い窓（1.36A、X-2）。代案: 起動の直後に少し待って題名のある窓を待つ（題名の無い窓の対象の起動が遅くなる）/ 常に EnumWindows の最初の窓（手前の窓に乗り換えてしまう）。確かめ方: 起動の途中に題名の無い窓（スプラッシュなど）を出す対象で、乗り換えが参照要素の読み取りを乱さないか。
- [仮案-51] `covered` は要素の中心の1点だけで決める（1.25A、G-13）。代案: 四隅と中心のどれか / すべて、Playwright の試しの押し（`Trial`）で押せるかを調べる（速さ: 読み取りのたびには重い）。Uptime Kuma の知らせ（toast）では中心の点で足りた。ほかの題材の、端だけ覆うかぶせ物で確かめる。
- [仮案-58] プローブへの命令は、書けたら成功とし、対象の返事（ack）を待たない。接続が無ければ 3 秒まで待つ（1.31A、T-2）。代案: 返事を待って、知らない命令をすぐ失敗にする（`id` を入れてあるので後から足せる）/ 待たずにすぐ失敗にする（起動の直後に命令を送るシナリオが揺れる）。確かめ方: 運用試行の対象（Pygame）で、届いたかを続く `reach` で確かめる書き方で足りるか。
- [仮案-52] UIA の `all: true` の要素は、読むたびに入れ物の下を探し直す（1.26A、G-1 の残り）。代案: 一定の間隔（0.3 秒など）でだけ探し直す（行の増減の検出が遅れる）、UIA の構造の変化のイベント（StructureChanged）で探し直す（イベントが届かない UI があり、取りこぼしの確かめが要る）、`path` を必須にする（探索を必ず一覧に絞れるが、AutomationId の無い入れ物を経路に書けない）。デスクトップ画面の実行の一覧（数行）だけで確かめた。数百行の一覧で、対象アプリの CPU とポーリングの遅れを測る。
- 未決（機能案 P-14）: Web のページ遷移の間は、要素の値が一瞬 `null` になることがある。遷移の途中の記号で状態を決めない仕組み（遷移の間は記号を送らない、など）は無い。今は `undefinedSettle` と `transientSettle` で吸収している。
- 観察（第一版の評価）: C# プローブの値が、同じ瞬間の UIA の値より約 0.5 秒遅れて届いたことがある（原因は未調査。プローブの背景スレッドの待ちか、パイプの接続のし直しが疑わしい）。モデルでは、同じ瞬間を表す値を別の経路（プローブと UIA）から混ぜて1つの状態の条件にしない。
