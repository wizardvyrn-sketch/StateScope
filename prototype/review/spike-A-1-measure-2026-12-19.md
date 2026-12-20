# A-1 の 1: 未測定の項目の測定（Gradle の見本アプリ）— 2026-12-19

[検討 §9.5](../../docs/proposals/android-support-2026-12-19.md) の「測っていない」項目を、Gradle で作った Kotlin・Compose・RecyclerView の見本アプリと、S-17 の橋渡しを広げたもので測った。手元の Windows PC、エミュレータ（API 35・Google APIs・x86_64・WHPX・窓なし）。製品のコードは変えていない。試作は [prototype/A1-Measure/](../A1-Measure/)（README に手順）。個人・環境の情報（パス・端末名）は書かない。

## 結論（先に）

| 項目 | 結果 | 設計への影響 |
|---|---|---|
| Compose の `testTag` | `testTagsAsResourceId` を **ルートに付けたときだけ** 資源の id に出る（形は **パッケージ名なしのタグそのまま**、例 `btn_inc`）。付けなければ id は無い（`android:id/content` だけ）。debug・release とも同じ | 開発側に「ルートに `testTagsAsResourceId = true`」の 1 行を頼む。無い場合は文字・`contentDescription` で探す。id の形が View（`pkg:id/name`）と違うので、照合は「名前の部分」で比べる |
| 見えない行 | RecyclerView・LazyColumn とも、**木に出るのは見えている行＋少し（19〜24 行）だけ**。300 行・2,000 行・5,000 行でも木の要素数は約 70 のまま（読む時間は行数で増えない）。全体の件数は一覧の節の `collectionInfo.rowCount` で分かる | 一覧の `count` は `rowCount`、`items` は見えている行だけ（§1 のとおり） |
| 見えない行への移動 | RecyclerView は `ACTION_SCROLL_TO_POSITION`（行を指定）が**効く**。LazyColumn は**効かない**（`performed:false`）、前後への 1 ページ送り（`ACTION_SCROLL_FORWARD` / `BACKWARD`、約 24 行）だけ | Compose の遠い行は、ページ送りと再読みの繰り返し。上限つきの `scrollTo` として扱う |
| **キャッシュの古い値** | **Compose で実際に起きる。** 値が変わった直後の読みで新しい値が見えたのは、普通の読み 1/20（`refresh()` は 9/20）、キャッシュを捨ててから読むと 20/20。300 ms 後に変わる文字は、普通の読みでは **4 秒待っても古いまま（0/5）**、キャッシュを毎回捨てれば約 360 ms で見える。View は普通の読みでも 20/20（約 310 ms） | **読みの前に `UiAutomation.clearCache()`**（公開 API）。製品の橋渡しは「Compose かもしれない読みは毎回キャッシュを捨てる」を既定にする（費用は下） |
| スクロール後の木 | RecyclerView は 0.5 秒後には 0/10 で古い。LazyColumn は直後 9/10、0.5 秒後も 2/10 で古い（キャッシュを捨てた読みとの比較） | スクロールの後は、キャッシュを捨てた読みで確かめる |
| ANR の出現時刻 | 入力の注入から **5.02〜5.04 秒で `am_anr`**（9/9）。窓の一覧に ANR ダイアログが出るのは **5.56〜6.91 秒（中央値 約 6.1 秒）**、`am_anr` より 0.5〜1.9 秒遅い | ANR の検出は窓の一覧（種類 SYSTEM・パッケージ `android`・題が `… isn't responding`）。`am_anr` は確かめ用 |
| ANR ダイアログの中 | **木が読め（9/9）、`android:id/aerr_close`（「Close app」）と `android:id/aerr_wait`（「Wait」）を橋渡しで押せた。** 「Wait」→ 0.1〜0.2 秒でダイアログが消え、アプリが固まったままなら約 5 秒後に再び出る。「Close app」→ 0.02〜0.04 秒でプロセスが終わり、イベントログに `am_kill … user request after error`、ホームへ。何もしなければアプリが戻った時（約 14.6 秒）に自然に消える | **S-17 の「ルートが読めない」は覆る（9/9 で読めた）。** §9.2 の「答えられるのは閉じるだけで force-stop」は、`aerr_close` / `aerr_wait` を押せる、に直せる。S-17 で読めなかった理由は未確認（窓が出た直後に読んだ違いか） |
| ブロック中のアプリの読み | ANR ダイアログが出る前（約 0.5〜5 秒）は、窓の一覧 `wins`（ルートを読まない）は **2 ms**、木と `find` は **約 5.0 秒止まって**ルートなしで返る。以後は ANR ダイアログの窓が出て、アプリの窓は一覧から消える | 窓の一覧の周期の読みは**ルートを読まない版**にする。木の読みは別の作業スレッドで 5 秒の時限を持たせ、時限が来たら `ui.blocked`（橋渡しの接続は 5 秒止めない） |
| 複数のエミュレータ | **並行して動く。** 同じ AVD を `-read-only` で 2 つ（ポート 5554 / 5556）、端末側の橋渡しの待ち受けは同じ番号（7720）で、`adb forward tcp:0` の自動の番号でホスト側を分けた。読みは 1 台 4.7 / 5.2 ms、並行して 4.2 / 5.1 ms（最大 6.7 ms）。片方だけ操作すると他方の値は変わらない（v3 と v0）。片方が ANR 中でも他方の読みは中央値 4.3 ms（最大 14.3 ms）。2 台目の起動 31 秒 | 端末ごとに橋渡しを 1 つ、ホスト側の番号は自動。`adb -s <serial>` を必ず付ける |
| Release（難読化・資源の縮小） | **id は残る。** `pkg:id/name` 形式の View の id（コードから `R.id` で使うもの、レイアウト xml のもの、`getIdentifier` で名前だけで使うもの）は debug と同じ。Compose の `testTag` も同じ。**自分の View クラスの名前は R8 で変わる**（`dev.statescope.a1.MyCustomLabel` → `th0`、自分で `javaClass.name` を報告する View の場合のみ。組み込みの View は変わらない） | 照合は id・文字・種類（組み込みの `cls`）で行い、アプリ自身のクラス名に頼らない。`isShrinkResources` の厳密モードや「資源名の難読化」は試していない（既定のまま） |

## 環境と道具（初版の配布手順に書くこと）

- **Gradle**: 9.9.4、AGP 9.5.3（Kotlin を内蔵）、Compose のコンパイラのプラグイン 2.5.0、Compose BOM 2026.12.00、activity-compose 1.13.1、recyclerview 1.4.0。Gradle の取得はダウンロード → SHA-256 の照合のみ（ライセンス同意なし）。依存ライブラリは Google の Maven と Maven Central から。
- **compileSdk が高い**: 今の androidx は **compileSdk 37.1 以上**を要求する。`platforms/android-37.2` を sdkmanager で入れた（約 120 MB、**同じ `android-sdk-license` の範囲で、新しい同意は出なかった**）。`targetSdk` は 35 のまま（エミュレータの画像）。AGP 9 は `compileSdk { version = release(37) { minorApiLevel = 2 } }` の書き方。
- **ビルド**: 初回 約 2 分 15 秒（依存の取得を含む）、2 回目以降 約 1.5 分（debug と release の両方）。debug の APK 13 MB、release（R8 ＋資源の縮小）1.3 MB。Gradle の保存先・Android のユーザーフォルダは作業用フォルダに向けた（`GRADLE_USER_HOME`、`ANDROID_USER_HOME`）。
- **署名**: 別々の鍵で作った橋渡しは、前の版を入れたままだと `INSTALL_FAILED_UPDATE_INCOMPATIBLE`。いったん `adb uninstall` する（試作の話。製品は固定の鍵）。
- **`-read-only` の AVD**: 2 台目以降の起動が速い（31 秒）。データ領域は共有されず、インストール済みのアプリは起動時の状態に戻る。

## 測定の詳細

### Compose の `testTag`（見本: ComposeActivity）

| ルートの `testTagsAsResourceId` | 木の要素数 | id の数 | タグ 7 個が id で見つかる数 | `contentDescription` のみの部品 |
|---|---|---|---|---|
| なし | 41 | 1（`android:id/content`） | 0/7 | 見つかる（1） |
| あり | 42 | 31 | 7/7 | 見つかる（1） |

- あり → `btn_inc` をクリック: 見つかり、押せた（`viaAncestor` なし）。`row_0` 〜 `row_23` が id に並ぶ。
- debug と release で同じ（7/7、31 個）。

### 一覧（見えない行）

| | 木の中の行 | 木の要素数 | `rowCount` | 行を指定して移動 | 押せる | 押す |
|---|---|---|---|---|---|---|
| RecyclerView（300 / 5,000 行） | 19 行（Row 0〜18） | 約 70 | 300 / 5,000 | **効く**（Row 200 が現れ、押せた） | 行の文字は押せない、親が押せる（`viaAncestor: 1`） | `Clicked: 200` と反映 |
| LazyColumn（300 / 2,000 行） | 24 行（`row_0`〜`row_23`） | 約 70 | 300 | **効かない** | — | — |

LazyColumn の 1 ページ送り（`SCROLL_FORWARD`）で `row_23`〜`row_47`（25 行）へ。

### キャッシュの古い値（`m2_stale.py`、`m2b_scroll_stale.py`）

「ボタンを押す → すぐ読む」を 20 回。`held` は押す前に取った節をそのまま読んだもの（スナップショットなので当然古い）。

| | held | `refresh()` | 新しく探す（普通） | 新しく探す（`clearCache()` 後） |
|---|---|---|---|---|
| View（すぐ変わる） | 0/20 | 20/20 | 20/20 | 20/20 |
| Compose（すぐ変わる） | 0/20 | 9/20 | **1/20** | 20/20 |

300 ms 後に変わる文字の、新しい値が見えるまでの時間（各 5 回）:

| | 普通に探す | 毎回 `clearCache()` | `refresh()` |
|---|---|---|---|
| View | 304〜320 ms | 303〜323 ms | 316〜321 ms |
| Compose | **見えない（4 秒で 0/5）** | 357〜379 ms | 313〜331 ms |

### 読みの費用（`m3_cost.py`、15 回の中央値、橋渡しとの往復）

| 読み | Compose | View（RecyclerView） |
|---|---|---|
| 窓の一覧（ルートを読まない） | 1.4〜1.9 ms | 1.5〜1.8 ms |
| 1 つの id を探す（普通・キャッシュあり） | 3.8〜4.5 ms | 4.4〜4.5 ms |
| 1 つの id を探す（キャッシュを捨てて） | 44〜47 ms | 14〜18 ms |
| 木の全体（キャッシュを捨てて、約 70 要素） | 43〜44 ms | 46〜48 ms |
| `findAccessibilityNodeInfosByViewId`（枠組みの探し方） | Compose の `testTag` は **見つからない（0）** | 7〜8 ms（見つかる） |

- 木の要素数も行数に依らない（Compose 100 行・2,000 行、RecyclerView 300 行・5,000 行で、いずれも 70〜72）。
- 古い値を避けるために毎回キャッシュを捨てても、1 つの部品の読みは Compose で約 45 ms。100 ms の周期に収まるが、参照要素が数十あると超える → 一度に木を読む（約 43 ms）か、イベントのあとだけ捨てて読む。
- 枠組みの `findAccessibilityNodeInfosByViewId` は Compose の `testTag` を見つけない。自分で木をたどる探し方（`find`）を使う。

### ANR（`m4_anr.py`、`m4b_anr_modes.py`、`m4c_blocked_read.py`）

主スレッドを 15 秒止める画面で、止まったあとに 1 つキーイベントを注入（処理されない）。時刻は注入からの秒。端末とホストの時計の差は 約 30 ms の精度で補正。

| | 自然 | 「Wait」を押す | 「Close app」を押す |
|---|---|---|---|
| 回数 | 2 + 3 | 2 | 2 |
| `am_anr` | 5.02〜5.03 | 5.02〜5.03 | 5.02 |
| ダイアログが窓の一覧に出る | 5.56〜6.91 | 6.19〜6.49 | 6.12〜6.18 |
| 押してから | — | ダイアログが消えるまで 0.1〜0.23 秒、約 5 秒後に再び（フォーカスの記録）、アプリが戻る約 14.6 秒で消える | プロセスの死まで 0.02〜0.04 秒（`am_kill … user request after error` ＋ `am_proc_died`）、窓の一覧はホームに |
| ダイアログの消え方（何もしない） | アプリが戻った 14.60〜14.64 秒に消える（状態 `recovered`） | — | — |

- ダイアログの木（9/9 で読めた）: `alertTitle`（`<アプリ名> isn't responding`）、`aerr_close`（Button「Close app」）、`aerr_wait`（Button「Wait」）。窓は種類 3（SYSTEM）、パッケージ `android`。窓の一覧の読み（`wins`）の中央値 1.8〜1.9 ms、最大 13 ms（1,400 回前後、ANR の間も止まらない）。
- ダイアログが出る前（キー注入の 0.5 秒後）にアプリの窓の木・`find` を読むと、**どちらも約 5.0 秒止まり**、アプリの窓はルートなしで返る（3/3）。そのときの `refresh()` は失敗（`false`）、新しく探す読みは見つからない。
- **S-17 との違い**: S-17 は「ANR の窓はルートが null で、木もボタンも読めない」だった。A-1 では 9/9 で読めた。S-17 は窓が出た直後の読みで、アプリの窓の読みの 5 秒の時限に重なった可能性があるが、未確認。

### 複数のエミュレータ（`m5_multi.py`）

上の表のとおり。端末側の待ち受け番号は同じ（7720）で、ホスト側の `adb forward tcp:0` が別の番号（約 65,3xx）を返した。イベントの混線なし（それぞれのパッケージ集合に相手の端末のイベントはない）。

### Release（`m6_release.py`、`m1_ids_lists.py release`）

| | debug | release |
|---|---|---|
| View の id（`R.id` を直接使う） | `pkg:id/dyn_static` | 同じ |
| `getIdentifier` だけで使う id | `pkg:id/dyn_by_name`、値 2131034172 | 同じ（縮小で消えない） |
| レイアウト xml の id | `pkg:id/xml_btn`、`xml_label` | 同じ、押せる |
| 自作の View（`javaClass.name` を報告） | `dev.statescope.a1.MyCustomLabel` | `th0`（R8 の名前） |
| Compose の `testTag`（ルートにあり） | 7/7、id 31 個 | 7/7、id 31 個 |
| 一覧の `rowCount`、行の移動、押す | 同じ | 同じ |

`aapt2 dump resources` で release の資源名が残っていることを確認（`id/dyn_by_name` など）。

## 試していないこと・残る穴

- 資源名の難読化（`resources.arsc` の名前を縮める設定）、`shrinkMode=strict`、`proguard-rules.pro` に何かを足した場合。
- Compose の `testTag` を **ルートでなく部分木だけ**に付けた場合、`Modifier.semantics(mergeDescendants)` で子を統合した場合。
- WebView、複数のウィンドウ（Compose の `Dialog`・`DropdownMenu`）、`AndroidView` の入れ子。
- ANR の「Wait」を押した後の 2 回目のダイアログの木（フォーカスの記録で出現を推定しただけ）。バックグラウンドの ANR（入力ではなく broadcast / service の ANR）は、ダイアログが別の経路。
- 実機（メーカーごとに ANR ダイアログの id・題が違う）。Google APIs のエミュレータ 1 種類だけ。
- キャッシュを毎回捨てる設計の、長い一覧・複雑な画面での負荷（見本は約 70 要素）。

## 設計への反映（案）

1. §9.1: 橋渡しの読みに `clearCache()` の指定（`nocache`）を持たせ、Compose の可能性がある窓・イベントのあとは毎回捨てる。費用を §9.1 の周期の見込みに書き直す（キャッシュなし 1 部品 約 45 ms、木 約 43 ms）。
2. §9.2: 「ANR は閉じる（force-stop）だけ」を、`aerr_close` / `aerr_wait` を押せる、に直す。ただし組み込みの名前 `system.anr` は種類 ＋ パッケージ `android` ＋ `aerr_close` の id で決め、題には頼らない（言語・メーカーで変わる）。
3. §9.4: 死に方に「ANR のダイアログで閉じた」を足す（`am_anr` → `am_kill … user request after error`）。
4. §9.5: 「測っていない」を、上の「試していないこと」へ置き換える。
5. 一覧: `rowCount` を `count` に使い、Compose の遠い行はページ送りの繰り返し、RecyclerView は行を指定して移動、を `ActResult` に書く。
6. Compose の `testTagsAsResourceId`: 付いていないアプリでは id が無い。`contentDescription`・文字で探す案内を `GUIDE` に入れる。
