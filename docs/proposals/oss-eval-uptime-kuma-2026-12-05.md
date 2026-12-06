# OSS の題材による評価（2）— Uptime Kuma（2026-12-05、1.8B）

1.3A の Gitea（Web、利用者 2 人）に続く 2 つ目の OSS の題材。Gitea では故障の注入が効かず「仕込んだバグを見つけられるか」を測れなかったので、今回は**ソースを直接書き換えてバグを仕込める**ものを選んだ（JavaScript のサーバー。利用者が候補 2 つから選んだ）。見たのは、(1) 機能が実在の OSS で動くか、(2) 検出の精度（仕込んだバグの検出と、バグなしでの誤検出）、(3) 定義を書くときに StateScope の設定の機能が足りるか。

本体・データ・定義・記録・バグの差分は Git の対象外（`oss-samples/uptime-kuma/`、`.gitignore`）で、公開しない。

## 1. 題材と構成

- **Uptime Kuma 2.5.13**（MIT、Node.js）。サービスの死活を監視し、結果を socket.io で開いているすべての画面に押し出す。公開のステータスページを持つ。127.0.0.1:3301 だけで待ち受け、SQLite。
- 端末 6 つ（エージェント 1 台、同じ PC）:

| 端末 | アダプタ | 中身 |
|---|---|---|
| `kuma` | log | Uptime Kuma のサーバー。`UPTIME_KUMA_LOG_FORMAT=json` で JSON の行を出させ、`cmd /c … >>` でファイルに書く。`faults: [restart]` |
| `target` | log | 監視される架空のサービス（このサンプルのために書いた 60 行の Node のサーバー）。`/health` が 200 / 503。状態が変わると `web-shop state down` をログに出す（出来事 `down` / `up`） |
| `targetui` | web | その操作の画面（止める・戻す） |
| `ops1` / `ops2` | web | 運用者 2 人のダッシュボード（同じ管理者で別々にログイン、ヘッドレスの Edge） |
| `status` | web | 公開のステータスページ（ログイン不要、5 秒ごとに読み直す） |

- 初期データ: `tools/init.js` が Uptime Kuma の socket.io の API で、管理者（架空の試験用パスワード）、監視 2 件（`web-shop` = target の `/health`、`billing-api` = いつも正常。間隔 2 秒）、ステータスページ `main` を作り、`seed/` に写す。リセットは `seed/` → `data/` の写し（system.yaml の `reset-data`）。
- モデル: ダッシュボード・詳細・追加の画面の状態 10 個 × 2 人、ステータスページ 4、操作の画面 2。端末間の制約 7（サービスの停止・復帰が 6 秒以内に両方のダッシュボードに出る、15 秒以内にステータスページに出る、ops1 で開いた監視が 3 秒以内に ops2 の一覧にもある）、一致の規則 3（2 人の web-shop の異常・一時停止、ステータスページと ops1 の異常）。サーバーのエラーのログは禁止状態。
- シナリオ 4 本: `outage`（止めて戻す）、`pause-resume`（ops1 が一時停止・再開し、その後の停止を検出するか）、`add-monitor`（括弧を含む名前の監視を追加）、`restart-pause`（一時停止の後にサーバーを起動し直す。故障の注入 `restart`）。

### 仕込んだバグ（`KUMA_BUGS` で切り替え。サーバー側に計 44 行）

| バグ | 中身 | 狙うシナリオ |
|---|---|---|
| heartbeat-one-client | 心拍を、利用者の最後につないだ画面にだけ送る | outage |
| slow-heartbeat | 画面への心拍が 8 秒遅れる | outage |
| status-cache-stale | 状態が変わってもステータスページの API のキャッシュを消さない（5 分） | outage |
| pause-no-sync | 一時停止を、操作した画面にだけ知らせる | pause-resume |
| resume-no-restart | 再開の印だけ付けて、監視を動かし直さない | pause-resume |
| add-name-crash | 監視の名前の検査が括弧で TypeError | add-monitor |
| restart-loses-pause | 起動のときに、一時停止中の監視も動かし始める | restart-pause |

## 2. 検出の精度

`oss-samples/uptime-kuma/eval.ps1`（`sample/eval.ps1` の写し）。1 PC、エージェント 1 台、ヘッドレスの Edge。スクリーンセーバーが動いていた（エージェントの警告: UI の操作が 1 回 2 秒ほど遅くなる）。各セルはシナリオの結果と指摘の種類。

| バグ | 全体 | add-monitor | outage | pause-resume | restart-pause |
|---|---|---|---|---|---|
| なし（基準） | pass | pass | pass | pass | pass |
| heartbeat-one-client | fail | fail (unreached) | fail (constraint, unreached) | fail (agreement, constraint, unreached) | pass |
| slow-heartbeat | fail | pass | fail (constraint) | fail (constraint) | pass |
| status-cache-stale | fail | pass | fail (agreement, constraint, unreached) | fail (agreement, constraint, unreached) | pass |
| pause-no-sync | fail | pass | pass | fail (agreement, unreached) | fail (agreement, unreached) |
| resume-no-restart | fail | pass | pass | fail (constraint, unreached) | pass |
| add-name-crash | fail | fail (forbidden, unreached) | pass | pass | pass |
| restart-loses-pause | fail | pass | pass | pass | fail (unreached) |

- **検出: 7 種すべて**（どのバグも、狙ったシナリオで不合格）。**基準の誤検出: 0**（基準は評価の中の 1 回と、続けての 3 回（実行 20261205-204658 〜 -204939）の計 4 回 × 4 シナリオ = 16 件すべて合格）。
- 指摘は原因に近い形で出た。例: slow-heartbeat は到達（15 秒の待ち）では合格のまま、端末間の制約（6 秒）だけが落とした。status-cache-stale は「ステータスページと運用者の画面の異常が 30.7 秒食い違った」（一致の規則）。heartbeat-one-client は「ops1 は false、ops2 は true が 13.5 秒」。add-name-crash はサーバーのログ `[error] Error adding Monitor: …`（禁止状態）と、画面が追加の画面に残ったこと（到達）の両方。
- 狙ったシナリオ以外の不合格（heartbeat-one-client の add-monitor など）は、そのシナリオも心拍の表示を通るためで、誤検出ではない。
- restart-loses-pause はシナリオの期待（起動し直した後も一時停止）でしか見ていない。モデルの規則（「起動し直しの前後で一時停止の監視が変わらない」）は今の書き方では書けない（§4 G-3）。
- **定義の誤りによる誤検出**（直す前、基準で出たもの）: 3 件。いずれも定義・StateScope の側の問題で、題材のバグではない。(a) 監視の異常の知らせにもエラーの toast が使われるのを禁止状態にした（定義の誤り）、(b) `contains` の値が来なかった（StateScope の不具合、§5）、(c) サーバーの起動し直しでページが読み直されるときの 0.2 秒の空の値を `changes` が拾った（§4 G-4）。(c) は定義を直した後、記録の判定し直し（`rejudge`）で合格に変わることを確かめた。

## 3. 機能: 動いたもの

| 機能 | 結果 |
|---|---|
| Web のアダプタ（Vue 3 の SPA、socket.io） | ログイン、一覧・詳細・追加の画面、HTML の確認ダイアログ（modal）を操作できた。CSS の `:has()` と色の class（`.badge.bg-danger`）で、画面の言葉（ブラウザーの言語で日本語・英語が変わる）に頼らずに状態を読めた |
| 画面の判定 | URL と要素の有無（ログインの画面は URL が `/dashboard` のまま）で区別できた |
| ログのアダプタ（JSON） | Uptime Kuma の JSON のログ（`level` は `info` / `warn` / `error` の小文字）をそのまま読めた。重さの禁止状態でバグ add-name-crash を検出 |
| 出来事（1.5A） | 架空のサービスのログの行を出来事 `down` / `up`（値 `svc`）にし、端末間の制約のきっかけにした |
| 端末間の制約・一致の規則（1.5A / 1.6A） | 2 人の画面とステータスページの食い違いを時間付きで検出した |
| 故障の注入 `restart`（1.8A） | Uptime Kuma のサーバーを起動し直し、ブラウザーの画面が自動でつなぎ直す流れを試験にできた |
| 途中の判定（1.7A） | 実行中に `! +11.7s [constraint] …` と出た |
| 網羅（1.8A） | `coverage: states …, constraints triggered …; not visited: …` が出た |
| 今の画面での確認 `check --launch`（1.4A） | サーバー・対象・ステータスページ・ops1 を起動して、要素ごとの当たり数と状態ごとの外れた条件が出た（ステータスページは Partial、ops1 はログインの画面）。ログインの後の画面は、そこまで進める手段が無いので確かめられない（機能案 P-6） |
| 判定し直し `rejudge` | 定義を直した後、過去の記録を判定し直して差分（fail → pass）が出た |
| `validate` | 参照・形の誤りを実行の前に見つけた（ただし一部のメッセージは分かりにくい、§4 G-6 / G-9） |

かかった手間: 定義 338 行（system 1、screens 4、model 4、シナリオ 4 ファイル）＋ 初期データのスクリプト 75 行 ＋ 架空のサービス 60 行。画面の要素はブラウザーの開発者ツール相当（ページの DOM を JavaScript で調べた）とソース（Vue の `data-testid`）から決めた。`statescope explore`（要素ツリーの保存）は、ログインの後の画面まで進める手段が無いので使わなかった（1.4A の分析と同じ、機能案 P-6）。定義を書いてから基準が合格するまで、実行 5 回。

## 4. 設定の機能: 定義を書くときに分かったこと

足りなかったもの・つまずいたもの。G-1〜G-4 は判定の精度に効く。**G-13 は 1.25A で入れた**（Web の属性 `covered` と、操作の失敗の理由に覆うものの名前と文字。覆うものは自動で閉じない。サンプルのモデルを `btnYes.covered` に書き換え、知らせを積むシナリオ `covered` で、覆われた → 閉じる → 押せる を確かめた）。**G-4 と G-6 は 1.8C で直した**（§6）。**G-3 は 1.9A で入れた**（§7）。**G-12 は 1.20A で入れた**（操作・ステップの `hold`。サンプルの探索を `quiet: 1s` に戻し、止める・戻す操作に `hold: 3s` を書いた。止めてから戻すまでの間が 1.1 秒 → 4.1 秒以上になり、合格）。**G-1 は 1.19A で入れた**（Web の要素の `all: true`。サンプルに `downNames`（赤い札の行の名前）を足し、outage で `[web-shop]` → `[]` と読めた。UIA は 1.26A で入れた（`id` / `name` に当たるすべての子孫、`path` で入れ物に絞る））。**G-8 は 1.18A で入れた**（`last: true`、負の添字。サンプルにデータ源 `pubapi` を足し、監視ごとの最新の状態が outage の間 1 → 0 → 1 と変わるのを確かめた）。**G-10 は 1.17A で入れた**（禁止状態の `in: [状態]`）。**G-11 は 1.16A で入れた**（`${secret:名前}`。サンプルのシナリオのパスワードを secrets/kuma-admin に移し、add-monitor / outage が合格、記録に値が残らないことを確かめた）。**G-9 は 1.15A で入れた**（期待値にリスト `[a, b]` = 項目と順序の完全一致）。**G-2 は 1.14A で入れた**（system.yaml の `like: <端末>`）。**G-7 は 1.13A で入れた**（`log: { stdout: true }`。サンプルの system.yaml を書き換え、add-monitor / outage / pause-resume / restart-pause が合格）。**G-5 は 1.11A で入れた**（シナリオの終わりに期限の残る制約を上限付きで待ち、それでも決まらなければ要確認 `constraint-open`。spec 05 §5.3、06 §6.1）。ほかは案で、仕様は変えていない。

| ID | 分かったこと | 今回の回避 | 案 |
|---|---|---|---|
| G-1 | Web の `items` は「最初に当たった要素の子」の文字。実在の SPA の一覧は行が入れ子（札・名前・心拍の図）で、子の文字は `100%billing-api` のように混ざる。**条件で絞った一覧**（赤い札の行の名前）は作れない | 監視ごとの要素（`a.item[href="/dashboard/1"] .badge.bg-danger` の有無）と、一覧全体の文字への `contains` | 要素の `all: true`（当たったすべての要素の文字の一覧）。UIA にも同じ考え方 |
| G-2 | 同じ種類の端末（運用者 2 人）の画面・モデルを共有できない（Gitea でも同じ） | ops1 の定義を ops2 に写した | 画面・モデルのファイルに `terminals: [ops1, ops2]`、または `like: ops1` |
| G-3 | 制約の相手は「状態」（画面に依る）か、きっかけの値との比べ方だけ。**定数と比べる条件**（「ops1 の shopDown.exists が true」）が書けない。相手が別の画面を開いていると誤検出になる | シナリオで、止める前にダッシュボードへ戻る | `then.expect: { shopDown.exists: true }`（画面に依らない条件）。自動の探索（1.8A）を使うには必須（どの画面にいるかが決まらないため。この題材では探索を試していない） |
| G-4 | `changes` のきっかけが `transientSettle` で均されない（`adds` / `removes` は均される）。ページの読み直しの 0.2 秒の空の値で発火して誤検出 | `changes` をやめ、一致の規則にした | `changes` も `transientSettle` 以上続いた値どうしで比べる |
| G-5 | 期限がシナリオの終わりより後の制約は「the scenario ended before the deadline」で違反になる。遅い相手（ステータスページ 15 秒）を待たずに終わるシナリオで出た | シナリオの終わりにステータスページの到達を足した | シナリオの終わりに期限の残る制約を待つ（上限付き）か、要確認にする |
| G-6 | `${env:…}` / `${defs}` は YAML を読む前に置き換わるので、二重引用符の中の Windows のパスの `\` がエスケープと読まれ、`found unknown escape character` で読めない | 単一引用符にした | 読んだ後の文字列で置き換える。少なくともメッセージに理由を出す |
| G-7 | ログのアダプタはファイルを読むだけ。標準出力にログを出すアプリ（Node、コンテナ向けの多く）は `cmd /c … >> file` で包む必要がある | `cmd /c` で包んだ（強制終了はプロセスの木ごとなので動いた） | `log: { stdout: true }`（起動したプロセスの標準出力を読む） |
| G-8 | データ源（http）の取り出しに「最後の項目」が無い。Uptime Kuma の公開 API は監視ごとの心拍の配列（古い順）で、最新の状態を取り出せない | データ源は使わなかった | `last: true` / 添字 |
| G-9 | 期待値にリスト（`[web-shop]`）は書けず、`Expected 'MappingStart', got 'SequenceStart'` という読み手に分かりにくいメッセージ | `{ contains: web-shop }` | リストの完全一致を書けるようにするか、メッセージで書き方を示す |
| G-10 | 禁止状態は端末全体に効く。エラーの toast は監視の異常の知らせ（正常の動き）にも使われるので禁止にできない | サーバーのエラーのログで代用 | 状態ごとの禁止（「追加の画面でエラーの toast」） |
| G-11 | ログインのパスワードをシナリオに平文で書くしかない（今回は架空の試験用の値） | — | `${secret:名前}`（`secrets/` のファイルから） |

ほかに気づいたこと:
- 評価のスクリプト（PowerShell 5.1）の画面の出力で、日本語の制約名が文字化けした（`statescope.exe` の UTF-8 の出力を cp932 で読むため）。保存した `eval-*.md`・`report.html` は正しい。`sample/eval.ps1` も同じ作り。
- ダッシュボードの集計の要素（`.shadow-box.big-padding … .num`）が詳細の画面の応答時間の数字にも当たっていた。状態は画面ごとに決めているので判定には効かないが、記録の値が紛らわしい。画面ごとに要素を分ける書き方（`screen:` 付きの要素）があるとよい。

## 5. 見つけた StateScope の不具合（直した）

- **制約の `data.contains` の参照先をエージェントに読ませていなかった**（1.5A から）。`DefinitionSet.WatchKeys` が `value / in / notIn / equalTo` だけを集めていた。`contains` の相手の値がほかのどこにも書かれていないと、値が一度も記録に来ず、条件が満たされないまま違反になる。テスト `Constraint_data_contains_target_is_sent_to_the_agent` を足した（1.8B）。

## 6. 1.8C で直したもの（G-4、G-6）

- G-4: `changes` は、落ち着いた空でない値どうしで比べる。`transientSettle` より短い間に動いたまま別の値に置き換わった値は数えない（[仮案-45] を広げた）。この記録に元の `changes` の制約を戻して判定し直すと、起動し直しの誤検出が消え（restart-pause: fail → pass）、バグ pause-no-sync は同じ制約で検出したままだった。
- G-6: `${env:…}` / `${defs}` は YAML を読んだ後の値で置き換える。system.yaml を二重引用符の書き方（`path: "${env:SystemRoot}/System32/cmd.exe"`）に戻して、`validate` と実行が合格した。

## 7. 1.9A で入れたもの（G-3）と、探索での確認

端末間の制約の相手に、値の条件 `then.expect`（状態・画面に依らない。書き方は状態の `expect` と同じ）を書けるようにした。Uptime Kuma のモデルの「止まった・戻ったら 6 秒以内に両方の運用者の画面に出る」を、ダッシュボードの状態（`reaches: SomeDown`）から、どの画面にも出る左の一覧の札（`expect: { shopDownOrPaused.exists: true }`）に書き換えた。一時停止中は心拍が来ないので、CSS のセレクタの一覧（`a, b` = どちらか）で「異常か一時停止」を 1 つの要素にした。ステータスページは一時停止を示さないので、制約をやめて一致の規則（15 秒）だけにした。1.8C で `changes` が一瞬の値を数えなくなったので、一時停止の同期の制約を `changes` に戻した。

自動の探索（1.8A）を足した: ops1 の状態ごとの操作（監視を開く・一時停止・確認・再開・ダッシュボードへ戻る）と、対象の操作の画面（止める・戻す）。`scenarios/explore.yaml`（25 手、`skip: true`）。

| 確かめたこと | 結果 |
|---|---|
| シナリオの評価（新しいモデル） | バグ 7 種すべてを検出、基準は合格（実行 20261205-215323〜-220426）。`changes` に戻した一時停止の同期の制約は、サーバーの起動し直し（restart-pause）でも誤検出しなかった |
| 探索の記録を前の書き方（`reaches`）で判定し直す | 同じ記録（種 1、合格）が、前の書き方では違反 3 件になった。相手が監視の詳細の画面を開いている間に止まった・戻ったため |
| 探索だけの評価（種 1〜3、実行 20261205-222052〜-224117） | 下の表 |

| バグ | 種 1〜3 | 指摘の種類 |
|---|---|---|
| なし | 3/3 合格（誤検出 0） | — |
| heartbeat-one-client | 3/3 検出 | constraint、agreement |
| slow-heartbeat | 3/3 | constraint |
| status-cache-stale | 3/3 | agreement |
| pause-no-sync | 3/3 | agreement、constraint |
| resume-no-restart | 1/3 | constraint（一時停止 → 再開 → 止める、の順序を通った種 2 だけ） |

網羅（種 1 の例）: 状態 17/30、制約のきっかけ 5/6、探索の操作 13/28。

探索で分かったこと（直す前の探索の評価、実行 20261205-220744〜-221735 で出た。いずれも StateScope の不具合ではなく、モデルの書き方で避けた）:

- **G-12 探索の速さとモデルの時間の前提**: 探索が対象を止めて 1.1 秒で戻し、また止めた。監視の間隔は 2 秒なので、Uptime Kuma はこの「戻った」を見ない（正しい動き）が、「戻ったら 6 秒以内に正常」の制約は違反になった（基準での誤検出）。探索の `quiet` を 1 秒 → 3 秒にして避けた。案: 操作ごとに「この後この時間は次の操作をしない」（`hold`）を書けるようにする。または、制約のきっかけに「その値が続いた時間」の条件を書けるようにする。
- **G-13 画面を覆う知らせ**: 監視の異常・復帰の知らせ（toast）が積み重なり、確認のダイアログの「はい」を覆って押せなかった（操作の失敗 → 中断。証拠の画像で原因が分かった）。人が見ても押せない状態なので判定は正しい。知らせが出ている間の確認のダイアログを別の状態にし、そこでは「知らせを閉じる」だけを選ぶようにして避けた。知らせの表示時間は Uptime Kuma のブラウザーごとの設定（localStorage）で、初期データからは変えられない。
- 評価のスクリプトに `powershell -File eval.ps1 -Bugs a,b` と書くと、一覧が 1 つの文字列として渡り、全部のバグを同時に入れた 1 回になる（`-Command "& eval.ps1 -Bugs @('a','b')"` なら正しい）。`sample/eval.ps1` も同じ作り。

