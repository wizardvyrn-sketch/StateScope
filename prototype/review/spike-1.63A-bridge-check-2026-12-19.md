# 1.63A の確かめ: StateScope の Android 橋渡しをエミュレータで流した — 2026-12-19

[1.63A](../../docs/plan.md)（橋渡し `android/bridge/`、クラウドで作成・エミュレータで未実行だった）を、手元の Windows PC のエミュレータで流した。製品のコードは変えていない（診断のために橋渡しにログを足して作ったものは元に戻した）。試作は [prototype/A1-Measure/](../A1-Measure/)（`m7_bridge_contract.py` ほか、定義 `statescope/`）。個人・環境の情報（パス・端末名）は書かない。数と ID だけ。

## 結論（先に）

| 項目 | 結果 |
|---|---|
| 橋渡し APK を作る | `python -X utf8 android/bridge/build.py` で **作れた**（24.4 KB、約 1 秒、警告なし） |
| 橋渡しの約束を Python で直に叩く（`hello` / `windows` / `find` / `act` / `back` / ANR 中の `blocked`） | **API 35: 35 件すべて合格。API 33: 35 件中 33 件合格**（外れた 2 件は「古い API では起きる」と書いてあった `fresh: false` と、そのときの Compose の古い値） |
| 見本アプリの小さな定義でシナリオを 1 本 | **合格（API 35 は 14 回中 13 回、API 33 は 25 回中 15 回）。** 落ちたときの原因は **`activity` がわからないこと**（下の「見つけた不具合」1）。橋渡しの読み書きは正しい |
| `clearCache()` の下限 | **API 34**（枠組みの API 一覧の `since="34"`）。API 33 で動かすと橋渡しは `fresh: false` を返し、Compose の値は**古いまま**（直後 0/40、0.4 秒後も 39/40 が古い）。**`refresh()` が代わりになる**（API 33 で 直後 8/20、約 310 ms で 5/5 現れる） |

## 約束ごとの成否と時間（API 35 / API 33、橋渡しとの往復、ms）

| 約束 | 結果 | `windows`（30 回） | `find`（3 つの探し方、キャッシュを捨てて、30 回） | `find`（1 つ、キャッシュを使う） | `act`（2 回） |
|---|---|---|---|---|---|
| API 35 | 35/35 合格 | 中央値 4.9、最大 19.8 | 中央値 17.0、最大 37.8 | 中央値 4.5、最大 5.1 | 中央値 20.1、最大 21.2 |
| API 33 | 33/35 合格 | 中央値 6.7、最大 19.3 | 中央値 6.5、最大 17.4（`fresh: false`: 捨てていない） | 中央値 4.8、最大 15.7 | 中央値 10.8、最大 13.7 |

- **`hello`**: 誤った合言葉は `{"ok":false,"error":"bad token"}` を返して接続を切る。正しい合言葉は `{"ok":true,"protocol":1}`。`hello` の前の `windows` は誤り（`ok:false`）。
- **`windows`**: `display`（1080×2400）・`seq`・前面の `activity`・窓ごとの `id`/`type`/`layer`/`active`/`focused`/`pkg`/`b`。主ウィンドウに木は付かず、ダイアログ（題 `Confirm`）と SYSTEM の窓にだけ木が付く。
- **`find`**: id・名前（Material のボタンは文字が大文字で報告される: `GREET`）で当たる。`ref`/`id`（完全な資源 id）/`cls`/`st`/`win`/`anc`/`rows` がある。一覧の `rows` は全体の行数（300）、木に出る行は 19。ダイアログが出ている間、下の主ウィンドウは読めない（0 件）。
- **`act`**: `set_text`・`click`・ダイアログの OK。`max_up: 0` で行の文字を押すと `performed: false`、`max_up: 3` で `via_ancestor: 1` で押せる。古い `ref` は `element changed before the action (stale reference)`。
- **`back`**: ダイアログを閉じる（`performed: true`、キャンセルの処理が走る）。
- **ブロック中**: 主ウィンドウは `blocked: true`、`windows` は約 306 ms（300 ms の時限）で返る（8/8）。`find` は `blocked: true`・ヒット 0 で 307〜324 ms。ANR のダイアログは SYSTEM の窓（`pkg` が `android`）で木が付き、`aerr_close` / `aerr_wait` が見つかり「Close app」が押せた（API 35 で 5 回中 4 回。1 回は 12 秒の間に窓が出なかった）。
- **接続は 1 つずつ**: 橋渡しは 1 つの接続が開いている間、次の接続を受けない（2 つ目は待たされて時間切れ）。エージェントは 1 台に 1 接続なので差し支えないが、診断のツールを同時に繋げない。

## シナリオ（`statescope run`、見本アプリの定義 `statescope/`）

流れ: 名前を入れる → 「Greet」→ 値 `Hello, Alice` → 「Confirm」→ ダイアログ `ConfirmDialog` → OK → `confirmed` → 「Next」→ 2 つ目の画面 `List`。状態 5、転移 4、端末 1。`statescope validate` は通る。

| | 回数 | 判定 | 時間 |
|---|---|---|---|
| API 35 | 14 回中 13 回合格 | 合格 `coverage: states 5/5, transitions 4` | 4.3〜5.5 秒 |
| API 33 | 25 回中 15 回合格 | 同上 | 4.3〜5.3 秒 |
| わざと期待を誤らせた定義（`Hello, Bob`） | 1 回 | **不合格になり、文が出る**（守りが効く確認）: `[unreached] phone did not reach Greeted within 3s (was Greeted); after click btn_greet (step 2); closest at +2.8s on screen Form: txt_greeting.text was "Hello, Alice" (expected = Hello, Bob)` | 6.6 秒 |

エージェントの 1 操作の時間（記録の `action` の `ms`、API 35、5 操作）: 42〜111 ms（探す 18〜85 ms、呼ぶ 11〜40 ms）。

## 見つけた不具合・気づき

1. **画面が決まらないことがある（落ちた原因）。** 出た文: `[unreached] phone did not reach Start within 15s (was undefined); screen Form never appeared (seen: none)`、`[undefined] phone: undefined state for 5.3s (screen=-, dialog=-)`。値（`txt_greeting.text` など）は読めているのに `screen` が付かない。**診断のログを足した橋渡しで確かめた**: 落ちた実行では状態変化のイベントが **0 件**、`windows` の `activity` は 132 回すべて空。**原因**: 橋渡しは前面の Activity を、`TYPE_WINDOW_STATE_CHANGED` のイベントを聞いて覚える。エージェントは対象アプリを起動したあとで橋渡しをつなぐので、**橋渡しが聞き始める前にアプリの Activity が出てしまう**と、あとから画面が変わるまで `activity` が空のまま（`screen` が決まらない）。再現: エージェントの流れでは API 35 で 1/10、API 33 で 4/10。橋渡しだけを先に動かしてアプリを起動する順（`m9`）では 16/16 で取れ、再現しない。**直し方の案**: 橋渡しが起動したとき、前面の Activity を他の方法で求める（`dumpsys activity` の top / `am start -W` の結果の `component`（記録の `launch` にある）をエージェントが `windows` の `activity` の代わりに使う）、または定義の画面の規則で `title`（窓の題 `A1 Measure`）も使えるようにする。
2. **橋渡しの入れ直しで 1 回失敗する。** 別の鍵・古い版の橋渡しが入っているとき、`launch failed on phone: bridge version mismatch (reinstalled; retry)` で**その実行が中止**になる（`retry` と書いてあるが自動では再試行しない）。2 回目は通る。
3. **API 33（`clearCache()` が無い）では Compose の値が古いまま。** 橋渡しは `fresh: false` を返しログに警告を出す（動作どおり）が、`find` の値は押した直後 0/40、0.4 秒後も 39/40 が古い。`refresh()` は効く（上の表）ので、`clearCache()` が無いときは `find` の当たりの節に `refresh()` をかけるのが代わりになる案。
4. **API 35 でも、押した直後の値は Compose で 25〜35/40 だけ現れる**（キャッシュを捨てても。残りは約 50 ms 後に現れる、15/15）。Compose の意味の木の更新が少し遅れるため。`reach` の `within:` で待つ分には問題ない（シナリオは通る）が、押した直後の 1 回きりの読みで比べると誤る。
5. **シナリオで `back` が書けない。** 03 §3.1.6 は操作に `back` を挙げ、`AndroidSession` にもあるが、シナリオの `do:` に `back` の書き方が**無い**（`ScenarioDef` の操作は click / type / select / … / goto / reload / probe）。見本のダイアログは OK を押して答えた。`back` は直接の呼びだし（`m7`）では効く。
6. **Material のボタンの文字は大文字で読める**（`Greet` と書いても `GREET`）。名前で探す定義は大文字で書く。
7. 診断で足したもの（元に戻した）以外に、製品の橋渡しの動きで気になる点は無かった（`blocked` の 300 ms の時限、ダイアログの木の付け方、`via_ancestor`、古い `ref` の拒否は期待どおり）。

## 入れたもの・起動したもの

- **入れたもの（リポジトリの外、作業用フォルダ）**: システムイメージ `system-images/android-33/google_apis/x86_64`（ダウンロード 1.6 GB、展開 8.2 GB。新しいライセンス同意は出ず、前に承諾した `android-sdk-license` の範囲）、AVD `s33`（Pixel 6 型）。作業用フォルダは約 22 GB。
- **作ったもの**: StateScope のホスト（`statescope`）とエージェントを `dotnet build -c Release` で作った（リポジトリの `bin/`、追跡しない）。橋渡しの APK は `android/bridge/out/`（追跡しない）。エージェントの合言葉は `prototype/A1-Measure/statescope/secrets/`（追跡しない）。
- **起動したもの**: エミュレータ 2 台（API 35・API 33、窓なし）、adb、エージェント（127.0.0.1:7700）、橋渡し。終了後にすべて止めた（残りなし）。Windows の設定は変えていない。

## 試していないこと

- API 30〜32（下限は API の一覧で 34、実機での確認は API 33 と 35 のみ）。実機。複数のエミュレータをエージェントから同時に。release の見本をエージェントから。`goto`・`select`（Spinner）。Linux のエージェント。
- 上の 1 の直し方の案（試していない。原因の確認まで）。
