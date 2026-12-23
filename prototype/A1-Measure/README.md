# A-1 の 1: 未測定の項目の測定（Compose の testTag・見えない行・古い値・ANR・並行・Release）

結果は [spike-A-1-measure-2026-12-19.md](../review/spike-A-1-measure-2026-12-19.md)。S-17（[../S17-AndroidBridge/](../S17-AndroidBridge/)）の続きで、使い捨ての試作（製品のコードではない）。

| 場所 | 中身 |
|---|---|
| `sample/` | Gradle の見本アプリ（Kotlin・Compose・RecyclerView。AGP 9.5.3、Gradle 9.9.4）。画面: `ComposeActivity`（`--ez rid true/false`＝`testTagsAsResourceId`、`--ei n` 行数）、`RvActivity`（RecyclerView）、`StaleActivity`（すぐ／300 ms 後に変わる文字）、`AnrActivity`（主スレッドを 15 秒止める）、`DynActivity`（release の id・クラス名） |
| `bridge/` | S-17 の橋渡し（Java）に、`wins`（ルートを読まない窓の一覧）・`find`・`findid`・`hold`・`read3`・`wait_text`・`clear_cache`、読みの `nocache`、節の `acts`・`rows`・`row`、`act` の `scroll_back` / `scroll_row` を足したもの |
| `build_bridge.py` | 橋渡しを Gradle なしで作る（aapt2 ＋ javac ＋ d8 ＋ apksigner） |
| `a1lib.py` | adb の薄い包み・橋渡しのクライアント（`serial=` で端末を選ぶ） |
| `m1_ids_lists.py` | Compose の `testTag`、LazyColumn・RecyclerView の見えない行と移動 |
| `m2_stale.py`, `m2b_scroll_stale.py` | キャッシュの古い値（押した直後・遅れて変わる・スクロール後） |
| `m3_cost.py` | 読みの費用（キャッシュあり・なし、窓の一覧、木） |
| `m4_anr.py`, `m4b_anr_modes.py`, `m4c_blocked_read.py` | ANR の時刻・ダイアログの木・「Wait」「Close app」・ブロック中の読み |
| `m5_multi.py` | 2 台のエミュレータの並行 |
| `m6_release.py` | release（R8 ＋資源の縮小）の id・クラス名 |
| `m7_bridge_contract.py` | 1.63A の確かめ: StateScope の橋渡し（`android/bridge/`）の約束を Python で直に（hello / windows / find / act / back / ANR 中の blocked）。35 件 |
| `m8_refresh_floor.py` | `clearCache()` が無い API（33）で `refresh()` が代わりになるか |
| `m9_activity_race.py`, `m9b_activity_race.py` | 橋渡しとアプリの起動の順と `activity`（1.63A の確かめ。`m9b` は再現しなかった） |
| `m10_refresh_activity.py`, `m11_null_id_spec.py`, `run_loop.py` | 1.63B の再確認（[結果](../review/spike-1.63B-recheck-2026-12-20.md)）: Compose の値と起動直後の `activity` / エージェントの形の探し方（`"id": null`）を橋渡しに直接 / `statescope run` を N 回流して数える |
| `wc_analyze.py` | 1.63D の再確認（[結果](../review/spike-1.63D-recheck-2026-12-20.md)）: エージェントのログの `after a window change` の行を、実行ごとのイベントの時刻と突き合わせて操作ごとに数える（作業用フォルダで流す） |
| `statescope/` | 小さな定義（`adapter: android`、画面 2・ダイアログ 1・シナリオ `greet`）。`statescope run prototype/A1-Measure/statescope --scenario greet`（`secrets/agent.token` は `statescope token new` で作る） |
| `ScenarioActivity`（`sample/`） | 上の定義が流す画面（名前 → 挨拶 → 確認ダイアログ → 次の画面） |
| `env.sh` | Git Bash 用の環境（`A1_WORK` に作業用フォルダ: `sdk/`、`jdk/`、`gradle-dist/gradle-9.9.4/`、`avd/` を置く） |

## 手順（Git Bash）

```bash
export A1_WORK=/path/to/work       # SDK・JDK・Gradle・AVD を置く（リポジトリの外）
source env.sh
(cd sample && "$GRADLE" --no-daemon :app:assembleDebug :app:assembleRelease)   # compileSdk 37.2 が要る: sdkmanager "platforms/android-37.2"
python -X utf8 build_bridge.py                                                  # out/bridge.apk
# エミュレータ（窓なし）を起動し、adb install out/bridge.apk と sample/app/build/outputs/apk/debug/app-debug.apk
A1_SERIAL=emulator-5554 python -X utf8 m1_ids_lists.py debug
```

`out/`（測定の JSON・APK）は追跡しない。結果は文書に数だけ書く。
