# 02 構成要素と動作環境

## 2.1 全体

```
ホスト(statescope, .NET 10) ──WebSocket(ws://<agent>/ws, JSON)──> エージェント(Windows, .NET 10)
   ├ 定義フォルダ(system.yaml, screens/, model/, scenarios/)          ├ UIA アダプタ ── WPF / WinForms の対象アプリ(+ プローブ C#)
   ├ runs/<実行ID>/(記録、判定、レポート、証拠)                     ├ Web アダプタ ── Playwright ── Edge / Chrome / Firefox(+ プローブ JS)
   └ MCP サーバー(statescope mcp) ── Claude Code                    └ ログ転送 ── サーバーのログファイル(+ サーバーの起動・終了)
```

接続の向きは**ホストからエージェントへ**（エージェントが待ち受ける）[仮案-15]。1台のエージェントは同時に1つのホストとだけつながり、新しい接続が来たら古い接続を切る。

## 2.2 ホスト（`src/StateScope.Host`）

| 部品 | 役割 |
|---|---|
| `Cli` | サブコマンドの入口。終了コード 0 = 成功、1 = 使い方・定義の誤り、3 = 合格でない / 実行の失敗 |
| `Runner` | 接続、事前診断、時計のずれの記録、端末の設定、シナリオ実行、証拠の取得、記録 |
| `AgentClient` | エージェント1台への WebSocket。要求と応答を id で対応づける |
| `Reporter` | `report.html` と `summary.md` |
| `Triage` | 実行後の AI 分類（`claude -p`） |
| `Explore` | 画面の要素ツリーの採取、AutomationId の点検 |
| `McpServer` / `StateScopeTools` | MCP サーバー（標準入出力） |

判定・定義・記録の型は OS に依存しない `src/StateScope.Core` に置く（`Definitions/`, `Judging/`, `Records/`, `Protocol/`, `Symbols/`）。

## 2.3 エージェント（`src/StateScope.Agent`）

- **Android（1.62A）**: `AndroidAdapter`（両方の TFM）が adb とエミュレータの中の橋渡しで読み・操作する（03 §3.1.6）。
- **OS（1.51A、Linux 対応 L-1）**: `net10.0-windows`（Windows: トレイ・UIA・Win32 のダイアログ・電源・スクリーンセーバー・操作の記録）と `net10.0`（Linux など: Web・ログ・データ源）の 2 つを作る。Windows だけの部品は csproj の条件（`Compile Remove`）と `#if WINDOWS` で分ける。Linux では: トレイなし（`--no-tray` の形で動く）、プローブの受け口は 1.53A から Unix ソケット（`CoreFxPipe_<名前>`、相手の PID は `SO_PEERCRED`、03 §3.3）、`--keep-awake` は警告して無視、`uia` の端末は構成のときに断る、閉じる要求は SIGTERM（3 秒で終わらなければ強制終了）、プロセスの祖先は `/proc/<pid>/stat`、`status` の `interactive` は `DISPLAY` / `WAYLAND_DISPLAY` があるか、`os` を返す。配布物（Windows）は `-f net10.0-windows` で作る。Linux の GUI（初回は Qt）は 1.52A の `AtspiAdapter`（03 §3.1.5。Linux の TFM だけに入れる）。1.52A: Linux のエージェントは SIGTERM を自分で受けて端末を片付けてから終わる（Kestrel が既定の終了を取り消すため）

- 起動: `StateScope.Agent.exe --token-file <path> [--port 7700] [--listen 127.0.0.1] [--allow 127.0.0.1,...] [--name pc1] [--log path] [--no-tray] [--keep-awake]`
  - 既定は `127.0.0.1` だけで待ち受ける（ファイアウォールの確認を出さない）。他の PC のホストから使うときは `--listen 0.0.0.0 --allow <ホストの IP>`。
  - ログの既定: `%LOCALAPPDATA%\StateScope\agent.log`。画面の値は書かない。
- 常駐: ユーザーのデスクトップのあるセッションで動かす（UIA の制約、2.7-3）。ログオン時の自動起動は、スタートアップへのショートカット登録で行う（第一版はインストーラーを持たない）[仮案-24]。
- 論理端末ごとに `TerminalRuntime`（ポーリングのスレッド）と、アダプタ（`UiaAdapter` / `WebAdapter` / `LogAdapter`（ログのファイルを追う。1.13A: `log.stdout` なら起動したプロセスの標準出力と標準エラーを読む。読み残しは 10000 行まで溜め、超えたら古いものから捨ててエージェントのログに数を出す） / `HttpAdapter`（1.6A、データ源。決まった周期で GET し、値の取り出しは Core の `Symbols/HttpValues`））を持つ。
- `ProcessHost`: 対象アプリの起動・終了。状態は `notStarted / starting / running / closed / exited / crashed`。
- `ProbeServer`: 名前付きパイプ `statescope-probe`（1.12A: エージェントの `--probe-pipe <name>` で変えられる。起動したアプリには環境変数 `STATESCOPE_PROBE_PIPE` でその名前を渡し、C# と Node.js のプローブはそれを読む。同じ PC で 2 つのエージェントを動かすと同じ名前のパイプを取り合い、申告が別のエージェントに届いて捨てられるため。StateScope の自己試験でテスター版と試験対象の版を並べたときに分かった。借りたプロセス（`--attach`）は環境変数を受け取らないので既定の名前を使う）。接続してきたプロセスの ID で端末を決める: 端末が起動した（借りた）プロセス自身か、その子孫（1.10A。`cmd /c node …` のように包んで起動したとき、申告するのは子のプロセス）。祖先はつないだときに一度だけ求める（最大 16 段）。対応付けた端末・捨てたことは、変わったときにエージェントのログに出す（`probe pid=… -> terminal …` / `no terminal runs this process …`）。`uia` と `log`（1.10A から値と画面も）の端末が受ける。1.31A（運用試行の改善案 T-2）: 命令用のパイプ `<パイプ名>.cmd`（既定 `statescope-probe.cmd`）でも待ち受ける。エージェントは書くだけで、命令を受ける受け口を登録したプローブだけがつなぐ（申告用のパイプは今のまま受けるだけ）。つないできたプロセスの端末は、申告と同じ規則で送るときに決める。切れた・書けなかった接続は捨てる。2 本に分けるのは、Python の標準の `open()` のような同期の入出力では、1 本のパイプで読み込みが待っている間、同じハンドルの書き込み（申告）が止まるため（試作 S-7、[結果](../../prototype/review/spike-S-7-2026-12-06.md)）。
- 事前診断: `status` 要求に `interactive`（デスクトップがロックされていないか）を返す。ホストは false なら実行しない（R-8）。1.51A: ただし、そのエージェントに画面を読む端末（`uia`・`atspi`・headless でない `web`）が無ければ問わない（ログ・データ源・headless の Web だけなら画面の無い PC でも流せる。ホストの `Runner.NeedsDesktop`）。
- 画面の維持（1.28A）[仮案-54]: `--keep-awake` で起動すると、エージェントが動いている間ずっと、OS の電源の要求（`PowerCreateRequest` / `PowerSetRequest` の「ディスプレイが要る」「システムが要る」。理由の文は `StateScope agent: keeping the display on for UI Automation tests`）を出す。無操作によるディスプレイの電源オフとスリープ、それに続く画面のロック（「画面が消えたらサインインを求める」など）を止める。終了するときに要求を取り消す（プロセスが終われば OS も取り消す）。既定は出さない（開発者の PC で常駐させたとき、画面を消さないままにしないため）。試験機・夜間の無人実行では付ける。
  - **疑似の入力は使わない**（一定時間ごとのキー入力・マウスの移動はしない）。疑似の入力は対象アプリや他のウィンドウに入って判定を変えうる（StateScope は操作に疑似の入力を使わない、の決まりと同じ）。また、組織がグループポリシーで決めた無操作のロック（「対話型ログオン: コンピューターの非アクティブ状態の制限」）を、操作があったように見せて回避しない。そのロックは電源の要求では止まらない（意図どおり。試験機を外すかは管理者が決める）。
  - スクリーンセーバーを閉じる（1.45A、[仮案-79]）: `--keep-awake` のとき、エージェントが動いている間、0.5 秒ごとにスクリーンセーバーが動いているか（`SPI_GETSCREENSAVERRUNNING`）を見て、動いていれば閉じる（`ScreenSaverGuard`）。スクリーンセーバーは専用のデスクトップ `Screen-saver` で動く（Windows 11 で見た。ロックつきでなくても）ので、そこを開いて表示中の窓に `WM_CLOSE` を送る（窓のプロセスは、そのデスクトップを開いている間に読む。閉じた後は 0 が返った）。同じデスクトップの窓（クラス `WindowsScreenSaverClass`、無ければ `.scr` のプロセスの窓）も見る。1 秒で閉じなければ、その窓の `.scr` のプロセスを終わらせる（D3D の Mystify は `WM_CLOSE` で窓だけ消え、プロセスと「動いている」が残った）。`status` 要求の前にも閉じるので、実行の前の警告は出なくなる。**疑似の入力は使わず、設定も変えない**（起動そのものを止める `SPI_SETSCREENSAVEACTIVE` は、設定ファイルに書く書かないに依らず誤り 329 で断られた。Windows 11、2026-12-12）。**手を出さないもの**: グループポリシーで決められたスクリーンセーバー（`HKCU` / `HKLM` の `Software\Policies\Microsoft\Windows\Control Panel\Desktop`）と、再開時にサインインを求めるもの（`SPI_GETSCREENSAVESECURE`。画面のロックという保護を外さない）。その場合は起動のときに警告 `keep-awake: screen saver left alone: …` を一度出す。動き出してから閉じるまで最大 0.5 秒＋閉じるまでの時間は、UIA の操作が遅くなりうる。ログに `keep-awake: closed the running screen saver …` / `ended the running screen saver …`。
  - 電源の要求は `powercfg /requests`（管理者）で `DISPLAY` / `SYSTEM` の欄に理由の文とともに出る。要求を出せなかったときはエージェントのログに警告を出して、そのまま動く（試験は続けられる）。

## 2.4 プローブ SDK

- C#: `src/StateScope.Probe`（netstandard2.0 [仮案-01]）。`StateProbe.Screen(id)`, `StateProbe.Report(key, value)`, `StateProbe.Event(name, (key, value)...)`（1.5A、起きたことを値つきで。送り直さない）。背景のスレッドが送り、例外を投げず、待たせない。キューは 1000 件で古いものから捨てる。つながったら最新の画面と値を送り直す。1.31A: `StateProbe.OnCommand(Action<string>)`（命令の受け口。登録したときだけ命令用のパイプにつなぎ、背景のスレッドから命令の文を渡す。受け口の例外は握りつぶす）。
- JS: Web アダプタがページに `window.StateProbe = { screen, report }` を差し込む。`window.StateProbe.event(name, data)`（1.5A）もある。アプリ側は `window.StateProbe?.screen("Admin")` のように書けば、エージェントがいないときは何もしない。
- Node.js（1.10A）: `probes/node/statescope-probe.js`（依存なし、対象に写して使う）。`screen(id)` / `report(key, value)` / `event(name, data)`。線の形は C# と同じパイプ。約束も同じ（例外を投げない、待たせない、ソケットとタイマーを `unref` してプロセスを生かし続けない、エージェントがいなければ何もしない、つながったら最新の画面と値を送り直す）。パイプは受け取り専用なので `allowHalfOpen: true` で開く。1.31A: `onCommand(fn)`（命令の受け口。登録したときだけ命令用のパイプにつなぐ。ソケットは `unref`）。
- Python（1.31A、改善案 T-7）: `probes/python/statescope_probe.py`（標準ライブラリだけ、対象に写して使う）。`screen(id)` / `report(key, value)` / `event(name, **data)` / `on_command(fn)`。Node 版と同じ作りと約束（デーモンスレッド、2 秒ごとのつなぎ直し、上限 1000 のキュー、つながったら最新の画面と値を送り直す、出来事は送り直さない、`STATESCOPE_PROBE=0` で止める）。相手が閉じたパイプへの書き込みは `OSError`（`BrokenPipeError` に限らない）になるので、どれも切れたとみなしてつなぎ直す。
- ほかの言語: 部品は持たない。線の形（[03 §3.3](03-symbols-and-protocol.md)）とテーラリング・ガイド（[../tailoring.md](../tailoring.md) §4.2、§5.2）のルールで書く。

## 2.5 サンプルシステム（`sample/`）

[../../sample/README.md](../../sample/README.md)。受付端末（WPF）、呼出表示端末（WinForms、SignalR）、管理画面（Web、500ms のポーリング [仮案-20]）、サーバー（ASP.NET Core ＋ SQLite、JSON ログ）。仕込んだバグは6種。

## 2.6 動作環境

- Windows 10 / 11（x64）、.NET 10。Web アダプタは端末にインストールされた Edge か Chrome（Playwright のブラウザのダウンロードは不要）。Firefox は Playwright の Firefox を入れる（配布物では `tools\install-firefox.cmd`、§2.6.1）。
- 配布物（§2.6.1）で動かすときは、.NET 10 Desktop Runtime と ASP.NET Core Runtime 10（どちらも x64）。ソースからビルドするときは .NET 10 SDK。
- 開発で確かめた環境: Windows 11（Insider Preview）、.NET SDK 10.0.404、Edge 158。

### 2.6.1 配布物（1.27A）

ソースから `deploy/build.ps1` で作る ZIP（`deploy/out/StateScope-<版>-win-x64.zip`、Git の対象外）。Release 構成・フレームワーク依存（`win-x64`）で発行し、自己完結にはしない（3 つの実行ファイルとサンプルで重複する .NET の分を避けるため。2026-12-06 確定: 別の PC で配布物を試した後、利用者が決めた）。

| フォルダ | 中身 |
|---|---|
| `bin/host/` | `statescope.exe`（CLI と MCP サーバー） |
| `bin/agent/` | `StateScope.Agent.exe`（Playwright の駆動部 `.playwright/` を含む） |
| `bin/desktop/` | `StateScope.Desktop.exe`（ホストの処理を同じプロセスで呼ぶ） |
| `probes/` | `csharp/StateScope.Probe.dll`（netstandard2.0）、`node/statescope-probe.js`、`python/statescope_probe.py`（1.31A） |
| `sample/` | サンプルシステムの実行ファイル（`apps/`）と定義（`statescope/`。起動のパスを `apps/` に書き換えたもの） |
| `docs/` | 利用者向けのマニュアル（`guide/ja.html`、`guide/en.html`、画像）、AI 向けの要領書（`ai/setup-guide.md`、英語） |
| `ai/statescope-setup/` | Claude Code のスキル（`SKILL.md` と要領書の写し）。利用者の定義を置くプロジェクトの `.claude/skills/` に写して使う |
| `tools/` | `run-sample.ps1`（トークンを作り、エージェントを起動し、サンプルを流して止める。知らない引数と仕込んだバグの名前の誤りはエラーにし、流す前に有効なバグを出す。1.27B）、`install-firefox.cmd`（同梱の Playwright の駆動部で Firefox を入れる） |
| ルート | `README.md`、`LICENSE`、`THIRD-PARTY-NOTICES.md`、`SECURITY.md`、`licenses/`（MIT・Apache-2.0 の全文） |

- 3 つの実行ファイルは別のフォルダにする（依存の版がぶつからないように。デスクトップ画面とホストは同じ DLL を持つ）。
- 作るたびに、ZIP そのものを `deploy/scan.py` で調べる（作業 PC のユーザー名・マシン名・ホームのパス・Git の名前とメール・トークンの形・PDB のパス。ASCII / UTF-8 / UTF-16LE）。見つかれば終了コード 1。メールアドレスは一覧にするだけ（同梱の第三者のものがある）。
- 版の情報は `BUILD-INFO.txt`（版と作った日。非公開の履歴のコミット ID は入れない）。
- 署名はしない（SmartScreen の警告が出ることを README とマニュアルに書く）。

## 2.7 未決事項・仮案

- [仮案-15] 接続の向き（ホスト → エージェント）と、エージェント1台に同時に1接続。MCP の `current_state` を実行中に呼ぶと実行側の接続が切られる（第一版の制約）。
- [仮案-20] サンプルの管理画面は SignalR ではなくポーリングで一覧を更新する（U-1 の SignalR は表示端末で使う）。
- [仮案-24] 自動起動の仕組みは持たない（手順書で案内）。
- [仮案-54] 画面の維持はエージェントの `--keep-awake`（既定は出さない）で、エージェントが動いている間ずっと、OS の電源の要求（ディスプレイ・システム）を出す。代案: 一定時間ごとの疑似の入力（採らない: 判定を乱しうる、組織の無操作のロックを回避してしまう）/ 既定で出す / ホストがつないでいる間だけ出す（夜間の実行の合間にロックされ、次の実行の事前診断で止まる）/ 別のミニツールにする。スクリーンセーバーが電源の要求で止まるかは未確認（Microsoft の文書は止まらないと書く）。確かめ方: 利用者の試験機で、ロック・画面オフの時間より長く無操作で置いて、ロックされないこと。
- [仮案-79] スクリーンセーバーは `--keep-awake` のときに、動き出したら閉じる（1.45A。0.5 秒ごとに見る。`WM_CLOSE`、閉じなければ `.scr` のプロセスを終わらせる）。代案: 起動そのものを止める（`SPI_SETSCREENSAVEACTIVE`。Windows 11 で誤り 329 で断られた）/ 別の選択肢 `--close-screensaver`（`--keep-awake` と分ける。試験 PC では両方とも要るので一つにした）/ 疑似の入力（採らない）。確かめる条件: スクリーンセーバーの種類（GDI の `.scr`、写真）と、夜間の実行の間に動き出したときに検出が乱れないか
- [仮案-46] プローブの申告は、端末のプロセス自身か、その子孫から受ける（祖先はつないだときに一度だけ求める、最大 16 段）。ID の使い回しで誤った端末に対応付く可能性は残る（1.10A）。
- [仮案-47] ログの端末は `launch.url` の応答まで `process.state` を `starting` にする（1.10A）。
