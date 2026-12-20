# Android の対象への拡張の検討（2026-12-19）

利用者の依頼（2026-12-19）: 「StateScope の対象アプリを Android アプリに拡張できるか。（Android シミュレータまででよい）設計を検討してみて。」

この文書は検討で、製品のコードは変えていない。試作もまだ（クラウドのコンテナには `/dev/kvm` が無く、Android SDK の配布元もネットワークの許可の外なので、エミュレータを動かせない。確かめは手元の PC の試作 S-17、§7）。決まったら spec 02・03・04・06・09 に移す。

先にある決定: 要件の K-7（Android はエミュレータまで、差し替えられるアダプタの構造だけ用意する）、2.9-2（コアは共通、プラットフォームのアダプタを差し替える。拡張: Android は adb）、**2.9-5（エミュレータの外から adb で操作する。エミュレータの中には何も入れない。1 つのエージェントが複数の論理端末を持てる構造に）**。今回の検討で 2.9-5 は見直しを提案する（§3.2、§8 Q-1）。

## 0. 結論（先に）

> **試作 S-17 の結果を反映（2026-12-19）**: 方式 B で行ける（意味の操作が全部品で効いた、一瞬のダイアログ A 0/20・B 20/20）。ただし**画面が変わった直後の最初の読みが 0.35〜2.6 秒**（要素 150〜2,050）なので、「周期ごとに木を全部読み直す」はやめ、**窓の一覧（3〜4 ms）を周期で見て、参照要素だけを絞って読み、イベントで読み直す**形に変えた。変更の全体は **§9**（§3.2・§6 の当初の記述は §9 が優先）。

1. **できる見込みは高い**。Android には UIA・AT-SPI に当たるアクセシビリティの木（`AccessibilityNodeInfo`）があり、テスト用の仕組み（`UiAutomation`。root 不要、エミュレータの普通のイメージで動く）で、**木を読む・意味の操作（クリック・文字の設定・選択・戻る）・窓の出入りの通知・画面の画像**がそろう。StateScope の「合成の入力を使わない」決まりも守れる。状態記号・モデル・シナリオ・判定・記録は変えない（定義に `adapter: android` を足すだけ）。
2. **作り**: エージェントに **`android` のアダプタ**（`AndroidAdapter`、Windows / Linux の両方の TFM）を足す。adb でエミュレータにつなぎ、エミュレータの中で動く**小さな橋渡し（StateScope Bridge。テスト用の APK、Java、依存なし）**と `adb forward` の TCP で話す。橋渡しは木の写しを返し、操作を実行し、窓の変化を知らせるだけで、照合・判定は今までどおりエージェントと Core（AT-SPI 用の `Accessibility/AxTree` を共通にして使い回す）。
3. **2.9-5 との違い**: adb だけ（中に何も入れない）では、木の読み取りが 1 回 1〜3 秒（`uiautomator dump`。100 ms の周期に合わない）、操作は座標への合成のタップ（`input tap`）になり、窓の通知も無い。**対象のアプリには何も入れず、エミュレータに橋渡しの APK だけ入れる**形への見直しをおすすめする（Q-1）。adb だけの形は、試作 S-17 の比べる相手と、橋渡しが使えないときの点検（`statescope check`）に残す。
4. **段**: A-0 試作 S-17（手元の PC。adb だけと橋渡しの試作の速さ・操作の比べ）→ A-1 `android` の端末（起動・終了・読み取り・クリック・入力・画面の画像）→ A-2 ダイアログ（権限の確認・ANR・アプリのダイアログ）・`back`・logcat・故障の注入 → A-3 Android のサンプル（受付端末の Android 版）と夜間・関門 → A-4 プローブ（Android の Java）。実機・Wear・TV・iOS は扱わない。

## 1. 目的・ゴール・初版の範囲

**目的**: Windows・Web・Linux の端末と同じ定義の書き方で、Android アプリの画面を状態として読み、シナリオで操作し、複数の端末をまたぐ判定（スマホのアプリとサーバー・Web の管理画面の食い違いなど）に入れる。

**ゴール**: ① エミュレータの上の対象アプリを、定義（screens / model / scenarios）を書くだけで `run` できる。② 判定・網羅・証拠（画像と要素ツリー）・JUnit が今の端末と同じに出る。③ 画面の無い PC（Linux の夜間の機械）でも、エミュレータを画面なし（`-no-window`）で流せる。

**初版の範囲（A-1〜A-3）**

| 入れる | 入れない（後の段・扱わない） |
|---|---|
| Android エミュレータ（x86_64 のイメージ、API 26〜36）。Windows（Android Studio のエミュレータ、Hyper-V / WHPX）と Linux（KVM） | 実機（USB・Wi-Fi の adb）: 仕組みは同じだが、端末の準備・画面のロックの扱いが別。後で |
| ネイティブの View（Activity・Fragment・RecyclerView）と Jetpack Compose（`testTag` を id として出す設定があるとき） | WebView の中身（Web アダプタの CDP でつなぐ形は後で）、ゲーム・Canvas だけの画面（木に要素が出ない） |
| 読み取り: 画面（今の Activity / プローブ / 規則）、要素の `exists` / `visible` / `enabled` / `text` / `value` / `checked` / `selected` / `count` / `items` / `focused`、`process.state` | 画面の外の項目（RecyclerView の見えていない行。木に出ない）を数えること（`scrollTo` は A-2 で検討） |
| 操作: `click`・`type`・`select`・`back`（新しい操作）・`goto`（`am start` で Activity / ディープリンク） | 座標・ジェスチャー（スワイプ・長押し・ピンチ）。必要になったら `tap:` を明示の操作として足す（Q-3） |
| ダイアログ: アプリのダイアログ、システムのダイアログ（権限の確認・ANR）、`dialogs:` の答え方 | 通知の領域・クイック設定・ホーム画面の操作 |
| 証拠: 画面の画像（端末の画面全体）、要素ツリー | 動画 |
| ログ: logcat（対象のパッケージの PID で絞る）を `log` の端末の形で | |
| 故障の注入: `kill`（強制停止） | 回転・ネットワークの遅延・電池（A-2 の後、`adb emu` で入る） |

## 2. UX の狙い

| 狙い | 具体 |
|---|---|
| 今の書き方のまま | `system.yaml` の端末に `adapter: android` と `android: { avd, package, activity }` を書く。要素は `id`（resource-id の最後の部分、または全体）・`name`（content-desc か文字）・`path`。モデル・シナリオは他の端末と同じ |
| 準備を少なく | エミュレータの起動（`avd` から）・待ち（起動の完了）・橋渡しの導入（初回だけ）・`adb forward` をエージェントが行う。人は Android SDK（`platform-tools` と `emulator`）とイメージを入れるだけ。足りないものは事前診断（`statescope doctor` の形）で具体的に言う |
| 速さ | 読み取りは 100 ms の周期に乗る（橋渡しで 1 回 20〜80 ms を見込む。S-17 で測る）。エミュレータの起動はスナップショットで数秒（起動を実行ごとにしない。シナリオごとにはアプリだけ起動し直す） |
| 何が起きたか分かる | 橋渡しが無い・古い・死んだ、エミュレータが起動しない、adb の端末が見つからない、をそれぞれ別の誤りで出す。黙って adb だけの読み取りに切り替えない |
| 学びやすさ | `statescope explore`（要素ツリーの採取と id の点検）を Android でも。Compose の `testTag` が id に出ていないときは、その旨と設定（`testTagsAsResourceId`）を案内する |
| 画面を奪わない | 操作は意味の操作（`ACTION_CLICK` など）で、PC のマウス・キーボードは使わない。エミュレータの窓は画面なしでも動く |

## 3. 全体構成と技術

### 3.1 構成

```
ホスト(statescope) ──WebSocket──> エージェント(Windows / Linux, .NET 10)
                                     └ AndroidAdapter ── adb(platform-tools) ── エミュレータ(emulator-5554 …)
                                          │  ├ adb shell am / pidof / screencap / logcat（起動・終了・状態・画像・ログ）
                                          │  └ adb forward tcp:<空き> tcp:7720 ──> StateScope Bridge（テスト用 APK、am instrument）
                                          │                                         └ UiAutomation: 木・操作・窓の通知
                                          └ adb reverse tcp:<端末ごと> ──> 対象アプリの中のプローブ（A-4、任意）
```

- 1 つのエージェントが複数のエミュレータ（論理端末ごとに `serial`）を持てる（2.9-5 のまま）。
- 対象アプリ（APK）には何も足さない（プローブを使うときだけ、利用者がアプリに入れる。今の C# のプローブと同じ）。
- エージェントの PC にエミュレータが要る（ホストは別の PC でもよい。今の LAN の構成のまま）。

### 3.2 読み取り・操作の方式の比べ

| | A. adb だけ（2.9-5 のまま） | **B. 自前の橋渡し（テスト用 APK、UiAutomation）** | C. Appium の UiAutomator2 の部品を借りる | D. Appium のサーバー全体 |
|---|---|---|---|---|
| エミュレータに入れるもの | 何も無し | 橋渡しの APK 1 つ（小さい、対象と別） | UiAutomator2 server の APK 2 つ（Apache-2.0、配布物を落とす） | 同左＋ Node.js の Appium |
| 木の読み取り | `uiautomator dump` で XML。**1 回 1〜3 秒**（見込み。**S-17 の実測 2.1〜4.7 秒**、見えていない要素を外す走査の分だけ要素数で延びる）。同時に 1 つだけ | 写しを JSON で。見込み 20〜80 ms。**S-17 の実測: 2 回目以降 4〜24 ms、画面が変わった直後の最初の読み 0.35〜2.6 秒**（要素 150〜2,050）、窓の一覧だけ 3〜4 ms → 全部の読み直しはやめ、絞って読む（§9.1） | ページのソース（XML）で数百 ms 〜 1 秒、要素ごとの探索の要求 | C と同じ＋往復 |
| 操作 | `input tap x y`（**座標への合成のタップ**）、`input text` | **`ACTION_CLICK` / `ACTION_SET_TEXT` / `ACTION_SELECT`、`performGlobalAction(BACK)`**（意味の操作） | 要素のクリックは中心へのタップの合成（UiObject2.click） | 同左 |
| 変化の通知 | 無し（ポーリングだけ） | `AccessibilityEvent`（窓の状態・中身の変化）で読みを早める | 無し | 無し |
| モーダルの下を押さない | 判断の材料が少ない | 窓の一覧（`getWindows`）と種類で判断できる | 一部 | 一部 |
| 作る手間 | 少ない | Java の 1 つの小さなアプリ（500〜800 行の見込み）と、その作り方（SDK の `android.jar`・`d8`・`apksigner`。Gradle は使わない案） | 外の API に合わせる手間、版の追従 | 依存が重い（Node.js・Appium の版） |
| ライセンス | — | StateScope と同じ（MIT）。`android.jar` は作るときだけ使い、同梱しない | Apache-2.0（同梱せず落とす形なら軽い） | 同左 |

**おすすめ: B**。StateScope の UIA・AT-SPI の端末と同じ作り（木を写して Core で照合、意味の操作、通知で早める）になり、判定の質（モーダルの下を押さない・一瞬のダイアログを捕まえる）を保てる。A は「何も入れない」の利点が大きいが、読み取りの周期（100 ms）が 10 倍以上遅く、一瞬のダイアログ・食い違いを取り逃すので、StateScope の検出の役目に合わない。A は S-17 の比べる相手と、橋渡しを入れられない端末での `check`（読むだけ）に残す（使うときは結果にそう書く。黙って切り替えない）。

### 3.3 技術の選定（B の場合）

| 項目 | 選ぶもの | 理由・注意 |
|---|---|---|
| エミュレータとの通信 | `adb`（Android SDK の platform-tools。利用者が入れる。同梱しない） | 標準の道具。エージェントはプロセスとして呼ぶ（adb のプロトコルを自前で話さない。版の違いに強い） |
| 橋渡しの起動 | `adb shell am instrument -w -e port 7720 <橋渡し>/.Bridge` | テスト用の仕組み（Instrumentation）は root 不要で `UiAutomation` を持てる。**同時に UiAutomation を使えるのは 1 つ**（`uiautomator dump`・Appium と同時に使えない → 事前診断で知らせる） |
| 橋渡しとの通信 | `adb forward tcp:<エージェントの空きポート> tcp:7720`、1 行 1 件の JSON | 今のプローブの線の形に近い。認証: エージェントが起動のたびに作る合言葉を `-e token` で渡し、最初の行で照合（同じ PC のほかのプロセスが forward のポートにつながっても使えない） |
| 橋渡しの言語・作り方 | Java（Android の API だけ、依存なし）、`javac` + `d8` + `aapt2` + `apksigner` のスクリプト（Gradle を使わない） | 作る道具を小さく。配布物には作った APK を入れる（StateScope の MIT。`android.jar` は同梱しない） |
| 木の写しの形 | 要素ごとに `ref`・`id`（resource-id）・`cls`（クラス名）・`text`・`desc`（content-desc）・`hint`・状態のビット（clickable / enabled / checked / checkable / selected / focused / password / visibleToUser / editable / scrollable）・`bounds`・`children`。窓ごとに種類（アプリ / システム / 入力方式）・題・パッケージ・層 | Core の `AxNode` に写して照合を使い回す（§6.2） |
| 画像 | `adb exec-out screencap -p`（PNG） | エミュレータの画面だけなので、ほかのアプリの中身の問題は小さい（システムの通知の領域は写る。証拠の扱いは今と同じ） |
| 起動・終了・状態 | `am start -W -n <パッケージ>/<Activity>`、`am force-stop`、`pidof <パッケージ>` | `close` は Android に「行儀よく閉じる」が無い → 戻る操作でなく強制停止を「閉じた」とする（印を付けるので `closed`）。印なしで PID が消えたら `crashed`、logcat の `crash` バッファも見る |
| ログ | `adb logcat --pid=<PID> -v epoch`（PID は起動し直すたびに更新） | 今の `log` の端末の読み方（形式・パターン）にそのまま流す |
| エミュレータの起動 | `emulator -avd <名前> -no-window -no-audio -no-boot-anim [-read-only]`、`adb wait-for-device` と `getprop sys.boot_completed` | スナップショットで速く起動。並べて流すときは `-read-only`。起動はエージェント（端末の設定に `avd` があるとき）、既に動いているエミュレータを使う設定（`serial` だけ）も |

## 4. ソフトウェア構成（変更点）

| 場所 | 変更 |
|---|---|
| `src/StateScope.Core/Definitions` | `SystemDef` の端末に `android: { serial?, avd?, package, activity?, bridge?: auto|off }`。`DefinitionSet` の adapter の検査に `android`（`launch.path` の代わりに `android.package`）。`screens` の画面の規則に `activity:`（今の Activity の名前の正規表現）を足す |
| `src/StateScope.Core/Accessibility` | `AxTree` を AT-SPI と Android で共通に: 役割・状態の数は今の `AxRole` / `AxState` に寄せ、Android のクラス名・フラグからの写し方を `AndroidAx`（純粋関数）に。id の区切りを源ごとに（AT-SPI は `.`、Android は `:id/` の後ろ） |
| `src/StateScope.Core/Protocol` | 新しい操作 `back`（04 §4.4 の `do: { back: <端末> }`）。`act` の `action` に `back` |
| `src/StateScope.Agent` | `AndroidAdapter : IAdapter`（両方の TFM）、`Adb`（adb のプロセスの呼び出し・時間切れ・誤りの文）、`BridgeClient`（forward・合言葉・要求と応答・通知）、`EmulatorHost`（起動・待ち・止め方）。`TerminalRuntime` のアダプタの選び方に `android` |
| `android/bridge/`（新） | 橋渡しのソース（Java）、作るスクリプト（`build.sh` / `build.ps1`）、`README`。作った APK は配布物の `tools/android/` に |
| `src/StateScope.Host` | 事前診断に Android（adb の有無・端末・橋渡しの版・UiAutomation の取り合い）、証拠の対象に `android`、`Runner.NeedsDesktop` は `android` を問わない（エミュレータは画面なしで動く） |
| `sample/android/`（A-3） | 受付端末の Android 版（Java。サーバーへは `10.0.2.2`）、定義 |
| `probes/android/`（A-4） | `StateScopeProbe.java`（依存なし、写して使う）。`screen` / `report` / `event` / `onCommand` |

## 5. デバッグ容易性

- **ヘッドレス**: エミュレータは `-no-window` で、ホスト・エージェントは今どおり CLI。橋渡しも画面を持たない。Linux の画面の無い機械（KVM があれば）で全部流せる。
- **エミュレータ無しのテスト**: Core の写し方・照合（`AndroidAx`）は、橋渡しの写しの JSON を固定の入力にした単体テスト（Linux）。エージェントの `AndroidAdapter` は `IAdb` と `IBridge` の差し替えで、記録した写し・応答を返す偽物でテストする。
- **橋渡しの単体の点検**: `statescope android bridge-check [--serial …]`（仮の名前）で、導入・起動・合言葉・木の写し 1 回・時間を表で出す。橋渡しは自分のログを logcat のタグ `StateScopeBridge` に出す（件数・時間・誤りの種類だけ。画面の文字は出さない）。
- **エージェントのログ**: adb の呼び出し（命令の種類・終了コード・時間。引数の文字・画面の値は書かない）、橋渡しの接続・切断・つなぎ直し、写しの要素数と時間（遅いときだけ）、エミュレータの起動の段階。
- **証拠**: 失敗のときに画像と要素ツリー（今の形）。橋渡しが死んだときは adb の `uiautomator dump` を 1 回だけ撮り、そう書いた証拠にする（判定には使わない）。
- **誤りを分ける**: `adb not found` / `no device <serial>` / `emulator did not boot within …` / `bridge not installed (run …)` / `bridge version mismatch` / `UiAutomation is used by another client` / `target app is not installed`。どれも構成の誤り（終了コード 1）か実行の失敗（3）に分け、黙って続けない。

## 6. 詳細設計

### 6.1 クラス

```csharp
// Agent
sealed class AndroidAdapter : IAdapter {           // 端末 1 つ
  IAdb _adb; IBridge _bridge; EmulatorHost? _emu;   // avd があれば起動も持つ
  int? ProcessId { get; }                           // 端末の中の PID（プローブの対応付けには使わない: 端末ごとの reverse のポートで決める）
  Task<JsonNode?> LaunchAsync(LaunchDef? l);        // am start -W、PID を待つ、logcat を張り直す
  Task CloseAsync();                                // am force-stop、closed の印
  Task KillAsync();                                 // am kill / force-stop、印なし → crashed
  Observation Observe(ProbeState probe);            // 写し → AndroidAx.ToAx → Core の照合 → 値
  Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait); // 探す → 待つ → 橋渡しに意味の操作
  Task<JsonNode?> ScreenshotAsync(); Task<JsonNode?> TreeAsync();
}
interface IAdb { Task<AdbResult> RunAsync(string serial, IReadOnlyList<string> args, TimeSpan timeout); }
interface IBridge {                                  // BridgeClient が実装
  Task<BridgeSnapshot> SnapshotAsync(CancellationToken ct);          // 窓の一覧＋木
  Task<BridgeActResult> ActAsync(string nodeRef, string action, string? text, CancellationToken ct);
  Task GlobalAsync(string action, CancellationToken ct);             // back
  event Action<BridgeEvent> Changed;                                  // 窓の状態・中身の変化（まとめて）
}
sealed class EmulatorHost { Task<string> StartAsync(string avd, EmulatorOptions o); Task StopAsync(); }

// Core
static class AndroidAx {                             // 純粋関数
  AxNode ToAx(BridgeNode n);                         // クラス名・フラグ → AxRole / AxState
  (AxNode? Main, IReadOnlyList<(string Id, AxNode Root)> Dialogs) Windows(BridgeSnapshot s, MainRule? main);
  string? ScreenOf(BridgeSnapshot s, ScreenRules rules);  // activity: の規則
}
```

橋渡し（Java）: `Bridge extends Instrumentation`（`onStart` で TCP を待ち受け）、`TreeWriter`（`getWindows()` の各窓の根から幅優先、表示中だけ、上限 3,000）、`Actions`（`performAction` / `performGlobalAction`、結果の真偽）、`Events`（`setOnAccessibilityEventListener`、20 ms でまとめて通知）。

### 6.2 役割・状態の写し方（要点）

| Android | AxRole / AxState |
|---|---|
| `Button`・`ImageButton`・clickable の View | PushButton |
| `EditText`（password なら PasswordText） | Entry / PasswordText（文字は `text`、パスワードは有無だけ） |
| `CheckBox`・`Switch`・`ToggleButton`・`RadioButton` | CheckBox / ToggleButton / RadioButton、`checked` → Checked |
| `Spinner` | ComboBox（`selected` は表示中の文字） |
| `RecyclerView`・`ListView` の子 | List と ListItem（見えている行だけ） |
| `TabLayout` の項目 | PageTab |
| `TextView` | Label（名前 = 文字） |
| enabled / visibleToUser / selected / focused / checkable | Sensitive / Showing / Selected / Focused |
| 窓の種類 APPLICATION で根がダイアログ（`DecorView` の窓が主と別）、`TYPE_SYSTEM` の権限の確認・ANR | Dialog（題は窓の題、無ければ最初の文字） |

### 6.3 シーケンス

**端末の構成と起動**

```
Host → Agent: configure(android 端末)
Agent → EmulatorHost: avd があれば起動 → adb wait-for-device → boot_completed を待つ
Agent → Adb: 橋渡しの版を確かめる（無い・古い → install）
Agent → Adb: am instrument -w -e port 7720 -e token <合言葉> …（背景で保つ）、forward tcp:<空き> tcp:7720
Agent → Bridge: hello(token) → 版・API レベル
Host → Agent: launch
Agent → Adb: am start -W -n pkg/.Main → pidof pkg（PID）→ logcat --pid を張り直す
Agent → Bridge: snapshot（主ウィンドウが出るまで、上限つき）→ 応答（title）
```

**読み取り（周期 100 ms、変化の通知で早める）** — S-17 の後は §9.1 の形（窓の一覧を周期で、参照要素は絞って読む）が優先

```
Bridge → Agent: changed（まとめた通知）または 周期
Agent → Bridge: snapshot → 窓と木の JSON
Agent → AndroidAx: ToAx / Windows / ScreenOf → Core の照合で値
Agent → Host: symbol（diff）
```

**操作**

```
Host → Agent: act(click, btnSubmit, waitMs)
Agent: 写しで要素を探す → 押せる（enabled、上にモーダルが無い）まで待つ（上限 waitMs）
Agent → Bridge: act(ref, click) → performAction(ACTION_CLICK) の真偽
  （偽 = その View がクリックを受けない → 誤り「element does not accept click」。座標のタップに黙って替えない）
Agent → Host: ActResult
```

### 6.4 状態 × 場合（抜粋、各マスは「成功」か「理由つきの誤り」）

| 状態 | 起動 | 読み取り | 操作 | 閉じる |
|---|---|---|---|---|
| エミュレータが無い / 起動しない | 誤り（構成） | — | — | 何もしない |
| 橋渡しが無い | 導入してから続ける（`bridge: off` なら誤り） | — | — | — |
| 橋渡しが途中で死んだ | — | つなぎ直しを 3 回 → だめなら端末を失敗（記号に `ui.blocked` は付けず、実行の失敗） | 同左 | adb だけで行う |
| アプリが未導入 | 誤り `target app is not installed` | — | — | — |
| 2 回目の起動（起動中） | 前のプロセスを止めてから（今の uia と同じ） | — | — | — |
| ANR の窓が出た | — | `dialog` に ANR の ID、`process.state` は running | 主ウィンドウは押さない | 強制停止 |
| 権限の確認が出た | — | `dialog` に ID | `dialogs:` の規則で答える（ホストの仕組みのまま） | — |
| 画面が回転・別の Activity | — | 画面を決め直す（写しは毎回） | — | — |
| UiAutomation の取り合い | 誤り（構成）: ほかの道具（uiautomator・Appium）を止める案内 | — | — | — |

## 7. 確かめ方（試作 S-17、手元の PC）

クラウドのコンテナではエミュレータが動かない（`/dev/kvm` が無い・SDK の配布元が許可の外）。確かめは手元の Windows の PC（Android Studio のエミュレータ、Hyper-V / WHPX）か、Fedora の PC（KVM）で行う。

1. **準備**: Android SDK の `platform-tools`・`emulator`・`build-tools`・イメージ（API 34 か 35、x86_64、Google APIs か AOSP）、AVD を 1 つ。
2. **adb だけ（方式 A）**: 見本のアプリ（SDK の見本か、小さな自作）で `uiautomator dump` の時間（10 回の中央値）、`input tap` の成否、一瞬のダイアログ（1 秒で消える）を捕まえられるか。
3. **橋渡しの試作（方式 B）**: `prototype/S17-AndroidBridge/` に Java の最小の橋渡し（木の写し・クリック・文字の設定・戻る・通知）。測ること: 写し 1 回の時間（要素 100・500・2,000）、`ACTION_CLICK` が効く部品（Button・Compose の clickable・RecyclerView の行・Spinner の項目）、Compose の `testTag` が id に出る条件、権限の確認・ANR の窓の見え方、強制停止とクラッシュの見分け。
4. **結果**を `prototype/review/spike-S-17-…md` に書き、§3.2 の見込みの数（1〜3 秒・20〜80 ms）を測った数に置き換える。
   **→ 実施済み（2026-12-19）**: [spike-S-17-2026-12-19.md](../../prototype/review/spike-S-17-2026-12-19.md)。測った数: **A の木 1 回 2.1〜4.7 秒**（見込み 1〜3 秒）、**B は 2 回目以降 4〜24 ms、画面が変わった直後の最初の読みは 0.35〜2.6 秒**（要素 150〜2,050。見込み 20〜80 ms は温まったときだけ）。B で意味の操作が全部品で効いた。穴: ANR の窓は読めない、`testTag` は未確認。
5. **クラウドで回せる部分**: Core の写し方・照合・エージェントの偽物のテスト（Linux）。エミュレータを使う関門は、手元の PC か、KVM のある CI の機械（GitHub の Linux のランナーは KVM が使える）で、後で検討する。

## 8. 決めてほしいこと（おすすめつき）

> **決定（2026-12-19、利用者）: Q-1〜Q-6 はすべておすすめどおり。** 2.9-5 を見直してエミュレータに橋渡しの APK だけ入れる（要件 [requirements-decisions.md](../requirements-decisions.md) 2.9-5 を更新）、まず手元の PC で試作 S-17 を作って速さを測ってから A-1、座標のタップは既定で使わない、初版は View と Compose、確かめるのは手元の Windows の Android Studio のエミュレータ、本体に入れて橋渡しは `android/bridge/`。

| # | 決めること | おすすめ | 代案 |
|---|---|---|---|
| Q-1 | 2.9-5「エミュレータの中には何も入れない」の見直し | **対象のアプリには何も入れず、エミュレータに橋渡しのテスト用 APK だけ入れる（方式 B）**。adb だけ（A）は比べる相手と、入れられない端末の読むだけの点検に残す | 2.9-5 のまま adb だけ（周期 1〜3 秒、座標のタップ）/ Appium の部品を借りる（C） |
| Q-2 | 進め方 | **A-0 試作 S-17（手元の PC）で数を測ってから A-1** | 試作なしで A-1 から |
| Q-3 | 合成の入力（座標のタップ・スワイプ） | **既定では使わない。意味の操作が効かない部品は誤りにする**。必要なら明示の操作 `tap:` / `swipe:` を後で足す（エミュレータの中だけに効くので、PC の画面を奪う心配は無い） | 意味の操作が効かなければ黙ってタップに替える（StateScope の決まりに反する） |
| Q-4 | 初版の対象の UI | **ネイティブの View と Compose（`testTag` を id に出す設定つき）** | View だけ / WebView の中身まで |
| Q-5 | 確かめる PC | **手元の Windows の PC（Android Studio のエミュレータ）で S-17**、夜間は後で Fedora か CI | Fedora の PC から |
| Q-6 | 置き場所 | **本体（エージェントの `android` のアダプタ、橋渡しは `android/bridge/`）** | 別モジュール（Linux の検討の §9 の形） |

**S-17 を受けて足した判断（2026-12-19）**

> **決定（2026-12-19、利用者）: Q-7〜Q-10 はすべておすすめどおり。** 窓の一覧を 100 ms ごと＋参照要素だけ絞って読む＋イベントと 1 秒ごとの読み直し、押せる祖先へ 3 段まで上り `viaAncestor` を記録（`exact: true` で上らない）、組み込みのダイアログ名 `system.anr` / `system.crash` / `system.permission` を窓の種類とパッケージで決める、A-1 の最初に Gradle の見本アプリ（Kotlin・Compose・RecyclerView）で未測定の項目を確かめる。

| # | 決めること | おすすめ | 代案 |
|---|---|---|---|
| Q-7 | 読み取りの形（§9.1） | **窓の一覧を周期（100 ms）で見て、参照要素だけを絞って読み、窓・中身の変化のイベントで読み直す。安全のため参照要素の読み直しを 1 秒ごと**。木の全体は証拠・`explore` のときだけ | 周期ごとに木を全部（S-17 で成り立たないと分かった）/ イベントだけ（取りこぼしの恐れ） |
| Q-8 | 押せない部品を指したとき（§9.3） | **押せる祖先へ 3 段まで上って押し、結果とログに `viaAncestor: n` を書く**（RecyclerView・Compose の行の文字は自分では押せない。S-17 で 2 段・1 段）。要素に `exact: true` で上らない | 上らずに誤り（行の文字で書いた定義が全部書き直しになる）/ 段の上限なし |
| Q-9 | ANR・クラッシュの窓（§9.2） | **組み込みのダイアログの名前 `system.anr`・`system.crash`・`system.permission` を持つ**（窓の種類・パッケージで決め、題は言語で変わるので使わない）。ANR の窓は中身が読めず押せないので、`dialogs:` で答えられるのは「閉じる = 強制停止」だけ | 題で名前づけ（言語で崩れる）/ 区別しない |
| Q-10 | 未測定の項目の確かめ方（§9.5） | **A-1 の最初に、Gradle で作る見本アプリ（Kotlin・Compose・RecyclerView）で確かめる**。Gradle は見本だけに使い、橋渡しは今の Gradle なしの作り方のまま。WebView は初版の外のまま | 見本も Gradle なしで（Compose は Kotlin のコンパイラの部品が要り、現実的でない）/ 確かめずに A-1 を進める |

## 9. S-17 の結果を受けた設計の変更（2026-12-19）

結果: [spike-S-17-2026-12-19.md](../../prototype/review/spike-S-17-2026-12-19.md)。この節は §3.2・§6 の当初の記述より優先する。

### 9.1 読み取り: 全部の読み直しをやめ、絞って読む（Q-7）

測った事実: 木 1 回の読みは、画面が変わった直後が重い（要素 150 で 0.35 秒、550 で 0.78 秒、2,050 で 2.6 秒。1 要素あたり 1.2〜3.5 ms）。温まった後は 4〜24 ms（クライアント側のキャッシュと推定）。窓の一覧だけなら 3〜4 ms。橋渡しの中の探索（`act`）は要素 50 で 20 ms。

| 何を | いつ | どう読む |
|---|---|---|
| **窓の一覧**（id・種類・パッケージ・題・層・active / focused） | 周期 100 ms ＋ `TYPE_WINDOWS_CHANGED` / `TYPE_WINDOW_STATE_CHANGED` | `getWindows()` だけ。ダイアログ・画面の変化はここで見る（窓の**数**でなく、id・種類・パッケージ・題の変化で。S-17 では窓の数は 2 のまま変わらなかった） |
| **参照要素の値**（screens / model が使う要素だけ） | 窓が変わったとき、`TYPE_WINDOW_CONTENT_CHANGED`（源の部分木に参照要素があるとき）、安全のため 1 秒ごと | 端末を構成するとき、橋渡しに**参照要素の探し方（id・name・path）**を渡す（`watch`）。橋渡しは `findAccessibilityNodeInfosByViewId`・`ByText` で候補の節を探し、候補の節と祖先の id の並び（path の照合用）だけを返す。**当たったかどうかは今までどおり Core が決める**（照合は純粋関数のまま、橋渡しは候補を出すだけ）。前に当たった節は保ち、`refresh()` で値だけ読み直す |
| **一覧の `count` / `items`** | 同上 | 入れ物の節の部分木だけ（見えている行だけ。§1 のとおり） |
| **木の全体** | 証拠（要素ツリー）、`explore`、`check` のときだけ | 今の写し（幅優先、上限 3,000）。読む時間が長いので時限（下）の中で |

- **時限と「読めない」**: 1 回の読みに 5 秒の時限。超えたら「読めない」（ブロック中のアプリの最初の読みが 5.0 秒止まった）。記号は最後の値のまま `ui.blocked: true`（uia のふさがりと同じ意味）。窓の一覧が読めれば、ダイアログは見続ける。
- **キャッシュの古い値**: 測っていない。参照要素は `refresh()` で読み直し、A-1 で「値を変えた直後に古い値を返すか」を測る（下の §9.5）。古い値が出るなら、イベントの後の読みだけ `refresh()` を強制する。
- **周期の見込み**: 窓の一覧 3〜4 ms ＋参照要素（数十）の読み直し。100 ms に収まる見込み（A-1 で測る）。**画面の切り替わり直後の最初の読みは数百 ms かかりうる**ので、到達の判定は今までどおり上限つきの待ちで吸収する（判定の規則は変えない）。

### 9.2 ダイアログ・ANR・クラッシュの窓（Q-9）

| 場面 | S-17 の見え方 | 扱い |
|---|---|---|
| アプリの AlertDialog・Spinner の一覧 | `APPLICATION` の窓（題 `Confirm` / `Popup Window`）。**下のアプリの窓は一覧から消える** | ダイアログ（`dialogs:` の規則で名前、無ければ題）。下の窓は読めないので、画面と参照要素の値は最後の値のまま保つ（uia の隠れた主ウィンドウと同じ扱い）。「モーダルの下を押さない」は、下の要素が見つからないことで自然に守られる（押そうとすると、見つからない誤りでなく「ダイアログ `<ID>` が開いている」と出す） |
| 権限の確認 | `APPLICATION`、パッケージは権限のコントローラ、ボタンは木で見つかり押せた | 組み込みの名前 `system.permission`。ボタンは資源の id（`permission_allow_button` など）で `dialogs:` から押せる |
| ANR | `SYSTEM` の窓、**ルートが null（木もボタンも読めない）** | 組み込みの名前 `system.anr`（種類 `SYSTEM` ＋パッケージ `android` ＋ルートが読めない、で決める。題は見ない）。答えられるのは「閉じる」だけで、橋渡しでなく `am force-stop`。出た時刻は窓の一覧で見た時刻（イベントログの `am_anr` での確かめは §9.5） |
| クラッシュのダイアログ | `SYSTEM`、パッケージ `android`。**ダイアログの間はプロセスが生きている**（閉じると死ぬ）。出ないこともあった | 組み込みの名前 `system.crash`。`process.state` はダイアログの間 `running`、死んだら §9.4 の判定 |

- 題は言語で変わる（英語の環境で `S17 Sample isn't r…`）。**組み込みの名前は題で決めない**。記録には題の先頭だけ（今の決まり）。

### 9.3 押せない部品と祖先（Q-8）

RecyclerView の行の文字・Compose の行の文字は、自分では `ACTION_CLICK` を受けず、親（2 段・1 段上）が受けた。橋渡しは押せる祖先へ上がり、結果に `viaAncestor` を返す（S-17 の形）。製品: 3 段まで上り、`ActResult` とエージェントのログに `viaAncestor: n`（黙って替えない）。要素に `exact: true` を書けば上らずに誤り `element does not accept click`。

### 9.4 死に方の見分け

`adb logcat -b events`（と `-b crash`）を端末ごとに読み、PID で絞る。S-17 で 3/3 見分けた。

| イベント | `process.state` |
|---|---|
| `am_crash` ＋ `am_proc_died`（クラッシュのバッファに `FATAL EXCEPTION`） | `crashed` |
| `am_kill`（理由 `stop <パッケージ>`）で、StateScope が閉じた印あり | `closed` |
| `am_kill`（`stop`）で、印なし（ほかの誰かが止めた） | `exited` |
| `am_proc_died` だけ（メモリ不足の kill・外からの kill） | `crashed`（予期しない終わり。エージェントのログに理由 `died without crash record`） |

`pidof` の周期の見張りは補い（イベントログが切れたとき）。印は補いでよい（イベントだけで見分けられた）。

### 9.5 同時に使えないもの・まだ測っていないもの

- **`uiautomator dump` は橋渡しと同時に使えない**（橋渡しが動いている間は dump が即 `Killed`、橋渡しは影響なし）。→ §5 の「橋渡しが死んだときに dump を 1 回撮る」は、**橋渡しが止まっているときだけ**（今の記述のまま正しい）。事前診断は逆向き（ほかの UiAutomation の利用者がいて橋渡しが起動できない）を確かめ、起動の失敗の文で知らせる。
- **橋渡しとの通信**: 応答は 1 回の書き込み＋`TCP_NODELAY`（2 回に分けると Nagle と遅延 ACK で 5 → 48 ms に跳ねた）。
- **→ 測定済み（A-1 の 1、2026-12-19）: [spike-A-1-measure](../../prototype/review/spike-A-1-measure-2026-12-19.md)。結果で §9.1・§9.2・§9.4 を直す予定（Compose はキャッシュを捨てて読む、ANR ダイアログの木は読めて `aerr_close` / `aerr_wait` を押せる）。以下は測る前の記述。**
- **測っていない（A-1 の最初に、Gradle で作る見本アプリで。Q-10）**: Compose の `testTag`（`testTagsAsResourceId` の有無で id に出るか）、自作の RecyclerView（見えない行・スクロール）、キャッシュの古い値、ANR の出現時刻と `am_anr`、ANR の後の復帰、複数のエミュレータの並行、Release（難読化・資源の縮小で id が残るか）。**WebView は初版の外のまま**（§1）。
- **道具の注意**（配布の手順に書く）: 今の `sdkmanager` は非推奨でパッケージ名の区切りが `/`、JDK が別に要る、SDK・AVD で約 10 GB、SDK 35 は画面の端まで描く（見本アプリは余白が要る。座標を使わない方式 B には影響しない）。

### 9.5b A-1 の測定（手元の PC）を受けた変更（2026-12-19、1.63A）

結果: [spike-A-1-measure-2026-12-19.md](../../prototype/review/spike-A-1-measure-2026-12-19.md)。その末尾の反映案 6 点の扱い:

1. **キャッシュ**: Compose は捨てないと古い値（普通の読みで新しい値が見えたのは 1/20、300 ms 後の変化は 4 秒たっても見えない）。→ 橋渡しの `find` / `tree` / `act` は先に `clearCache()`（既定。費用は 1 部品 約 45 ms・木 約 43 ms で、§9.1 の読み直しの条件のときだけ読むので 100 ms の周期に収まる見込み）。応答の `fresh: false` は古い API レベルで捨てられなかったこと。
2. **ANR のダイアログ**: 木が読め（9/9）`aerr_close` / `aerr_wait` を押せた（S-17 の「読めない」は覆った）。→ `in: system.anr` の要素として押せる。組み込みの名前は種類 SYSTEM ＋パッケージ `android` ＋ `aerr_wait`（ANR）/ `aerr_close` など（クラッシュ）で決め、題は使わない。読めないときも ANR とみなす。
3. **死に方**: ダイアログの「閉じる」は `am_kill … user request after error` → `crashed`（理由 `closed from the error dialog (ANR)`）。
4. **主スレッドが止まったアプリ**: 窓の一覧（ルートを読まない）は 2 ms、木と `find` は約 5 秒止まる。→ 橋渡しは窓のルートを 300 ms の時限で読み、超えた窓を `blocked`。主ウィンドウが `blocked` なら要素を読まずに `ui.blocked`。
5. **一覧**: 木に出るのは見えている行だけ（行数に依らず約 70 要素）、全体の件数は `collectionInfo.rowCount`。→ `count` は `rows`。見えない行への移動（RecyclerView は行を指定、Compose はページ送り）は A-2 の `scrollTo`。
6. **Compose の `testTag`**: ルートに `testTagsAsResourceId = true` があるときだけ、接頭なしの id で出る。無いアプリは文字・`contentDescription` で探す（spec 03 §3.1.6 の要素に書いた）。枠組みの id の探し方は testTag を見つけないので、橋渡しは木をたどる。
- そのほか: 複数のエミュレータは並行して動いた（端末ごとに橋渡し、`adb forward tcp:0`、`adb -s`）。Release でも資源の id は残る（自作の View のクラス名は R8 で変わる: クラス名に頼らない）。

> **決定（2026-12-19、利用者、1.63A の 3 点）: すべておすすめどおり。** 橋渡しの署名の鍵は当面 PC ごと（別の鍵の橋渡しはエージェントが入れ直す）、固定の鍵は配布物に入れる段（A-3）で決める。Compose の値の新しさは `clearCache()` がある API レベルから保証し、古い版は `fresh: false` の注意つきで動かす（下限は手元で確かめる）。見えない行への移動 `scrollTo` は A-2 で入れる。

### 9.6 段の中身の見直し

- **A-1**: 起動・終了・**窓の一覧の周期・参照要素の絞った読み（`watch`）・イベントでの読み直し・時限と `ui.blocked`**・クリック（祖先、Q-8）・入力・画面の画像。最初に §9.5 の未測定の項目を見本アプリで確かめる。
- **A-2**: ダイアログ（組み込みの名前、Q-9）・`back`・logcat（events / crash バッファの死に方の判定を含む）・故障の注入。
- A-3・A-4 は変えない。
- **実施（2026-12-19、1.63B）**: 1.63A の手元確認（[結果](../../prototype/review/spike-1.63A-bridge-check-2026-12-19.md)）の 4 件を直した: 起動直後の Activity（`am start` の前に橋渡しへつなぐ・橋渡しの `dumpsys` の補い・`am start -W` の Activity）、入れ直しの後のつなぎ直し、シナリオの `do: { back: true }`、`clearCache()` の無い API で `find` の当たりを `refresh()`（応答の `how`）。Material のボタンの大文字化は `name:` の照合で大文字・小文字を区別しない [仮案-95]（spec 03 §3.1.6）。エミュレータでの再確認は手元の PC（plan.md の依頼）。
- **実施（2026-12-19、1.63A）**: 橋渡し `android/bridge/`（spec 03 §3.1.6 の約束、§9.5b の 1・2・4・5・6 を入れた）。エミュレータでの実行は手元の PC。
- **実施（2026-12-19、1.62A）**: A-1 のクラウドの部分（定義・Core の `Android/`・エージェントの部品、偽の adb と橋渡しの単体テスト）。橋渡しの約束は spec 03 §3.1.6。残り: 見本アプリでの確かめ（手元の PC）、橋渡しの APK、エミュレータでの実行。
