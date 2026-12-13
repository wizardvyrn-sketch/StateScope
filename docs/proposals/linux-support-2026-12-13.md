# Linux の対象への拡張の検討（2026-12-13）

利用者の依頼（2026-12-13）: 「StateScope を Linux アプリに対しても活用できる形に拡張を検討して。Linux 端末は Fedora 44 の PC が手元にあるが、Claude のクラウドセッションでソフト拡張〜動作確認のサイクルが回せると良い」。

この文書は検討で、製品のコードは変えていない。技術の確かめは試作 S-13（[結果](../../prototype/review/spike-S-13-2026-12-13.md)）。決まったら spec 02・03・04・09 に移す。

## 0. 結論（先に）

1. **できる見込みが立った**: クラウドのセッション（Ubuntu 24.04 のコンテナ）で、Linux の GUI アプリを仮想の画面（Xvfb）の上で動かし、**AT-SPI**（Linux のアクセシビリティ。UIA に当たる）で読み・押せた。**C# から MIT のライブラリ 1 つ（Tmds.DBus.Protocol）で直接呼べ**、合成の入力は使わない（StateScope の決まりのまま）。3 回とも合格、要素を探すのに 2〜5 ms。
2. **作り**: エージェントを「OS に依らない本体」と「Windows だけの部品」に分け、Linux 用に **`atspi` のアダプタ**を足す。ホスト・Core（判定・記録・定義）は今のまま（Core は OS に依らず、ホストは Linux で動く: 単体テスト 292 中 290 が Linux で合格、落ちる 2 件は `cmd.exe` を使うテスト）。定義の書き方は `adapter: atspi` を足すだけで、状態記号・モデル・シナリオ・判定は変わらない。
3. **クラウドで回すサイクル**: 環境の準備（apt で Xvfb・AT-SPI・GTK、.NET 10）→ ビルド → 単体テスト → **Linux のサンプル**（サーバー＋Web の管理画面＋Linux の GUI の受付端末）を Xvfb の上で `run` → 判定・網羅・JUnit。Windows の UIA・デスクトップ画面・自己試験は、今までどおり Windows の PC で。
4. **段**: L-1 エージェントの分割と、Linux で Web・ログ・データ源の端末を動かす → L-2 `atspi` のアダプタ（読み・操作・画面・ダイアログ・プロセスの限定）→ L-3 Linux のサンプルとクラウドの関門 → L-4 Fedora 44 の実機（Wayland）。

**利用者に決めてほしいこと**は §8（Linux のサンプルの GUI の作り方、実機の位置づけ、L-1 から始めるか）。

> **2026-12-13 の利用者の決定**: (1) **Linux の初回は Qt に対応**（Q-1 は Avalonia でなく Qt）。(2) ライセンスは「MIT から変わるので、連携用の別モジュールをプラグインとして入れる形が良いか」→ §9 の形（**本体は MIT のまま、Qt を使う部分だけを本体の外の別モジュール `extensions/qt/` に**）で進める。(3) **Fedora 44 での確認は、仕上がりが進んでから**（Q-2）。(4) ほかは推奨どおり（Q-3: **L-1 から**、Q-4: Wayland の画像は L-4 で）。試作 S-14（[結果](../../prototype/review/spike-S-14-2026-12-13.md)）で、**PySide6（Qt 6.12）の画面を AT-SPI で読み・押し・ダイアログまで 3 回とも合格**。

---

## 1. 目的・ゴール・初版の範囲

- **目的**: Linux で動く複数端末のシステム（Linux の GUI クライアント、Web、サーバー）も、Windows と同じ定義・判定・記録で確かめられるようにする。あわせて、**StateScope 自身の開発をクラウドのセッションで回せる**ようにする（今は関門の半分が Windows の PC でしか流せない）。
- **ゴール**:
  - G-1 Linux の GUI の端末（`adapter: atspi`）で、状態記号の読み取り・`click` / `type` / `select`・画面の判定・ダイアログ・禁止の状態が、uia の端末と同じ書き方で動く。
  - G-2 Linux のエージェントで Web（Playwright の Chromium・Firefox）・ログ・データ源の端末が動く。
  - G-3 クラウドのセッションで、Linux のサンプルの全シナリオが Xvfb の上で流れ、関門（単体・Linux のサンプル）として毎版使える。
- **初版の範囲**: **Qt 6（Widgets）**のアプリ（利用者の決定 2026-12-13）。X11（Xvfb を含む）の上で、`objectName`（AT-SPI の accessible id）か名前で要素を指せるもの。GTK・Avalonia・Qt Quick は後。Wayland は読み取りと操作まで（証拠のスクリーンショットは L-4 で）。
- **入らない**: Linux 版のデスクトップ画面（WPF。設定・実行・ライブ・見直しは CLI と report.html で代える）、トレイ常駐（Linux は `--no-tray` の形だけ）、合成の入力（xdotool など）。

## 2. UX の狙い

- **同じ書き方**: 端末の `adapter: atspi` 以外は、画面（`screens/`）・モデル・シナリオ・制約を Windows と同じに書ける。要素の `id` は Linux では accessible id、無ければ `name`（AT-SPI の名前）と `role`。
- **クラウドの 1 コマンド**: `scripts/linux-session.sh -- <コマンド>` が Xvfb・D-Bus・AT-SPI のバスを立ててから中のコマンドを流し、終わったら片付ける。Claude のクラウドのセッションでも、手元の Fedora でも同じ。
- **見つからないときの説明**: `check` が Linux でも、ID の無い要素の一覧（`lint-ids` に当たる）と、`GTK_MODULES` / `QT_LINUX_ACCESSIBILITY_ALWAYS_ON` などアクセシビリティを有効にする手がかりを出す。

## 3. 全体構成と技術

```
ホスト（Windows / Linux、今のまま）── WebSocket ── エージェント
                                                   ├─ 本体（OS に依らない）: Kestrel・TerminalRuntime・Web・ログ・データ源・起動・プローブの口
                                                   ├─ Windows: UiaAdapter・Win32Dialogs・KeepAwake・ScreenSaverGuard・OperationRecorder・トレイ
                                                   └─ Linux:   AtspiAdapter（Tmds.DBus.Protocol、MIT）・プロセスの見分け（/proc）
```

- **AT-SPI の呼び方**: D-Bus を直接（Tmds.DBus.Protocol 0.95.x、MIT、.NET 8/9 と netstandard2.0。S-13 で確かめた）。libatspi（LGPL）を P/Invoke する案は、依存の決まり（MIT 互換だけ）から採らない。
- **画面のない環境**: Xvfb（X11）＋ `dbus-run-session` ＋ `at-spi-bus-launcher`。GTK は `GTK_MODULES=gail:atk-bridge`（GTK3）、Qt は `QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1`。
- **Web**: Playwright .NET。クラウドでは Playwright のブラウザーの取り込み先が網で止まる場合があるので、入っている Chromium を `launch.browserPath`（新設の案）か環境変数で指す。
- **プローブ**: 名前付きパイプ（Windows）を Linux では Unix ドメインソケットに（.NET の `NamedPipeServerStream` は Linux で Unix ソケットとして動くので、C# と Node のプローブはそのまま動く見込み。要確認）。

## 4. ソフトウェア構成（変更点）

| 場所 | 今 | 変える |
|---|---|---|
| `src/StateScope.Agent` | `net10.0-windows`、WinExe、WinForms（トレイ） | `net10.0-windows;net10.0` の 2 つにする。Windows だけの 7 ファイル（UIA・Win32・電源・スクリーンセーバー・操作の記録・トレイ）は Windows のときだけ入れる（`Condition`）。`Program` はトレイを Windows だけに |
| `TerminalRuntime` | `"uia" => new UiaAdapter` | `"atspi" => new AtspiAdapter`（Linux のとき）。OS に合わないアダプタは起動の事前診断で断る |
| `ProcessHost` | Toolhelp32・EnumWindows | Linux は `/proc/<pid>/task`・`/proc/*/stat` で子孫、窓は AT-SPI のアプリの PID |
| `Agent.cs` | `Desktop.ScreenSaverRunning`（user32） | Windows のときだけ。Linux は「画面のロック」を `loginctl` で診断（読むだけ） |
| Core | — | 変えない。定義の検証に `atspi` を足す（`win32Dialogs` は uia だけ、など） |
| テスト | `cmd.exe` を使う 2 件 | OS で `.cmd` / `.sh` を分ける（Linux の CI で全部通す） |
| `sample/` | WPF・WinForms・Web・サーバー | Linux の受付・表示端末（§8 Q-1）を足し、`sample/statescope-linux/` に Linux の定義 |
| `scripts/` | `selftest.ps1` など（PowerShell） | `linux-session.sh`（Xvfb・D-Bus・AT-SPI を立てて流す）、`linux-gate.sh`（単体＋Linux のサンプル） |

## 5. デバッグ容易性

- **同じ記録**: `events.jsonl`・`verdicts.json`・`coverage.json`・`report.html` は OS に依らない（Core が作る）。Linux の実行も `rejudge` で再判定できる。
- **エージェントのログ**: Linux は `--no-tray` の標準出力と `agent.log`（Windows と同じ書式）。AT-SPI の呼び出しの時間を `findMs` / `callMs` / `readMs`（1.41A の内訳）にそのまま入れる。
- **要素ツリー**: `statescope explore --terminal <atspi の端末>` で AT-SPI の木を保存（role・名前・accessible id・状態）。ID の無い要素を `lint-ids` で。
- **クラウドで見える化**: Xvfb の画面を `xwd` で撮って証拠の画像にする（X11 のとき）。Wayland（Fedora の既定）は L-4 で扱う。
- **事前診断**: エージェントの起動のときに、AT-SPI のバスにつながるか・`DISPLAY` / `WAYLAND_DISPLAY`・アクセシビリティが有効か（`org.a11y.Status.IsEnabled`）を出す。

## 6. 詳細設計（AtspiAdapter）

| UIA の今の作り | AT-SPI での対応 |
|---|---|
| 主ウィンドウ（対象のプロセスの持ち主の無い表示中の窓） | 対象の PID の AT-SPI のアプリ（バスの名前 → `GetConnectionUnixProcessID`）の子のうち、role `frame` / `window` で SHOWING のもの |
| ダイアログ | **役割の数**（`GetRole`: ALERT 2・DIALOG 16・FILE_CHOOSER など）か MODAL の状態。**`GetRoleName` の文字は道具で違う**（Qt は `alert message`、S-14）。題名は Qt の `QMessageBox` は窓の題名、GTK の MessageDialog は種類の名前（`Error`、S-13）→ 規則に `role` と本文（`text`）も使えるように |
| AutomationId / Name | `AccessibleId`（at-spi 2.34 以降）。**Qt 6 は `objectName` を親からつないだ経路**（`QApplication.win.QStackedWidget.QWidget.btnNew`、S-14）→ 要素の `id` は**最後の区切り**で当て、`path` は経路の一部で。GTK3 は `atk_object_set_accessible_id` の値そのまま。`Name` |
| `enabled` / `visible` / `checked` / `selected` / `expanded` | 状態の SENSITIVE / SHOWING / CHECKED / SELECTED / EXPANDED |
| `text` / `value` | Text（`GetText`）・Value（`CurrentValue`）・名前 |
| `items` / `count` | 子（list / table の行）の名前。Selection・Table インターフェース |
| Invoke / Value / Selection / ExpandCollapse | Action（操作の**名前**で選ぶ: Qt は `Press` / `Toggle` / `Show Menu`、GTK は `click`。押せないボタンは操作 0 個）/ EditableText（`SetTextContents`）/ Selection（`SelectChild`）/ Action の `expand or contract` |
| モーダルの下を押さない（1.44A D-0） | 窓の MODAL の子があるか、対象の要素の窓が SENSITIVE でないか |
| 要素の使い回し（1.42A） | オブジェクトのパス（`:1.42` + `/org/a11y/atspi/accessible/123`）を保持し、SHOWING を 1 回の `GetState` で確かめる |
| 変化の検出（ポーリング） | 最初はポーリング（今と同じ）。後で AT-SPI のイベント（`StateChanged`・`TextChanged`）で起こす |

- **シーケンス（1 回の読み取り）**: 対象のアプリ（PID で特定）→ 主ウィンドウ → 参照要素（ID → オブジェクトのパスを保持、画面が変わったら探し直す）→ 属性ごとに `GetState` / `Properties.Get` / `GetText` → 状態記号の差分（今の `TerminalRuntime` のまま）。
- **セキュリティ**: 操作してよいのは対象のプロセス（とその子孫）のアプリの要素だけ（今の UIA の規則と同じ）。パスワードの欄（role `password text`）は「入力あり / なし」だけ送る。SECURITY.md と spec 09 に Linux の行を足す。

## 7. クラウドでのサイクル（Claude のセッション）

1. **環境**（セッションの準備の script。`apt-get install -y xvfb at-spi2-core dbus-x11 python3-gi gir1.2-gtk-3.0 gir1.2-atspi-2.0`、.NET 10 SDK）。S-13 でこのコンテナに入ることを確かめた。
2. **作る・試す**: `dotnet build` → `dotnet test`（Linux で全部通るように 2 件を直す）→ `scripts/linux-session.sh -- dotnet run --project src/StateScope.Host -- run sample/statescope-linux`。
3. **関門**（Linux 版）: 単体・Linux のサンプル・Linux の eval（仕込みのバグの検出）。Windows の関門（自己試験・UIA のサンプル）は Windows の PC で版ごとに。
4. **手元の Fedora 44**: 同じスクリプトを Xvfb で流すのと、本物の GNOME（Wayland）の上で流すのを両方試す（L-4）。

## 8. 未決事項（利用者に決めてほしいこと）

| # | 問い | 推奨 | 代案 |
|---|---|---|---|
| ~~Q-1~~ | ~~Linux のサンプルの GUI を何で作るか~~ | **決定（2026-12-13）: Qt**。サンプルの Qt の端末は PySide6（LGPL-3.0）で、§9 の別モジュール `extensions/qt/` に置く | （Avalonia・GTK は後） |
| ~~Q-2~~ | ~~Fedora 44 の実機の位置づけ~~ | **決定（2026-12-13）: 仕上がりが進んでから**（L-4）。日々のサイクルはクラウド | — |
| ~~Q-3~~ | ~~どこから始めるか~~（**決定: 推奨どおり L-1 から**） | **L-1（エージェントの分割と、Linux で Web・ログ・データ源を動かす）**。サンプルのサーバー＋管理画面（Web）＋データ源のシナリオがクラウドで流れ、追跡の台帳の道具との連携の「実行の結果」もクラウドで取れるようになる | L-2（atspi のアダプタ）から |
| Q-4 | Wayland の証拠の画像 | L-4 で決める（ポータルの許可が要る。読み取り・操作・判定は画像なしでも成り立つ） | Xvfb / Xwayland の上でだけ撮る |

> **進み具合（2026-12-13）**: L-1 は 1.51A、**L-2（`adapter: atspi`）と L-3（`extensions/qt` の Qt の受付・表示端末、`run.sh`・`eval.sh`、`scripts/linux-session.sh`）は 1.52A で済み**。クラウドで Qt のサンプル 3/3 合格、仕込みのバグ 3 つを検出（StateScope の plan.md の 1.52A）。残りは Linux のプローブ・ダイアログの扱い・スクリーンショット・速さ、L-4（Fedora 44）。

## 9. ライセンスと、本体の外の別モジュール（2026-12-13、利用者の問いへの答え）

**問い**: 「ライセンス形態が MIT から変わるので、プラグインとして連携用の別モジュールを導入することで利用できるような形が良いか」。

**答え: 別モジュールにする形が良い。ただし、変わるのは StateScope 本体のライセンスではなく「依存するもの」のライセンスで、本体は MIT のまま保てる。**

| 部分 | Qt のコードとの関係 | ライセンス | 置き場所 |
|---|---|---|---|
| Linux のエージェント・`atspi` のアダプタ | **無し**。Qt のアプリは自分の中の AT-SPI の橋で木を出し、エージェントは D-Bus で読むだけ（Tmds.DBus.Protocol、MIT）。Qt とリンクも同梱もしない | MIT（本体） | `src/StateScope.Agent` |
| Qt の対象を動かす設定 | 環境変数（`QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1`）を起動のときに付けるだけ | MIT（本体） | `system.yaml` の `launch.env`（またはアダプタの既定） |
| Linux のサンプルの Qt の端末（受付・表示） | **使う**（PySide6 = LGPL-3.0 を import） | サンプルのコードは MIT、PySide6 は LGPL-3.0（**同梱しない**。利用者が `pip install` する） | **`extensions/qt/sample/`**（本体の `StateScope.slnx`・配布物・関門の外） |
| Qt の中に入るプローブ（後。C++ の Qt のアプリから画面 ID や内部の値を出す） | **リンクする**（QtCore、動的リンク） | プローブのコードは MIT、Qt は LGPL-3.0（動的リンクなら LGPL の条件を満たせる。GPL だけの Qt のモジュールは使わない） | **`extensions/qt/probe/`**（PySide6 のアプリは今の Python のプローブ `probes/python` がそのまま使える） |

**別モジュール（`extensions/<名前>/`）の決まり（案）**:

1. **本体から参照しない**: `StateScope.slnx`・`src/`・`tests/` のどこからも参照しない。本体との間は**開いた約束だけ**（AT-SPI、プローブのパイプの約束、定義の YAML）。
2. **配布物に入れない**: `deploy/build.ps1` の ZIP に入れない。入れるなら別の ZIP にし、依存のライセンス（LGPL-3.0 の文と、Qt の入手先・差し替えの方法）を付ける。
3. **依存のライセンスを README の先頭に書く**（`extensions/qt/README.md`: 「PySide6（LGPL-3.0）を使う。このフォルダのコードは MIT。PySide6 は同梱しない」）。`THIRD-PARTY-NOTICES.md` は本体の配布物の分だけのまま（別モジュールは自分の NOTICE を持つ）。
4. **関門は任意**: 本体の関門（単体・自己試験・サンプル）は別モジュールなしで通る。Qt の関門（`extensions/qt` の Linux のサンプル）は、別モジュールを入れた環境（クラウドのセッションの準備の script で PySide6 を入れる）で回す。
5. **依存の決まり**（CLAUDE.md「MIT 互換だけ、ほかは利用者に聞く」）は本体に適用し、別モジュールは「LGPL まで（動的リンク・同梱しない）、GPL だけのものは使わない」を書く。この変更は CLAUDE.md・`docs/publishing.md` に書く（L-3 で別モジュールを作るとき）。

この形なら、Qt を使わない利用者は今までどおり MIT の本体だけを使え、Qt の対象を試す利用者は `extensions/qt` を足して使える。将来の別の道具（Java の Swing・GTK の C のプローブなど）も同じ形で足せる。

