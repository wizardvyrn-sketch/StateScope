# 04 定義ファイル（スキーマ）

C# の型（`src/StateScope.Core/Definitions/`）が唯一の正。`statescope schema <dir>` で JSON Schema（draft 2020-12）を作る（U-2）。YAML の項目名は camelCase。**知らない項目はエラー**（`ファイル:行:列: 内容`）。各ファイルに `schema: 1`。

定義フォルダの構成: `system.yaml`、`screens/*.yaml`、`model/*.yaml`（複数に分けてよい。同じ端末を2つのファイルに書くとエラー）、`scenarios/*.yaml`、`runs/`（記録。Git の対象外）、`secrets/`（トークン。Git の対象外）。

## 4.1 system.yaml（`SystemDef`）

```yaml
schema: 1
name: sample-reception-system
tokenFile: secrets/agent.token
agents:
  local: { address: "127.0.0.1:7700" }
labels: { bugs: "${env:SAMPLE_BUGS}" }    # 記録に残すだけ
terminals:
  reception:
    agent: local
    adapter: uia                          # uia / atspi(1.52A、Linux の Qt。§4.1 の下)/ web / log / http(1.6A)
    role: 受付端末(WPF)
    poll: 100ms
    faults: [restart, kill]               # 1.8A: 許可する故障の注入(書かなければ注入できない)
    # win32Dialogs: true                  # 1.37A(X-10、uia): 標準のダイアログのボタンを Win32 のメッセージで押してよい(既定 false)
    launch: { path: ../Reception/bin/Debug/net10.0-windows/Sample.Reception.exe, args: "", env: {}, ready: 30s }
  reception2:                             # 1.14A(G-2): 同じ種類の端末。画面の見分け方とモデルは reception と同じ
    agent: local
    adapter: uia                          # like の元と同じアダプタ
    like: reception                       # 自分の screens/ model のファイルがあればそちら。launch・制約は写さない。like の元は like を持てない
    launch: { path: ../Reception/bin/Debug/net10.0-windows/Sample.Reception.exe }
  admin:
    agent: local
    adapter: web
    launch: { url: "http://localhost:5080/", browser: msedge, headless: true }
    # browser: msedge / chrome(インストール済みの通常版)/ firefox(Playwright のビルド)/ chromium(1.51A: Playwright の Chromium。Linux 向け。
    #   実行ファイルはエージェントの PC の環境変数 STATESCOPE_CHROMIUM で指せる。PC ごとの場所なので定義には書かない)
    # 1.23A(P-6): locale: en-US / timezone: Asia/Tokyo でブラウザーの言語と時間帯を固定する(画面の文字が OS の言語で変わらないように)
  server:
    agent: local
    adapter: log
    launch: { path: …, args: …, url: http://localhost:5080/api/tickets }   # url は起動完了の確認
    log: { path: runs/server.jsonl, format: json, timeField: time, levelField: level, messageField: msg }   # text なら pattern(名前付きグループ time/level/msg)
    # 1.13A(G-7): path の代わりに stdout: true で、起動したプロセスの標準出力と標準エラーを読む(launch.path が要る。借りたプロセスは読めない)
  db:                                     # 1.6A: データ源(API を読むだけ)
    agent: local
    adapter: http
    http:
      url: http://localhost:5080/api/tickets
      every: 300ms                        # 既定 500ms
      values:                             # 「要素.属性」→ 取り出し方
        waiting.items: { where: { status: waiting }, select: number }        # 配列を絞って各項目の値のリスト
        calling.text:  { where: { status: called }, select: number, first: true }
        # 1.18A(G-8): last: true で最後の1つ(古い順の履歴の最新)。path の添字は負でもよい(heartbeatList.1.-1 = 最後)。count / first / last はどれか1つ
        # last.status: { path: heartbeatList.1, select: status, last: true }
        # ほかに path: data.items(たどる)、count: true(件数)
commands:
  reset-db:
    run: 'if exist runs\sample.db del /q runs\sample.db'    # または http: "POST http://…"。1.51A: ホストが Windows なら cmd /c、ほかの OS は /bin/sh -c で動かす(書き方はシェルに合わせる)
    timeout: 10s
    attached: { terminal: server, http: "POST http://localhost:5080/api/reset" }   # 1.4A: その端末を借りたとき(run --attach)の代わり
observe:                                   # 1.4A: 観測(statescope observe)の既定。コマンド行が優先
  reset: [reset-db]
  launch: [server, display, admin, reception]
  settle: 2s                               # 起動してから観測の開始の印までの待ち
notify:                                    # 1.47A: 実行の終わりに知らせる(commands の名前)
  command: notify-team
  when: always                             # always(既定)| notPassed | changed
```

- 文字列の `${env:NAME}` はホストの環境変数、`${defs}` は定義フォルダの絶対パスに置き換える。置き換えは YAML を読んだ後の値に行う（1.8C。以前は読む前の文に行い、二重引用符の中に入った Windows のパスの `\` がエスケープと読まれて読めなかった）。辞書のキーは置き換えない。
- 相対パスは定義フォルダから。
- `commands` の `run` はホストで `cmd /c` として、定義フォルダを作業フォルダにして実行する。シナリオはここに書いた名前しか使えない（2.7-5）。
- `adapter: atspi`（1.52A、Linux 対応 L-2、03 §3.1.5）: Linux のデスクトップアプリ（初回は Qt）を AT-SPI で読む。`launch.path` が要る（実行ファイルかシェルのスクリプト。PID を保つため `exec` で起動する）。エージェントは Qt に `QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1` を渡す。screens の書き方は uia と同じ: 要素の `id`（accessible id。Qt は `objectName` の経路の最後の区切りで当たる）・`path`（経路の一部の並び）・`name`・`all`・`in`（ダイアログの下）。ダイアログの規則は `title` と `text`（本文）、`class` は使えない。uia だけのもの（`button`・`itemName`・`cell`・`main.class`・`win32Dialogs`・`expand` / `collapse` / `addSelect`・`window.state`）は使えない（検証で断るもの・読まないもの）。1.53A からプローブへの命令（`do: { probe: … }`）、1.54A からダイアログの扱い（`dialogs:`）も atspi の端末に書ける。
- `adapter: log` のログはファイルから読む（起動した時点の末尾から追う。ファイルが作り直されたら先頭から）。標準出力にログを出すアプリは、`launch` を `cmd /c <起動> >> <ファイル> 2>&1` で包む（強制終了はプロセスの木ごとなので、包んでも閉じられる。Uptime Kuma のサンプル、案 G-7）。
- ログの読み方（1.67A、[仮案-100]）:
  - `encoding`: 文字コード。`shift_jis`（`sjis`・`cp932`・`windows-31j` も同じ。機種依存文字を含む）・`euc-jp`・`iso-2022-jp`・`utf-16`・`utf-16be` など .NET が読める名前。既定は UTF-8。`stdout: true` にも効く。読めない文字があると、エージェントのログに 1 回注意を出す（自動の判別はしない）。
  - `path` のファイル名に `*`・`?` を書くと、当てはまるファイルをすべて追う（日付ごとに替わる `app-20261223.log`）。始めた時点にあるものは末尾から、後からできたものは先頭から。名前を変えて替わるログ（`app.log` → `app.log.1`）は `app.log*` と書くと、替わる直前の行も読み、二重に読まない。1 つの名前だけなら、替わる直前の行は読めない。
  - `timeFormat`: 時刻の書式（.NET の書き方、例 `yyyy/MM/dd HH:mm:ss,fff`・`yyyy年MM月dd日 HH時mm分ss秒`）。省略時は .NET が読める形・時刻だけ・1970 年からの秒かミリ秒。
  - 日付の無い時刻（`23:59:58`）は、**読んだ時刻に一番近い日**とみなす。日をまたいでも、翌日の 0 時に読んだ `23:59:58` は前の日になる。年の無いもの（`12-31 23:59:58`）は一番近い年。読めない時刻の行には読んだ時刻を付け、エージェントのログに 1 回注意を出す。
  - 重さ（`level`）は日本語の語も分かる: `エラー`・`異常`・`障害` = Error、`警告`・`注意` = Warning、`情報`・`通知` = Information、`致命的`・`重大` = Critical。
- `win32Dialogs`（1.37A、X-10、利用者の決定 2.7-6、`uia` の端末だけ）: 既定 false。true のときだけ、screens の要素の `button`（標準のダイアログのボタン）を Win32 のメッセージ `WM_COMMAND` で押せる（03 §3.1.3）。UIA の呼び出しの中で開いたモーダルは UIA では閉じられない（ボタンが Invoke のパターンを失う、S-8）ので、そうしたダイアログに答えて続けるシナリオに要る。エージェントもこの設定を確かめる（09）。
- `faults`（1.8A）: シナリオ・探索から注入してよい故障。`restart`（閉じてから起動し直す）、`kill`（強制終了してから起動し直す）。`launch` のある端末だけ。エージェントも `kill` をこの設定で確かめる（09）。
- `commands.*.attached`（1.4A）: `terminal` の端末を借りている（`run --attach`、06 §6.1.1）ときに代わりに行う初期化（`run` か `http` のどちらか1つ）。アプリが動いたままでもできる方法を書く。
- `checkOrigins`（1.64A）: ステップの確認の `http`（§4.4）を送ってよい先（`http://ホスト:ポート`）の一覧。端末の `launch.url`・`http.url` と `commands` の `http` に出てくる先は書かなくてよい。
- `observe`（1.4A）: 観測の始め方の既定（06 §6.1）。`reset` は `commands` の名前、`launch` は端末の名前。
- `notify`（1.47A、06 §6.7）: 実行の終わりに、ホストで `commands` の 1 つを実行して知らせる。`command` は `commands` の名前（`run` か `http`。ホストで実行するのは今までと同じ `commands` だけ）。`when`: `always`（既定）/ `notPassed`（合格でないとき）/ `changed`（前の実行から新しい・直った・再発した指摘があるか、シナリオの結果が変わったとき）。送り先・送り方はコマンドが決める（StateScope は外へ送らない）。

**Android の端末**（1.62A、03 §3.1.6）: `adapter: android` と `android: { serial: emulator-5554 | avd: <AVD の名前>, package: <パッケージ名>, activity: .MainActivity, bridge: auto | off, ready: 30s }`。`package` と、`serial` か `avd` のどちらかが要る。`launch` は書かない（誤り）。`android:` はほかの種類の端末には書けない。`faults: [kill]` は強制停止。

### 4.1.1 known.yaml（`KnownDef`、1.47A）

定義フォルダの直下に置く既知の不具合の一覧（任意）。当てはまった指摘は判定を変えずに「既知」と印を付け、朝の要約・終了コード・JUnit で別に扱う（06 §6.7）。直すまで毎晩同じ不合格が並ぶのを避けるため。モデルのハッシュには含めない（判定を変えないため）。

```yaml
schema: 1
known:
  - reason: 表示端末の更新が遅い(BUG-123)        # 必須。要約に出る
    scenario: call                                 # 任意。書いたものはすべて当てはまること
    kind: constraint
    terminal: display
    contains: "did not reach Listing"              # 指摘の文に含む(contains か pattern のどちらか)
    until: 2027-01-31                              # 任意。この日を過ぎたら当てはめない(期限切れとして知らせる)
```

- 当てはめは、指摘ごとに上から順に最初に当てはまったもの。`scenario` / `kind` / `terminal` は完全一致、`contains` は部分一致、`pattern` は正規表現（文）。`until` の日（その日を含む）より後は当てはめない。
- `adapter: http`（1.6A）: 対象システムの内部のデータを読むだけの論理端末。起動（`launch` / `attach`）してから閉じるまで、エージェントが `every` ごとに `url` を GET し、JSON の応答から `values` の取り出し方で値を作って状態記号にする（画面の値と同じ形なので、モデル・制約・一致の規則でそのまま使える）。取り出し方: `path`（"." 区切りでたどる。省略時は応答全体）→ 配列なら `where`（項目の値が文字列としてすべて等しいもの）で絞り、`count`（件数）/ `select`（各項目からたどった値のリスト）/ `first`（最初の1つ、無ければ null）。配列でなければ `select` でたどる。`process.state` は、応答があれば `running`、得られない間は `starting`（未定義の状態や一致の規則の対象にしない）、閉じた後は `closed`。GET だけで、操作はできない。シナリオの `setup.launch` に入れる（サーバーの後）。

- Web の端末の `launch.locale`（例 `en-US`、ブラウザーの言語。`navigator.language` と `Accept-Language`）と `launch.timezone`（IANA の名前、例 `Asia/Tokyo`）（1.23A、P-6）。書かなければブラウザーの既定（OS に従う）。ヘッドレスの Edge が日本語の画面になり、英語の文字で書いた条件が外れたこと（Gitea の評価）への対策。Web 以外の端末に書くと検証の誤り。

## 4.2 screens/&lt;端末&gt;.yaml（`ScreensDef`）

```yaml
schema: 1
terminal: reception
# main: { title: "^受付", class: "^HwndWrapper" }   # 1.36A(X-2、uia): 主ウィンドウの見分け方。書かなければ持ち主の無い窓のうち題名のあるもの、無ければ題名の無いもの
screens:                                   # 上から順に、最初に当てはまったもの
  - { id: Home, title: "^受付 - ホーム$" }
  - { id: Admin, url: "/$", exists: [btnCallNext] }
dialogs:
  - { id: ErrorDialog, title: "^エラー$" }  # Web では alert などの表示文
  # 1.37A(X-3、uia): class(窓のクラス、標準のダイアログは #32770)と text(本文。Win32 の Static の文字)でも見分ける。書いたものをすべて満たすもの
  # - { id: AmountWarning, title: "^$", class: "^#32770$", text: "too large" }
elements:                                  # 書かない要素は、キーをそのまま ID として探す
  lblNumber: { id: lblNumber, mask: [digits] }
  btnOk: { name: "OK" }
  txtMemo: { id: txtMemo, path: [pnlEdit, grpMemo] }   # 経路を Children でたどる(仮案-05)
  lstWaiting: { css: "ul.waiting" }                     # web
  # 1.19A(G-1): all: true で当たったすべての要素。items = 各要素の文字、count = 要素の数、exists = どれかが見える
  # downNames: { css: ".list a.item:has(.badge.bg-danger) .name", all: true }   # 条件で絞った一覧(赤い札の行の名前)
  # 1.26A: UIA では id / name に当たるすべての子孫。path を書くと経路の最後の要素(入れ物)の下だけ(all では経路の各段も子孫。仮案-52)
  # rowStatus: { id: ProgressRowStatus, path: [ProgressList], all: true }
  # 1.37A(X-4、uia): in でダイアログの窓の下を探す(持ち主の無いダイアログの中の要素は主ウィンドウの下に無い)
  # dlgName: { id: uDlgName, in: NameDialog }
  # 1.37A(X-10、uia、system.yaml の win32Dialogs が要る): 標準のダイアログのボタンを ID で(1 OK、2 キャンセル、6 はい、7 いいえ)。Win32 で読み・押す
  # warnOk: { button: 2, in: AmountWarning }
masks: [datetime, guid]                    # 既定。[] で無効
```

ダイアログの規則（1.37A、X-3）: `title` / `class` / `text`（どれも正規表現）の、書いたものをすべて満たす最初の規則の ID。`uia` の端末では `class` は窓のクラス名、`text` は窓の子の Win32 の `Static` の文字を空白でつないだもの（標準のダイアログ・`MessageBox` の本文。WPF で作った窓には無いので空文字で比べる）。Web の端末は `title`（表示文）だけ。どれにも当たらない窓の ID は題名、題名が空なら `untitled <クラス>`（クラスの `[` から後は落とす。例 `untitled #32770`、`untitled HwndWrapper`）[仮案-67]。

要素の `in`（1.37A、X-4、`uia`）: ダイアログの規則の ID。その ID に当たる窓の下を探す（主ウィンドウの下でなく）。ダイアログが無い間は見つからない。要素の `button`（1.37A、X-10、`uia`）: 標準のダイアログのボタンの ID（整数）。`in` と組で書き、`id` / `name` / `path` / `all` / `css` とは書かない。読める属性は `exists` / `enabled` / `text`。操作は `click` だけ。system.yaml の端末に `win32Dialogs: true` が要る（03 §3.1.3）。

要素の `itemName`（1.40A、S-9 の W-9、`uia`）: `text` を書くと、この要素（一覧・コンボ・表・ツリー）の項目の名前を、項目の Name でなく**項目の中の最初の文字の要素（Text）の Name** にする。オブジェクトにバインドした項目の Name は `ToString()` になり（`DisplayMemberPath`・DataTemplate・GridView の列を使っていても同じ、S-9）、表示の名前で書けないための書き方。効くのは `items` / `selected` / `selectedItems` / 選択から読む `value` と、`select` / `addSelect` の項目の探し方。中に文字の要素が無い項目は Name のまま。**閉じているコンボの選ばれた項目**（`selected` / `value`）は中身が木に無く、コンボ自身も選択の欄の文字を出さないので Name（`ToString()`）のまま（S-9。`select` は開いてから探すので表示の名前で選べる）。仮想化で木に無い項目は、この名前では探せない（ItemContainer の検索は Name でしか探せない）[仮案-72]。

要素の `cell`（1.40A、W-10、`uia`）: `{ row, column }`。`id` / `name` / `path` で表（Grid パターンを持つ要素: DataGrid、GridView の ListView）を指し、その中のセルを 1 つ読む・操作する。`row` は行の番号（0 から）か行の名前（行の項目の Name。表の要素の `itemName: text` があれば中の最初の文字）、`column` は列の番号（0 から）か見出しの文字。行の増減で位置が変わるので、表だけを保持し、**読むたびにセルを探し直す**。読める属性: `exists`（セルがある）、`value`（セルの ValuePattern、無ければ Name）、`text`（Name）、`checked`（セルか中の最初のチェックボックスの Toggle）、`enabled`。操作: `type`（セルの ValuePattern に設定。DataGrid ではそのまま値が確定した、S-9）、`click`（中にチェックボックスがあれば切り替え、無ければ中のボタン・リンク、それも無ければセルの Invoke。§4.4）。`all` / `button` / `css` と一緒に書けない。見出しの文字と行の名前にはマスクをかけずに比べる [仮案-73]。

`cell` の行の条件（1.68A、[仮案-101]）: `row` に番号・名前のほか、`{ column: 番号, equal: A0001 }`（その列のセルの文字で探す。`contains` / `pattern` も）、`{ selected: true }`（今選ばれている 1 行）を書ける。条件に当たる行が無い・2 つ以上あるときは「セルが無い」（`exists: false`）。`row` を書かない要素（行ごとのボタンの列など）は値を読まず、ステップの `do` の `row`（§4.4）で行を決めて操作する。Web の端末でも使える: `css` で `<table>` か `role=grid / table` を指す。見出しの行は数えず、行の名前は最初の列の文字、選ばれた行は `aria-selected`。UIA では、仮想化で画面の外にある行は見えない。

**1 つの定義を窓とブラウザーの両方に使う**（1.69A、[仮案-102]）: 窓の中に Web の画面を出すアプリ（WebView2 など）では、HTML の id がそのまま AutomationId になる。そこで、

- Web の端末でも `id:` を書ける（HTML の id として探す。`css:` があればそちら）。`id` も `css` も無い要素は、今までどおり要素の名前を `data-testid` か id として探す。
- `--system <ファイル>`（`validate` / `export` / `run` / `observe` / `check` / `explore`）で、`system.yaml` の代わりに定義フォルダの別のファイル（例 `system.web.yaml`）を使う。画面・モデル・シナリオは同じものを読む。記録の `run.start` に `systemFile` が残り、記録の中の写しは `system.yaml` をそのファイルにする。履歴（06）は別の環境として分ける。`rejudge` と `draft` は流したときのファイルで読み直す。
- 起動の上書き `launchWith` は、別のファイルで Web になった端末では使わず、実行の始めに `warning:` で知らせる（サーバーの側で同じ設定にする）。
- 窓の題の規則（`title:`）は両方に当たる正規表現にする（窓の題とページの題は違うことが多い）。
- デスクトップ画面と MCP は `system.yaml` だけを読む。

**閉じた折りたたみの中**（1.69A）: Web で、閉じた `<details>` の中の要素（見出しの中を除く）は無いものとして読む（`exists: false`）。画面に出ず、窓の UI Automation にも出ないため。1.68B までは `exists: true` だった。操作は失敗し、理由に `inside a closed <details>; expand it first` と出る。

```yaml
elements:
  statusOfA1: { css: "#tblTickets", cell: { row: { column: 番号, equal: A0001 }, column: 状態 } }
  btnCancel:  { css: "#tblTickets", cell: { column: 操作 } }        # 行はステップで決める
```

主ウィンドウの見分け方 `main`（1.36A、X-2、`uia` の端末だけ）: `title`（窓の題名の正規表現。題名の無い窓は空文字で比べる）と `class`（窓のクラス名の正規表現）の、書いたものをすべて満たす持ち主の無い窓だけを主ウィンドウにする。書かなければ、持ち主の無い窓のうち題名のあるもの、無ければ題名の無いもの（03 §3.1.1）。起動し直した後の確認窓のように、主ウィンドウの代わりに出る窓をダイアログとして記録させたいときに書く（当てはまらない窓しか無い間は、記号の `dialog` にその窓の ID が入る）。題名の無い主ウィンドウは、書かなくても選ばれる（1.35A までは起動できなかった）。画面の規則は `exists` で書く（`title` は空の題名に当たる `^$` でもよい）。

**Android の画面**（1.62A、03 §3.1.6）: 画面の規則に `activity:`（前面の Activity のクラス名の正規表現。android の端末だけ）。要素の `exact: true`（click で押せる祖先へ上らない。android の端末だけ）。`dialogs:` の ID の `system.` で始まるものは組み込みの名前（`system.anr` / `system.crash` / `system.permission`）に取ってあり書けない。組み込みの名前は `in:` とダイアログの扱い（モデル・シナリオの `dialogs:`）にそのまま書ける。要素の `name:` は android では大文字・小文字を区別しない [仮案-95]（1.63B、Material のボタンの大文字化）。**戻る** `do: { back: true }`（1.63B）: 端末の「戻る」（`GLOBAL_ACTION_BACK`）。android の端末だけ・`do` に単独で書く（`goto` / `reload` と同じ扱い。`sync` の準備・ダイアログの扱いの `do` には書けない）。記録の `action` は `op: back`、ラベルは `<端末>: back`。`all` / `in` / ダイアログの規則の `text` も android で使える。

## 4.3 model/*.yaml（`ModelDef`）

```yaml
schema: 1
settings: { undefinedSettle: 500ms, eventLag: 500ms, transientSettle: 300ms, deadlineWait: 30s }   # 仮案-09、仮案-36（1.5A）、仮案-38（1.6A）、仮案-48（1.11A: シナリオの終わりに期限の残る制約を待つ上限。0s で待たない）
# settings: { reachGiveUpAfter: 3s }   # 1.35A(U-2(B)): 到達の giveUpAfter の既定。既定は無し(within まで待つ)
# settings: { actWait: 3s, startupGrace: 10s }   # 1.36A: 操作の前に要素が押せるまで待つ上限(X-5、仮案-59)、起動中とみなす上限(X-1、仮案-60)。値は既定
terminals:
  reception:
    states:                                # 上から順に、最初に当てはまったもの
      Home:
        screen: Home
        expect: { btnNew.enabled: true }
        actions:                           # 1.8A: 自動の探索がこの状態で選べる操作(判定には使わない)
          - { name: new, click: btnNew }
          - name: submit
            type: { txtName: { values: ["山田 太郎", "鈴木!一郎"] } }   # 値の候補から選ぶ
            click: btnSubmit                # type → select → click の順に行う
          # 1.20A(G-12): hold: 3s で、この操作の後 3 秒は次の操作をしない(対象が変化を検出する間隔より短く状態を戻さないため)
            weight: 3                       # 選ばれやすさ(既定 1)
      Sending: { screen: Edit, expect: { app.sending: true } }        # プローブの値も使える
      Sent:    { screen: Done, expect: { lblNumber.value: { pattern: "^A[0-9]{4}$" } } }
    forbidden:                             # 1件に1種類
      - { dialog: ErrorDialog, name: error dialog }
      - { process: crashed }               # crashed / exited
      - { screen: Fatal }
      - { expect: { lstWaiting.items: { duplicates: true } } }
      - { log: { level: Error, pattern: "timeout" } }
      - { event: retried }                 # 出来事(1.5A)
      - { expect: { toast.text: { contains: error } }, in: [Editing] }   # 1.17A(G-10): この状態のときだけ禁止(dialog / screen / expect / process に書ける)
    events:                                # 出来事(1.5A)。log か probe のどちらか1つ
      issued:  { probe: ticket.issued }    # StateProbe.Event("ticket.issued", ("number", n)) の値が出来事の値
      retried: { probe: send.retry }
  server:                                  # adapter: log の端末
    events:
      canceled: { log: { level: Information, pattern: '^canceled (?<num>A[0-9]{4})$' } }   # 名前付きグループが出来事の値
constraints:
  - name: 受付した番号が2秒以内に表示に出る
    when: { terminal: reception, enters: Sent }
    then: { terminal: display, reaches: Listing, within: 2s }       # reaches は省略可。expect: { 要素.属性: 期待値 } で画面に依らない条件(1.9A)
    data: { value: reception.lblNumber.value, in: display.lstWaiting.items }   # in / notIn / equalTo / contains
  - name: 取り消した番号が2秒以内に表示から消える(どこから取り消しても)
    when: { terminal: server, event: canceled }                     # きっかけ: enters / changes / event のどれか1つ
    then: { terminal: display, within: 2s }
    data: { value: event.num, notIn: display.lstWaiting.items }     # 出来事の側は event.<値の名前>
  - name: 表示の呼出番号は、サーバーが呼び出した番号である
    when: { terminal: display, changes: lblCalling.text }           # 値が変わるたび(同じ状態のままでも)
    then: { terminal: server, event: called, within: 2s }           # then の側も出来事にできる(前後 within、仮案-35)
    data: { value: display.lblCalling.text, equalTo: event.num }
  - name: 表示の待ちに増えた番号は、サーバーで登録された番号である
    when: { terminal: display, adds: lstWaiting.items }             # 1.6A: 増えた項目ごと(removes は減った項目ごと)
    then: { terminal: server, event: registered, within: 2s }
    data: { value: display.lstWaiting.items, equalTo: event.num }   # 同じキーは増えた項目を指す
agreements:                                # 1.6A: 一致の規則
  - name: 表示端末の待ちの番号は、サーバーの待ちの番号と一致する
    a: display.lstWaiting.items
    b: db.waiting.items
    settle: 2s                             # 食い違いを許す時間(既定 2s)
    ignoreOrder: false                     # true でリストの並びを問わない
```

- **出来事**（1.5A）: 端末で「起きたこと」に名前と値を付けたもの。ログの出来事は、記録のログの行にモデルのパターン（と重さ）を判定のときに当てて作る（モデルを直せば過去の記録も再判定で直る）。プローブの出来事は、アプリが `StateProbe.Event(名前, (キー, 値)...)`（JS は `window.StateProbe?.event(名前, { キー: 値 })`）で申告し、モデルの `events` に `probe:` で書いた名前だけをエージェントが記録に送る（値の申告と同じく、書いていないものは送らない）。プローブの出来事は、エージェントがいない間のものは残らない（つながったときに送り直さない）。
- **きっかけ** `when`: `enters`（状態に入った）、`changes: 要素.属性`（値が変わった。新しい値が空でなく、変わる前と後の両方でプロセスが動いているとき。起動・終了による値の出入りは数えない。1.8A: 起動の後に最初に `transientSettle` 以上続いた値までは基準にするだけ。1.8C: それより後も、`transientSettle` より短い間に別の値に置き換わった値と空の値は数えず、落ち着いた空でない値どうしで比べる）、`event`（出来事が起きた）、`adds` / `removes: 要素.属性`（1.6A、リストに項目が増えた・減った。項目ごとにきっかけになり、`data.value` に同じキーを書くとその項目を指す。`transientSettle` 以上続いた値どうしで比べ、起動の後に最初に落ち着いた値は基準にするだけ）のどれか1つ。
- **一致の規則** `agreements`（1.6A）: `a` と `b`（`端末.要素.属性`）を、両方の端末が動いている間（`starting` などは除く）比べ、食い違ったまま `settle` を超えたら違反（05 §5.3.1）。空（null、空文字、空リスト）どうしは一致とみなす。操作の順序を書かずに、画面どうし・画面と内部のデータの整合を見張る。
- **探索の操作** `actions`（1.8A）: 状態ごとに、その状態でできる操作を書く。自動の探索（06 §6.1.3）が、今の状態に当てはまる状態の操作から選ぶ。`name`（省略時は操作から作る。同じ状態で重ならないこと）、`type` / `select`（要素 → 値の候補）、`click`、`weight`、`hold`（1.20A: この操作の後に保つ時間。探索が作るステップの `hold` になる。同時の操作では長い方）。1.24A（P-6 の残り）: Web の端末では `goto: <URL かパス>` / `reload: true` も書ける（シナリオの `do` と同じく単独で、同じオリジンだけ [仮案-50]、`${secret:}` は不可）。名前を省くと `goto <行き先>` / `reload`。値の候補は `values`（決まった値）か `from`（今の値 `端末.要素.属性`。一覧なら項目の1つ。値が無い・空なら、その操作は今は選べない）。`from` の値はエージェントに読ませる。同じ操作を複数の状態に書くときは YAML のアンカー（`&名前` / `*名前`）が使える。判定には使わない。
- **相手** `then`: `reaches`（状態）、`event`（出来事）、`expect`（1.9A、then の端末の値の条件。書き方は状態の `expect` と同じ。状態・画面に依らないので、相手がどの画面を開いていても見られる値（サイドバーの一覧など）に使う。Uptime Kuma の評価の案 G-3）、どれも書かなければ `data` だけ。`reaches` と `event` は一緒に書けない。`expect` と `event` も一緒に書けない。`reaches`・`expect`・`data` を一緒に書けば、同じ時点ですべてを満たすこと。
- **データ** `data`: `value` はきっかけの側の値（端末なら `端末.要素.属性`、出来事なら `event.値の名前`）。比べ方は `in / notIn / equalTo / contains`（`contains` は相手の文字が value を含む）。比べる先も同じ書き方で then の側を指す。

- 状態の `dialog`: 書かなければ「ダイアログが無い」こと、`"*"` で問わない、ID を書けばそのダイアログ。
- **ダイアログの扱い** `terminals.<端末>.dialogs`（1.45A、D-1。`uia` の端末だけ）: ダイアログの ID（`screens` の `dialogs` で名前づけしたもの）→ 出たときの扱い。いつ出るか分からないダイアログ（お知らせ・切断の通知・自動保存の確認・自分で閉じる「処理中」）をシナリオのステップに書かずに扱う。書かないダイアログは今までどおり（シナリオが扱い、予期しなければ未定義の状態）。シナリオの `setup.dialogs` とステップの `dialogs` で上書きする（4.4。狭いほうが勝つ: ステップ > シナリオ > モデル）。
  ```yaml
  terminals:
    app:
      dialogs:
        Busy:         { wait: 30s }                              # 自分で閉じる。閉じるまで操作と到達の待ちを延ばす
        UpdateNotice: { do: { click: noticeLater }, max: 3 }     # いつ出ても答えて続ける。1 シナリオで max 回まで(既定 5)
        Toast:        allow                                      # 出てもよい。何もしない
  ```
  | 扱い | 意味 |
  |---|---|
  | `wait: <時間>` | 閉じるのを待つ。開いている間、その端末への操作は（窓が押せなければ）閉じるまで待ち（エージェントが `actWait` の期限を「そのダイアログを見た時点 + 上限」まで延ばす、03 の `act`）、到達の `within` は開いていた時間だけ延びる（05 §5.2）。上限を超えて開いていたら指摘 `dialog` |
  | `do: { … }` | 開いたら**ホストが**答える（`click` / `type` / `select` / `addSelect` / `probe`。ステップの `do` と同じ書き方、書いた順に送る）。答えは記録の `action` に `data.handler: <ダイアログの ID>` を付けて残す（判定は記録だけで決まり、`rejudge` もそのまま効く）。答えるのは 1 シナリオで `max` 回まで（既定 5）。それを超えて出たら答えず指摘。答えても 2 秒で閉じない・答えが失敗した・答えずに 2 秒より長く開いていた、も指摘 |
  | `allow` | 何もしない。開いている間を未定義の状態にしない |
  | `off` | 上書きで扱いを無くす（シナリオ・ステップだけ） |
  - 扱いのあるダイアログが開いている間は、未定義の状態にせず、一致の規則の相手にしない。状態の当てはめでは見えない（状態のどれもそのダイアログを `dialog:` に書いていなければ、開く前の状態が続く。05 §5.1.1）。禁止状態と制約は今までどおり見る。**禁止状態に書いたダイアログは、扱いがあっても禁止状態として不合格**（禁止が勝つ）。
  - 観測（`observe`）は操作しないので、`do` は答えず `allow` と同じ扱い（判定だけ）。自動の探索でも同じに答える。後片付け（`teardown.start` の後）は答えない。
  - 1.44A（D-0）で、閉じないダイアログが開いている間の操作は中断するようになった（モーダルの下を押さない）ので、その場で答えて続けるために足した。Web の `alert` / `confirm` / `prompt`（今は 0.3 秒後に閉じる）と、`WM_CLOSE` で閉じる答え（D-5 の案 C）は入れていない。
- 期待値（`ExpectValue`）: スカラーは完全一致（文字列として比べる。真偽は `true`/`false`）。対応では `equal, isNull, pattern, min, max, ignore, contains, notContains, duplicates, empty, list`。リストの `min`/`max` は件数。1.15A（G-9）: リストを書く（`lstWaiting.items: [A0001, A0002]`）と、項目と順序の完全一致（`[]` は空。null も空とみなす）。ほかの条件と一緒に書くなら対応の `list:`。対応の項目にリストを書くと「1 つの値にする」というメッセージを出す（以前は YAML の読み手の `Expected 'MappingStart', got 'SequenceStart'`）。

- **起きてはいけない組み合わせ** `never`（1.65A、[仮案-98]）: 端末をまたいで、同じ時点の値・状態・出来事の組み合わせを禁止する。書いた条件がすべて成り立ち、`for` 以上続いたら不合格（指摘 `forbidden`、05 §5.3.3）。

  ```yaml
  never:
    - name: 受付済みなのに登録が無い
      when: { reception.lblState.text: 受付済み, db.tickets.count: 0 }   # 端末.要素.属性 → 期待値(すべて)
      for: 1s                                  # 既定: 端末が 2 つ以上なら 500ms、1 つなら 0
    - name: 受付済みの間に巻き戻し
      states: { reception: Done }              # 端末 → モデルの状態(すべて)
      event: server.rollback                   # 端末.出来事。起きた時点でほかの条件が成り立っていたら(for は書かない)
    - { name: 保守中の書き込み, when: { … }, off: true }   # ふだんは見ない規則
  ```

  使い分け: 1 つの端末だけなら端末の `forbidden`、「〜の後 n 秒以内に」は `constraints`、「いつも同じ」は `agreements`。止まっている端末は見ないが、`端末.process.state` を条件に書くと止まっていることも条件にできる。シナリオの `setup.never: { 規則の名前: off }` とステップの `never:` で区間ごとに on / off を切り替える（内側が勝つ）。
- **読み込み**（`DefinitionSet.Load`）: `model/*.yaml` をファイル名の順に読んで1つにまとめる。`terminals` は端末ごと（同じ端末を2つのファイルに書くと誤り）、`constraints` / `agreements` はつなげる、`settings` は後のファイルのもの。`like:`（1.14A）の端末には、自分のファイルが無ければ元の端末のモデルを写す。モデルのハッシュは、ファイルの相対パスと中身（改行は LF にそろえる）と `like` の対応から作る。モデルに新しい一覧を足すときは、このまとめる処理と、エージェントに読ませるキー（`DefinitionSet.WatchKeys`、03 §3.3）にも足す。

## 4.4 scenarios/*.yaml（`ScenarioDef`）

```yaml
schema: 1
scenario: cancel             # 省略時はファイル名
title: 受付を取り消す
skip: false                  # true で一括実行から外す
stopOnFailure: true          # 1.35A(U-2(A)): 既定 true。不合格が確定したら約 1 秒で止める。最後まで流すなら false
setup:
  reset: [reset-db]          # 先に実行
  launch: [server, display, admin, reception]   # 順に起動。終わりに逆順に閉じる
  launchWith:                # 1.30A(T-3): このシナリオだけの起動の上書き(端末ごと。uia / log の端末)
    reception:
      args: "--server http://localhost:5080"   # system.yaml の args を置き換える
      env: { SAMPLE_SEED: "3" }                # system.yaml の env に重ねる(同じ名前はこちら)
steps:
  - { on: reception, do: { click: btnNew }, reach: { state: Editing, within: 3s } }
  - { on: reception, do: { type: { txtName: "取消 次郎" } } }
  - on: reception
    do: { click: btnSubmit }
    reach: { state: Sent, within: 5s }
    capture: { num: lblNumber.value }        # 以後 ${num}
  - { note: サーバーに 1 件だけ, check: { command: ticket-stored, pass: "true", within: 3s, env: { TICKET: "${num}" } } }   # 1.61A: スクリプトで確かめる(True / False)
  - { on: admin, do: { type: { txtCancelNumber: "${num}" } } }
  - { on: ops1, do: { type: { userName: admin, password: "${secret:kuma-admin}" } } }   # 1.16A(G-11): secrets/kuma-admin の中身を送る。記録には ${secret:…} のまま残る
  - { note: 表示から消える, reach: { terminal: display, state: Empty, within: 3s, expect: { lstWaiting.count: 0 } } }
  - { wait: 2s, continueOnFailure: false }
  - { on: reception, onlyIn: Editing, do: { click: btnBack } }   # 1.8A: on の端末がこの状態のときだけ行う(違えば飛ばす)
  - { on: admin, do: { goto: /dashboard/1 } }                 # 1.23A(P-6): Web の端末で決まった URL へ行く(パスなら今のページから解決)
  - { on: admin, do: { reload: true } }                       # 1.23A: ページを読み直す
  - { on: game, do: { probe: "key return" }, reach: { state: Playing, within: 3s } }   # 1.31A(T-2): 対象のプローブへ命令を 1 行(uia / log の端末)
  - { on: game, reach: { state: Result, within: 3m, giveUpAfter: 3s } }   # 1.35A(U-2(B)): 目当ての画面で外れたまま 3 秒変化が無ければ待たない
  - { on: display, reach: { state: Listing, within: 5s, allowUnchanged: true } }   # 1.36A(Q-1): 故障の後でも、注入の前からの状態のままでよい(故障に関係しない端末)
  - { on: reception, do: { click: btnNew }, hold: 3s }        # 1.20A: この後 3 秒は次のステップに進まない(その間も記録と判定は続く)
  - { do: { restart: server }, quiet: 1s }                   # 1.8A: 故障の注入(restart / kill。system.yaml の faults で許可したもの)
  - parallel:                                                # 1.8A: 同時に出す(中は on / do / wait / note だけ)
      - { on: reception, do: { click: btnSubmit } }
      - { on: reception2, do: { click: btnSubmit } }
    reach: { terminal: display, state: Listing, within: 3s }
  - parallel:                                                # 1.43A(N-3): 同じ時刻に呼ぶ(各端末の要素への操作 1 つずつ)
      - { on: reception, do: { click: btnSubmit } }
      - { on: reception2, do: { click: btnSubmit } }
    sync: true
explore:                     # 1.8A: steps の後に自動の探索を流す(06 §6.1.3)
  steps: 30                  # 選ぶ操作の数の上限
  seed: 1                    # --seed が優先
  terminals: [reception, admin]   # 省略時は actions を書いたすべての端末
  faults: [{ restart: server }, { kill: display }]
  faultRate: 0.05            # 既定 0.1
  parallel: 0.2              # 2つの端末の操作を同時に出す割合(既定 0)
  quiet: 500ms               # 各操作の後の落ち着く待ち
  stopOnFailure: true        # 不合格が確定したらやめる
```

起動の上書き `setup.launchWith`（1.30A、運用試行の改善案 T-3）: 端末の名前 → `args`（文字列）/ `env`（名前 → 値）。`args` は system.yaml の `args` を**置き換え**（足すと引数の順序・重なりの意味が対象ごとに違うため）、`env` は system.yaml の `env` に**重ねる**（同じ名前はシナリオが勝つ）。`${defs}` と `${env:NAME}` は system.yaml と同じく置き換えるが、置き換えは**起動するとき**にホストで行う（記録の `scenario.start` の定義には書いたままの形が残り、ホストの環境変数の値は入らない）。実行ファイル（`path`）・作業フォルダ・Web の `url` は変えられない（エージェントが起動するものを system.yaml に限るため）。効くのは、シナリオの準備の起動、故障の注入の起動し直し（`restart` / `kill` の後）、探索の再現・縮めのシナリオ（`setup` を写すので）。借りた端末（`--attach`）には効かない（起動しないため。実行の初めに `warning: launchWith for <端末> is ignored (attached)` を出す）。`check`・ライブ表示・観測はシナリオが無いので効かない。上書きの計算は `Core/Definitions/LaunchOverrides`（純粋関数）。

**同じ時刻に呼ぶ `sync: true`**（1.43A、N-3。`parallel` のステップに書く）: 今の `parallel` は中の操作を一度に**送る**だけなので、端末ごとの操作の時間（要素を探す時間・対象の UI スレッドの忙しさ）の差がそのまま操作の間に残る（2 台の構成で 0.02〜0.7 秒）。`sync: true` では、ホストが各端末に操作の**準備**（要素を探し、押せると確かめて、呼ばずに保持する。要素の待ち `actWait` と使い回し（03 §3.1.3）は普通の操作と同じ）を同時に送り、すべての準備ができたら、ホストの時刻 T（そろった時刻 + 100 ms）を接続のときに測った時計のずれ（06 の `clock`）で各エージェントの時計に直して「T に呼ぶ」を送る。エージェントは T の 20 ms 手前まで眠り、残りは回して待ってから呼ぶ（スパイク S-10: この PC で 0.01 ms 以下）。端末をまたぐ競合（同時の登録など）を、端末の置き場所や遅さによらず再現するため。決まり: 中のステップは `on` と、要素への操作（`click` / `type` / `select` / `addSelect` / `expand` / `collapse`）を **1 つだけ**書いた `do`（と `note`）。`wait` / `onlyIn` / `goto` / `reload` / `probe` / 故障の注入は書けない。端末はすべて別（エージェントは端末ごとに準備を 1 つ保持する）。`uia` / `web` の端末だけ。Web の端末は Playwright が探すと呼ぶを分けないので、準備は何もせず、T に操作の全体を始める。どれかの準備が失敗したら、その操作の失敗（中断。ほかの端末の準備は呼ばない。エージェントは次の準備で捨てる）。記録の `action` は端末ごとに `data.sync: true`、`data.lateMs`（エージェントが呼び始めた時刻 − T。T を過ぎてから fire が届いたときに正）。判定には触れない（操作の出し方だけ。再判定の結果は変わらない）。1.42A までのエージェントは準備を知らないので、操作の失敗 `unknown op 'prepare' (sync needs an agent of 1.43A or later)` になる。

ステップの中の順序: `wait` → `onlyIn`（1.8A、`on` の端末がこの状態でなければ、このステップを飛ばす。記録の `skip`）→ `do` → `parallel` → `quiet` → `reach` → `capture` → `check`（1.61A、下）→ `hold`（1.20A、G-12。このステップを終えた後、その時間は次のステップに進まない。到達しなかったステップでは待たない。`parallel` の中には書けない）。`do` は `type` → `select` → `click` の順に、書いたものすべてを行う（1.8A。以前は1つだけ）。1.39A（S-9 の W-6・W-7、UIA の端末だけ）: `expand: <要素>` / `collapse: <要素>`（ExpandCollapse パターン。ツリーのノード・Expander・コンボ・子のあるメニューの項目。パターンが無ければ操作の失敗 `element <要素> cannot be expanded`）と `addSelect: { <要素>: <項目> }`（複数選択の一覧で、今の選択を残して足す。SelectionItem の `AddToSelection`）。順序は `expand` → `type` → `select` → `addSelect` → `click` → `collapse`。Web の端末には書けない（検証の誤り）。探索の操作（`actions`）には書けない。`select` の広げ（1.39A、W-7、UIA）: (1) 項目は SelectionItem パターンを持つ子孫だけから名前で探す（1.38A までは名前の同じ中の文字（TextBlock）にも当たり `cannot be selected` で中断した）。(2) 見つからなければ ItemContainer パターンの `FindItemByProperty`（Name）で探し、仮想化で木に無い項目は `Realize` してから選ぶ（画面外の行）。(3) 項目を ` > ` でつないで書くと経路（`select: { tree: "Fruits > Apple" }`）: 途中の項目を順に探して開き（ExpandCollapse）、最後の項目を選ぶ。項目の名前に ` > ` を含むものは選べない [仮案-70]。UIA の端末で、ValuePattern が無く RangeValue パターンを持つ要素（Slider など）への `type` は、文字を数（不変カルチャ）として `SetValue` する（1.39A、W-6。数でなければ操作の失敗 `element <要素> needs a number`、範囲の外は UIA の誤りのまま）。1.23A（機能案 P-6）: `goto`（URL、または今のページからの相対のパス。`${変数}` は使えるが `${secret:}` は使えない（履歴やサーバーのログに残るため））と `reload: true` は、Web の端末だけ・`do` に単独で書く。行き先は `launch.url` と同じオリジン（スキーム・ホスト・ポート）だけ [仮案-50]。ページの読み込み（`load`）まで待ち、10 秒で失敗（操作の失敗 → 中断）。記録の `action` は `op: goto`（`data.text` = 書いたままの行き先）/ `op: reload`。1.31A（運用試行の改善案 T-2）: `probe: <1 行>` は、対象のプローブの命令の受け口へその文を送る（`uia` / `log` の端末だけ、`do` に単独で書く）。押せる要素の無い対象（Canvas に描くゲームなど）を動かすため。`${変数}` と `${secret:}` は `type` と同じく置き換える（記録の `action` は `op: probe`、`data.text` は置き換える前の形）。対象がどう受け取ったかは、続く `reach` で確かめる（エージェントは書けたら成功とする [仮案-58]）。プローブが受け口を登録していなければ操作の失敗（中断）。故障の注入（`restart` / `kill`）は単独で書き、`on` は要らない。`quiet`（1.8A）は、状態記号が来なくなってからその時間待つ（最大 5 秒。行き先の状態が決まっていない操作の後に使う）。

**入っている文字からの選択**（1.68A、[仮案-101]）: `select` / `addSelect` の項目を、名前（完全一致）のほかに条件で書ける。表の行を実行中に分かる値で指すには、`do` に `row` を添える。

```yaml
- { on: app, do: { select: { cboCity: { contains: 大阪 } } } }              # 部分一致。{ pattern: "^大阪" } は正規表現
- { on: app, do: { select: { tblTickets: { column: 番号, equal: "${num}" } } } }   # 表の行を選ぶ(Web では行を押す)
- { on: app, do: { click: btnCancel, row: { column: 番号, equal: "${num}" } } }    # その行のボタンを押す(btnCancel は cell の要素)
```

- 1 つに決まらなければ操作しない: 当たる項目が無い・2 つ以上あると中断し、文に今ある項目（当たった項目）を 5 つまで出す。名前での完全一致だけは、前からの決まりのまま、同じ名前が並んでいれば最初の 1 つ。列の値（`column`）では完全一致でも 2 行あれば誤り。
- 正規表現の中の `${変数}` は、値を文字どおりに当てる（記号を逃がす）。
- セルを押す・入力するとき: UIA はセルの中のチェックボックス、無ければ中のボタン・リンク（1.69B。1 つならそれを押す。2 つ以上なら操作せず、候補を出して中断。押せない（disabled）なら `actWait` まで待つ）、どちらも無ければセル自身（WPF では行が選ばれる）。入力はセル自身。Web はセルの中の最初の見えるボタン・リンク・入力欄、無ければセル自身。
- 端末: UIA と Web（`<select>` のほか、`role=listbox` と、押すと開く `role=combobox`）。AT-SPI は `select` の条件だけ（`column` は不可）、Android は名前だけ。

**ブラウザーでの `expand` / `collapse`**（1.69A、[仮案-102]）: Web の端末でも書ける。`<details>` か見出しの `<summary>` は `open`、ほかの要素は `aria-expanded` を見て、**違うときだけ**押す（もう開いていれば何もしない）。どちらも無い要素は、開いているかが分からないので操作の失敗（`use click`）。表のセルには書けない。`addSelect` は UIA だけのまま。

**確認の値を後の手順で使う `check.capture`**（1.69A、[仮案-103]）: 合格した確認の値を変数に取り、以降の手順で `${名前}` として使う（番号をサーバーが決めるときなど）。

```yaml
- check: { http: { url: "http://localhost:5080/api/latest", expect: { status: waiting } }, capture: { num: number } }  # JSON のたどり方（expect と同じ）
- check: { command: make-ticket, capture: { id: last } }                                                               # 標準出力の最後の行
- { on: web, do: { type: { search: "${num}" } } }
```

取るのは合格した回の値だけ。値が無い・1 つの値でない（リストや対応表）・1,000 文字を超えるときは**決められない**（中断。空の値のまま進まない）。取った値は記録の `check` の `captured` に残るので、秘密を取らない。`pass: true` のコマンド（最後の行は True）と `HEAD` には書けない。

**確認 `check`**（1.61A、[仮案-91]）: 規定の操作の後に、ホストでスクリプトを実行して合否を決める。`check: { command: <commands の名前>, pass: exit0 | true, within: 5s, every: 1s, env: { 名前: 値 } }`。ステップの中では `capture` の後・`hold` の前（capture した値を `env` で渡せる）。到達しなかったステップでは行わない。`command` は system.yaml の `commands` の `run` を持つもの（`http` は合否を返さないので不可。実行してよいのは今までどおり `commands` に書いたものだけ）。**合否の約束** `pass`: `exit0`（既定）= 終了コード 0 で合格・1 で不合格・ほかは決められない。`true` = 標準出力の最後の空でない行が `True` で合格・`False` で不合格（大文字小文字は問わない）・ほかは決められない（終了コードは見ない。PowerShell の `-File` は `$false` を返しても終了コード 0 なので、True / False を出すスクリプトはこちら）。`within` を書くと、合格するまで `every`（既定 1s）ごとに実行し直し、最後の回で決める（画面の操作の結果が DB やファイルに遅れて出るため）。省略時は 1 回。1 回の実行は `commands` の `timeout`（既定 30s）で打ち切り、その回は決められない。`env` の値には `${変数}` と `${secret:名前}` を書け、**環境変数だけ**で渡す（コマンド行に埋め込まない: 引用符の崩れと、画面の値でコマンドが変わることを避ける）。作業フォルダは定義フォルダ。借りた端末（`--attach`）でも同じコマンドを使う（`attached` の代わりは使わない）。記録は `check`（06）、判定は記録だけから（05 §5.2: 不合格は `check-failed`、決められないは `action-failed` = 中断）。不合格・決められないステップの後は、`reach` と同じく中断する（`continueOnFailure: true` なら続ける）。`parallel` の中には書けない。ホストで動く（エージェントの PC で動かすのは後の段）。

**ネットワーク応答の確認 `check: { http: … }`**（1.64A、[仮案-97]）: コマンドの代わりに、ホストが HTTP の要求を 1 つ送り、応答で合否を決める。続けて見張る値は `adapter: http` の端末に書く（こちらは手順の中で確かめるもの）。

```yaml
- check:
    http:
      url: "http://localhost:5080/api/tickets/${num}"   # 先は system.yaml に出てくるもの(か checkOrigins)だけ。${変数} はパスと問い合わせに(URL の書き方に直す)
      method: GET                                       # GET(既定)/ HEAD / POST / PUT / PATCH / DELETE
      headers: { Authorization: "Bearer ${secret:api}" }
      body: '{"name":"${name}"}'                        # Content-Type の既定は application/json。変数の値は JSON の文字列として逃がす
      status: 200                                       # 省略時は 200〜299。{ min: 400, max: 499 } も書ける
      expect: { data.items.0.status: done, data.items: { min: 1 } }   # "." 区切り(添字は負で後ろから。"" は応答全体)→ 期待値
      text: { contains: OK }                            # JSON でない応答の文字
      timeout: 10s
    within: 5s                                          # GET / HEAD だけ(同じ要求を何度も送るため)
```

- 状態コードか値が違う → 不合格（`check-failed`）。応答が無い・時間切れ・`expect` があるのに JSON でない・5 MB を超える → 決められない（中断）。転送（3xx）は追わない（許した先の外へ行かない）。
- 秘密は `headers` と `body` だけ（URL は記録に残るので検証の誤り）。`command`・`pass`・`env` とは一緒に書けない。

**起きてよい異常 `tolerate`**（1.66A、[仮案-99]）: シナリオの直下かステップに書く。当てはまった指摘は「許容」として理由と一緒に残し、判定・終了コード・`stopOnFailure` に数えない。

```yaml
tolerate:
  - { reason: 再試行の行が出る(BUG-7), kind: forbidden, terminal: server, contains: retrying, max: 2 }
steps:
  - check: { command: sync-done }
    continueOnFailure: true
    hold: 1s                       # 遅れて届くログもこのステップの分にする
    tolerate: [ { reason: 同期が遅い(BUG-9), kind: check-failed, contains: sync-done } ]
```

- `reason`・`kind` と、`contains`（部分一致）か `pattern`（正規表現）は必須。`terminal` と `max`（シナリオの間に許す回数。超えた分は指摘のまま）は任意。ステップの `tolerate` は、そのステップの間の指摘だけ。
- `kind` は `forbidden` / `constraint` / `constraint-open` / `agreement` / `dialog` / `undefined`。`unreached` と `check-failed` は `continueOnFailure: true` のステップにだけ書ける（ほかでは後ろの手順が流れず、何も確かめないまま合格になる）。`action-failed`・`agent-lost`・`unknown-state`・`at-start` は許せない。
- `known.yaml`（§4.1.1）との違い: `known.yaml` は判定を変えない印（夜間の要約で新しい不合格と分ける）。`tolerate` は判定を変える（そのシナリオでは起きてよいと決めたもの）。ダイアログが出てもよいだけなら `dialogs: { X: allow }`。

不合格で止める `stopOnFailure`（1.35A、運用試行の改善案 U-2(A)、D-2-1）: 途中の判定（1 秒ごと、06 §6.1）で不合格の種類の指摘（`forbidden` / `constraint` / `agreement`、1.45A から `dialog` も）が 1 つでも確定したら、そのときのステップの待ち（`wait` / `quiet` / `reach` / `hold`）を打ち切り、後ろのステップと探索を行わずに後片付けへ進む。期限前の到達・制約は保留なので、それだけでは止まらない。**既定は true**（1.34A までは最後まで流していた。動きの変更）。シナリオに `false` を書くか、コマンド行の `--no-stop-on-failure` で今までどおり最後まで流す（`--stop-on-failure` / `--no-stop-on-failure` はシナリオより優先）。観測（`observe`）には効かない（人が操作している最中に打ち切らない）。探索の `explore.stopOnFailure`（探索の手順を選ぶのをやめる）は今までどおりで、シナリオの `stopOnFailure` は steps と探索の両方に効く。止めたときは出力・レポート・記録（`scenario.stop`）に理由を出し、後ろのステップは `not executed (stopped)` と出す（後ろは試していないことが分かるように）。

早めにあきらめる `reach.giveUpAfter`（1.35A、U-2(B)、D-2-2 / D-2-3）: 次をすべて満たして `giveUpAfter` の間続いたら、`within` を待たずに到達しなかったことにする（指摘は同じ `unreached`、文は `gave up on …`、05 §5.2）: (1) 端末の今の画面が目当ての状態の `screen` と同じ、(2) 状態の `expect`（と `reach.expect`）のどれかが外れている、(3) **その端末の状態（読んでいる値すべて・画面・ダイアログ）が 1 つも変わっていない**（端末全体で見る。外れていないキーが動いていれば、まだ処理の途中とみなす。測り始めは待ちの開始と最後の変化の遅い方）。画面が違う間・値が動いている間・状態に `screen` が無いときはあきらめない。既定はモデルの `settings.reachGiveUpAfter`、それも無ければあきらめない（変化の無いまま遅れて正しい値が来る対象で早く止まりすぎないよう opt-in）。長い `within`（曲の終わりを待つ 3 分など）の到達に付けるとよい。規則は `Core/Judging/ReachWatch`（純粋関数）で、実行があきらめた時点を記録（`reach.giveup`）に残し、判定はその時点までで到達を判定する（rejudge でも同じ判定）。

**ダイアログの扱いの上書き**（1.45A、D-1）: シナリオの `setup.dialogs: { <端末>: { <ダイアログ>: <扱い> } }` はそのシナリオの間、ステップの `dialogs: { <ダイアログ>: <扱い> }` はそのステップの間（ステップの開始から次のステップの開始まで）、モデルの `dialogs`（4.3）を上書きする。ステップの `dialogs` は `on` の端末のダイアログ（`on` が要る）。`off` で扱いを無くす。

```yaml
setup:
  launch: [app]
  dialogs: { app: { UpdateNotice: off } }                  # このシナリオではお知らせそのものを試すので、自動で答えない
steps:
  - on: app
    do: { click: btnSave }
    dialogs: { SaveConfirm: { do: { click: confirmYes } } } # このステップの間だけ答える
    reach: { state: Saved, within: 3s }
```

操作の前の待ち `settings.actWait`（1.36A、X-5、[仮案-59]）: `do` の `click` / `type` / `select` は、要素が見つかり押せる（enabled）ようになるまで、この時間まで待ってから操作する（既定 3s。Web の端末は 1.35A までも Playwright が 3 秒待っていたので、その上限をこの値にする）。起動の直後のように、窓は出たがまだ押せない間の操作で中断しない（S-8 では窓が出たのが 0.65 秒、押せるのが 1.0 秒だった）。待った時間は記録の `action` の `data.waitedMs`。上限で押せなければ今までどおり操作の失敗（中断）で、文に `(waited 3.0s)` を付ける。`"0s"` で待たない。 1.44A（D-0・D-3）: UIA の端末では、要素の入った窓がモーダルの下で Win32 で無効な間と、主ウィンドウが隠れている間も「押せない」として待つ（03 §3.1.1・§3.1.4）。自分で閉じる「処理中」の窓の後の操作は、窓が閉じてから押す。閉じないダイアログ（お知らせなど）が開いていれば、上限で中断し、文にダイアログの ID が出る（`element not enabled: btnSave (window 'Main' is disabled while dialog 'Notice' is open) (waited 3.0s)`）。 1.38A（W-11）: UIA の端末で、読み取り専用の欄（ValuePattern の `IsReadOnly`）への `type` は待たずに操作の失敗 `element <要素> is read-only`（1.37A までは UIA の例外の文 `Operation is not valid due to the current state of the object.` だった、S-9）。

故障の後の到達（1.36A、X-1、Q-1、[仮案-62]）: 故障の注入（`restart` / `kill`）の後の最初の到達（注入したステップ自身の `reach`、または注入の後で最初に `reach` を持つステップ）は、**注入より後に端末の状態が変わってから**満たしたものだけを数える。注入の直後、まだ何も気づいていない端末が前の状態のまま到達を通してしまう（試用 E: サーバーの再起動の 23ms 後に、切断に気づく前の状態で「再接続した」が通り、再接続は一度も確かめていなかった）のを防ぐ。故障に関係しない端末が変わらないことを確かめるときは `reach.allowUnchanged: true`。実行の待ちと判定（05 §5.2）が同じ規則を使う。

## 4.5 検証（`statescope validate`）

1.61A: `check.command` が `commands` にあり `run` を持つこと、`pass` が `exit0` か `true`、`within` が時間の書き方、`every` が正の時間、`env` の名前が環境変数の名前（英数字と `_`）で、`${secret:}` のファイルがあること、`parallel` の中に無いこと。

1.36A: `settings.actWait` / `settings.startupGrace` が時間の書き方であること、`screens` の `main` の正規表現、`main` に `title` か `class` があること、`main` が `uia` の端末にだけあること。

1.35A: `reach.giveUpAfter` が正の時間で `within` より短いこと、`settings.reachGiveUpAfter` が時間の書き方であること。

1.31A: `do.probe` が単独であること（click / type / select / goto / reload と混ぜない）、空でないこと、`on` の端末が `uia` か `log` であること。1.30A: `setup.launchWith` の端末が同じシナリオの `setup.launch` にあること、端末が `uia` か `log` で `launch.path` を持つこと、`args` か `env` のどちらかがあること。

スキーマ（読み込み時）に加えて、端末・エージェント・状態・コマンドの参照、正規表現、時間の書き方、`do` と `forbidden` の「1つだけ」、制約の `data` の参照先の端末、シナリオ ID の重複を調べる。1.8A から: 故障が system.yaml の `faults` で許可されていること、`parallel` の中身（2つ以上、`on` / `do` / `wait` / `note` だけ。1.43A: `sync: true` なら `on` と要素への操作 1 つだけの `do`、端末はすべて別、`uia` / `web` の端末だけ、`parallel` の無いステップに `sync` を書かない）、探索の設定（手数が正、割合が 0〜1、端末に `actions` があること）、探索の操作（`click` / `type` / `select` のどれか、または単独の `goto` / `reload`（1.24A、Web の端末だけ）、値の候補は `values` か `from` のどちらか1つ、`from` の参照先の端末、同じ状態で名前が重ならないこと）。1.25A から: `covered` 属性（03 §3.1.2）を UIA の端末の `expect`（状態・禁止状態・制約の `then.expect`・`reach.expect`）に書いていないこと。 1.44A から: `window.state`（03 §3.1）は `uia` の端末だけ、`window` の属性は `state` だけ、値を書くなら `normal` / `minimized` / `maximized` / `hidden` のどれか。`screens` の要素の名前に `window` / `ui` / `process` を使っていないこと（予約）。1.45A から: ダイアログの扱い（モデルの `dialogs`、シナリオの `setup.dialogs`、ステップの `dialogs`）が `uia` の端末だけ、ダイアログの ID がその端末の `screens` の `dialogs` にあること、扱いが `wait` / `do` / `allow` / `off` のどれか 1 つ、`off` はシナリオ・ステップだけ、`max` は `do` だけで 0 以上、`wait` が正の時間、`do` は要素への操作か `probe`（故障の注入・`goto` / `reload` は不可）、ステップの `dialogs` に `on` があること。1.5A から: 出来事の `log` / `probe` の「1つだけ」、ログの出来事はログの端末だけ、制約のきっかけの「1つだけ」、参照する出来事が `events` にあること、出来事の側の `data` が `event.<名前>` でログのパターンにそのグループがあること。

1.47A: `notify.command` が `commands` にあること、`notify.when` が `always` / `notPassed` / `changed` のどれか。`known.yaml` の各項目に `reason` があること、`contains` と `pattern` のどちらか 1 つ以上（`kind` だけで全部を既知にしない）、`scenario` が定義にあること、`kind` が指摘の種類であること、`pattern` が正規表現、`until` が `yyyy-MM-dd`。

1.37A: ダイアログの規則に `title` / `class` / `text` の少なくとも 1 つがあり正規表現であること、`class` / `text` は `uia` の端末だけ。要素の `in` が同じ端末のダイアログの規則の ID であること、`uia` の端末だけ。`button` は正の整数で、`in` があり、`id` / `name` / `path` / `all` / `css` が無いこと、その端末が `uia` で `win32Dialogs: true` であること。`win32Dialogs` は `uia` の端末だけ。

### 4.5.1 定義の索引（`statescope export <defs> --index [--out file]`、1.50A）[仮案-86]

ほかの道具（追跡の台帳の道具など）が、定義の中身を StateScope の YAML の書き方（`like:`・既定値・検証）を知らずに読めるように、**検証を通った定義**を JSON 1 つにして書く。検証の誤りがあれば書かず、誤りを出して終了コード 1。`--out` が無ければ標準出力に JSON だけ、あれば書いた先と件数を 1 行。作るのは Core の `DefinitionIndex.Build`（純粋関数）。

- 1.64A〜1.65A で足したもの: ステップの `check.http`（`method`・`urlPath`・`expectPaths`。ホスト・ヘッダー・本文・期待値は書かない）、`never`（`name`・`states`・`event`・`off`・`refs`）。無ければ項目ごと出さない。
- 形: `format: "statescope-index/1"`、`tool`（版）、`schema`、`system`、`modelHash`（判定の記録と同じ、どのモデルの索引か）、`terminals[]`、`constraints[]`、`agreements[]`、`scenarios[]`、1.61A から `commands[]`（確認に使うコマンドだけ: `name` と `files` = コマンド行に書いた定義フォルダの中のファイル。コマンド行・環境変数の値は入れない）。手順の `check` は `{command, pass}`。
- **端末**: `name`・`adapter`・`like`・`launch`（実行ファイルの**名前だけ**と URL の**パスだけ**）・`log`（形式）・`http`（データ源の URL の**パスだけ**。サーバーの API に結ぶため）・`data`（http の値のキー）・`screens`（画面の判定の規則）・`dialogRules`・`elements`・`states`・`forbidden`・`events`・`dialogs`（扱い。`kind` は wait / do / allow / off）。`like:` の端末は写した後のモデルと画面で書く。
- **要素** `elements[]`: screens に書いた要素（`id`・`name`・`css`・`path`・`all`・`in`・`button`・`cell`）と、書いていないがモデル・シナリオ・制約・画面の判定が参照する要素（`implicit: true`。uia はキーをそのまま AutomationId として `id` に、web は data-testid・id で探すので `id` なし）。screens に書いたがどこも参照しない要素は `used: false`。予約の名前（window / ui / process）と、http・log の端末の値は要素にしない。
- **状態** `states[]`: `screen`・`dialog`・`expectKeys`（`要素.属性`）・`elements`（キーの最初の区切りまで）・`actions`（探索の操作。`ops` は `{kind, element}`、kind は expand / type / select / addSelect / click / collapse の順）。
- **制約** `constraints[]`: `when`・`then`・`data` と、読む要素の一覧 `refs`（`端末.要素`、または端末だけ。`data` の `端末.要素.属性` から。`event.…` は端末の参照にしない）。一致の規則も `refs`。
- **シナリオ** `scenarios[]`: `id`・`title`・`skip`・`stopOnFailure`（1.60A、書いたときだけ）・`launch`・`explore`（対象の端末、故障の有無）・`steps[]`（`path` は 1 からの番号、`parallel` の中は `3.1`。`on`・`ops`・`goto` / `reload` / `probe` は有無だけ・`fault` と対象・`reach`（端末・状態・`expectKeys`・`giveUpAfter`〔1.60A: 到達の値、無ければモデルの `settings.reachGiveUpAfter`。早めにあきらめる到達を使うシナリオを、ほかの道具が選べるように〕）・`wait`・`sync`・`onlyIn`・`note`）。
- **書かないもの**: 入力の値（`type` / `select` の文字、`probe` の命令、`${secret:}`）、`goto` の行き先、起動の引数・環境変数・トークン・PC ごとのパス、URL のホスト・ポート、時刻。**同じ定義なら同じ内容**（差分で比べられる）。
- [仮案-86]: 形と「要素の名前は `expect` のキーの最初の区切りまで」の規則。追跡の台帳の道具との連携の試作（StateScope のサンプルで縦に 1 本）で足りない項目が出たら足す。互換の無い変更をしたら `statescope-index/2` にする。

## 4.6 未決事項・仮案

- [仮案-81] 既知の不具合は `known.yaml`（定義フォルダの直下、1.47A）で、当てはめは指摘の文の部分一致か正規表現。代案: 指摘の署名（`FindingSignature`）をそのまま書く（正確だが人が書きにくい）/ 実行のレポートから「既知にする」で書き出す（デスクトップ画面、後）。確かめる条件: 実際の夜間の実行で、書きやすく、関係の無い指摘まで隠さないか
- [仮案-78] ダイアログの扱い（1.45A、D-1。置き場所・種類・答えるのはホスト・`wait` の延長はエージェント・指摘 `dialog` は利用者が推奨どおりに決めた）の数: 答えてから閉じるのを待つ 2 秒、`do` の `max` の既定 5。代案: 答えの後の待ちを設定にする（`settings.dialogAnswerClose`）/ `max` の既定を無し（何度でも答える。お知らせの出すぎに気づけない）。確かめる条件: 実際の対象のお知らせ・確認で、答えてから閉じるまでが 2 秒に収まるか、5 回で足りるか。扱いと禁止状態の両方に同じダイアログを書いたときの検証の警告（検討の §3.4）は入れていない（検証に警告の仕組みが無い。禁止が勝つことは書いた）。

- [仮案-70] `select` の経路は項目の名前を ` > ` でつないで書く（1.39A、W-7）。代案: リストで書く（`select: { tree: [Fruits, Apple] }`。`select` の値の型が変わる）/ 区切りを `/`（日付の `2026/12/24` と重なる）。確かめる条件: 実際の対象のツリーで書きやすいか、名前に ` > ` を含む項目が無いか
- [仮案-71] 複数選択への追加は別の操作 `addSelect` にする（1.39A、W-7）。代案: `select` にリストを書くと全部を選ぶ（値の型が変わる）。確かめる条件: 実際の対象の複数選択の一覧で困らないか
- [仮案-72] 項目の名前を中の最初の文字の要素から取る `itemName: text`（1.40A、W-9）。代案: 中のすべての文字をつなぐ（GridView の行が `Apple 1` になる）/ 項目の Name を正規表現で置き換える。確かめる条件: 実際の対象の DataTemplate で、最初の文字が名前になっているか
- [仮案-73] 表のセルは要素の `cell: { row, column }`（行は番号か名前、列は番号か見出し）で、読むたびに探し直す（1.40A、W-10）。代案: 列ごとに `all` で読む（行と列の組が分からない）/ 表全体を 2 次元の値で読む属性（大きな表で記号が重い）。確かめる条件: 実際の対象の表（数百行、列の並べ替え）で速さと書きやすさ
- [仮案-67] ダイアログの規則は `title` / `class` / `text` の書いたものすべてで当て、どれにも当たらない題名の無い窓の ID は `untitled <クラス>`（1.37A、X-3）。代案: 本文の先頭を ID にする（文言が変わると ID が変わる）/ 当たらない窓は空の ID（1.36A まで。何の窓か分からない、試用 E の Q-4）。
- 第一版では、期待値に変数（`${num}`）は使えない（`do` の文字列だけ）。
- [仮案-09] 未定義の状態の落ち着き時間 500ms。
- [仮案-59] 操作の前の待ちの上限 `actWait` の既定 3s（1.36A、X-5）。Web の端末の上限と揃えた。代案: 1s（遅い対象で中断が残る）/ 10s（本物の「押せない」不具合の中断が遅れる）。確かめ方: 夜間の実行で `waitedMs` の分布を見る。
- [仮案-62] 故障の後の最初の到達は、注入より後の変化を要る（1.36A、Q-1）。故障に関係しない端末には `allowUnchanged: true` を書かせる。代案: 注入した端末と、制約でつながる端末だけに効かせる（書き手が書かずにすむが、どの端末が影響を受けるかの推測が外れると見かけの合格が残る）/ 変化が無くても一定の時間（1 秒など）たてば認める（気づくのが遅い対象で見かけの合格が残る。試用 E の切断の検知は 90ms だったが、TCP のタイムアウトなら数十秒）。
- [仮案-50] `goto` の行き先は `launch.url` と同じオリジンだけ（代案: どこへでも / system.yaml に許すオリジンの一覧）。
