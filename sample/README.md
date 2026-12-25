# sample/

StateScope の検証用のマルチクライアントシステム「受付・呼出システム」（concept §5.5, U-1）と、その定義ファイル。2026-12-08 から、画像を利用者の端末に送って切り出してもらう流れ（下の「画像の切り出し」）も持つ。

| フォルダ | 内容 |
|---|---|
| `Server/` | ASP.NET Core ＋ SQLite。端末への通知は SignalR。管理画面（Web: 呼び出し、取消）もここから配る。ログは JSON（1行1件）でファイルに出す |
| `Reception/` | 受付端末（WPF）。ホーム → 入力 → 完了。起動の準備として、窓が出てから 0.8 秒は「新規受付」を押せない（バグではない。操作が押せるまで待つことを確かめるため）。受付番号を発行する。プローブ SDK（C#）で `app.sending` などを申告する。1.31A: プローブへの命令 `new`（ホームの「新規受付」と同じ。シナリオ `name-symbol` が `do: { probe: new }` で使う） |
| `Display/` | 呼出表示端末（WinForms）。待ちの番号（`lstWaiting`）と呼出中の番号（`lblCalling`）。画面 ID をプローブで申告する |
| `Cropper/` | 切り出し端末（WPF、2026-12-08）。サーバーから届いた画像の範囲（X・Y・幅・高さ。画像の上のドラッグでも決まる）を決めて「切り出す」と、切り出した PNG をサーバーに送る。「キャンセル」では何も送らず、取り消しだけを伝える。プローブで `crop.requested` / `crop.canceled` を申告する |
| `Shared/Bugs.cs` | 仕込んだバグのスイッチ |
| `Shared/TestImage.cs` | 切り出しの題材の画像（作り物の画素。どの画素も名前と座標から計算できる）と、PNG の書き出し・読み込み。サーバーはこれで、受け取った切り出しが依頼した範囲の画素と一致するかを確かめる |
| `statescope/` | このシステム用の定義ファイル: `system.yaml`, `screens/`, `model/`, `scenarios/` |
| `eval.ps1` | 検出率・誤検出の計測（バグなし＋バグ1つずつ）。見つけるはずのシナリオと照らし、見逃し・バグ無しでの不合格があれば終了コード 1。`-Defs` で別の定義（2 台構成など）で流す |
| `nightly.ps1` | 夜間の無人運用の 1 晩分（タスク スケジューラーから）。エージェントの応答を確かめ、`eval.ps1` を流し、`runs/nightly-<日時>.md` に結果・ロックの状態・遅延・時計のずれ・証拠の画像の数を書く |
| `lan/` | 端末を 2 台の Windows（PC と VM など）に分けて動かす仕組みと手順書（[lan/README.md](lan/README.md)）。`make-defs.ps1` が 2 台構成の定義 `statescope-lan/`（Git の対象外）を作る |

## 動かし方（1台の PC で5端末）

```powershell
dotnet build StateScope.slnx
# 共有トークン（初回だけ。secrets/ は Git の対象外）
dotnet run --project src/StateScope.Host -- token new sample/statescope/secrets/agent.token
# エージェント（別のターミナルで。--no-tray を外すとタスクトレイに常駐する）
src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe --token-file sample/statescope/secrets/agent.token --no-tray
# 検証と実行
dotnet run --project src/StateScope.Host -- validate sample/statescope
dotnet run --project src/StateScope.Host -- run sample/statescope
```

受付端末は2台（`reception`、`reception2`。同じ exe）。`reception2` は同時受付のシナリオ `concurrent-register` だけで使う（1.14A から system.yaml の `like: reception` で、画面の見分け方とモデルを共有する。以前は screens/・model/ に写していた）。

結果は `sample/statescope/runs/<実行ID>/`（`events.jsonl`, `verdicts.json`, `report.html`, `summary.md`, `evidence/`）。`runs/` は Git の対象外。
受付端末と表示端末のウィンドウは画面の左上に出る（アクティブにはならない）。管理画面は Edge をヘッドレスで動かす。

## Linux で流す（1.51A、`statescope-linux/`）

Linux のエージェントで流せる部分（サーバー・データ源 `db` / `jobs`・Web の管理画面）だけの定義。受付・表示・切り出し端末（WPF / WinForms）は Windows のエージェントが要るので入れていない（Linux の GUI の端末は Qt で、本体の外の別モジュール `extensions/qt/` に後で足す）。シナリオは `admin-register-by-api`（API で登録・取消して管理画面と突き合わせる。1.64A〜1.66A の `check` の http・`never`・`tolerate` の例）・`admin-call-empty`（待ちが無いときに呼び出す）と `admin-send-image`（画像を送るとサーバーに依頼ができる）。クラウドのセッション（画面なし）でも流せる。

```bash
dotnet build sample/Server && dotnet build src/StateScope.Agent -f net10.0
dotnet run --project src/StateScope.Host -- token new sample/statescope-linux/secrets/agent.token
export STATESCOPE_CHROMIUM=/path/to/chrome     # Playwright の Chromium(クラウドのコンテナでは /opt/pw-browsers/chromium-*/chrome-linux64/chrome)
src/StateScope.Agent/bin/Debug/net10.0/StateScope.Agent --token-file sample/statescope-linux/secrets/agent.token --no-tray &
dotnet run --project src/StateScope.Host -- run sample/statescope-linux [--junit out.xml]
```

仕込んだバグのうち、`admin-register-by-api` で `double-register` が不合格になる。`name-exception` は「既知の異常」の例として許容される（合格のまま、レポートに理由つきで残る）。ほかは表示端末・受付端末が要る。

## 仕込んだバグ

環境変数 `SAMPLE_BUGS`（カンマ区切り）で有効にする。有効にしたバグは記録の `labels.bugs` に正解として残る。

| 名前 | 場所 | 内容 | 見つけるシナリオ |
|---|---|---|---|
| `slow-display` | server | 表示端末への通知を 4 秒遅らせる | register, call, cancel |
| `double-register` | server | 1回の登録で同じ番号を2件入れる | register ほか |
| `cancel-no-notify` | server | 取消を表示端末に通知しない | cancel |
| `name-exception` | server | 名前に `!` を含むと例外（500） | name-symbol |
| `flash-dialog` | reception | 登録の完了後に「エラー」ウィンドウを 0.3 秒だけ出す | 登録するすべて |
| `crash-input` | reception | 名前に `#` を含むと落ちる | name-hash |
| `race-number` | server | 番号を読んでから書くまでがロックの外で 0.3 秒あく（2台で同時に受付すると同じ番号になる、競合） | concurrent-register |
| `stale-notify` | server | 登録の前に作った一覧を表示端末に通知する（新しい番号が表示に出ないまま、次の変化まで食い違う。1.6A） | register。見張りでは一致の規則（表示とサーバーのデータ）で見つかる |
| `recall-no-notify` | server | 続けて呼び出したとき（前の呼出が残っているとき）は表示端末に通知しない（1.5A） | call-twice。管理画面の状態は Called のままなので、状態に入ったことをきっかけにする制約では見えない |
| `cancel-reuse` | server | 取消のたびに番号の数を1つ戻す（2件受け付けて1件目を取り消してから受け付けると、2件目と同じ番号になる。順序のバグ、1.8A） | どのシナリオでも出ない（書いていない順序）。自動の探索（`explore`）で見つける |
| `display-no-reconnect` | display | サーバーが起動し直した後につなぎ直さない（自動の再接続を付けない。古い一覧を出し続ける。試用 E で見つかった型） | server-restart（表示端末の到達が、変化の無いまま 12 秒であきらめる `giveUpAfter`） |
| `name-check-modal` | reception | 名前に `!` を入れた時点で、入力の変更の処理の中でモーダルの「エラー」を出す（S-8 の d と同じ形） | name-symbol（禁止のダイアログで不合格。1.37A から入力は「途中」で返る。1.36A までは値の設定の呼び出しが戻らず 18 秒後に中断した） |
| `notice-loop` | reception | 起動の 1 秒後に「お知らせ」（WPF のモーダル）を出し、「後で」を押しても 0.7 秒後にまた出す（1.45A） | register, call, cancel, call-twice（モデルはお知らせに「後で」で答える扱い `do` を `max: 2` で書いてあり、2 回までは答えて進み、3 回目で `dialog` の指摘 `appeared 3 times (max 2)`。1.5 秒ごとにしたときは、短いシナリオでは 3 回目が後片付けの後になり見逃した） |
| `slow-image` | server | 切り出しの画像の転送を 4 秒遅らせる | crop-save, crop-cancel, crop-large（送った画像が 3 秒以内に端末で開く制約） |
| `crop-offset` | cropper | 縦の位置に横の位置を使って切り出す（依頼した範囲と違う画素を送る） | crop-save, crop-large（サーバーの画素の検査がエラーのログを出す。データ源 `jobs` の禁止状態でも見える） |
| `cancel-uploads` | cropper | キャンセルでも今の範囲の切り出しを送る（画面は「キャンセルしました」なのに、サーバーに保存される） | crop-cancel, crop-large（キャンセルが 2 秒以内にサーバーで取り消される制約、保存したら端末が「保存しました」になる制約） |

```powershell
$env:SAMPLE_BUGS = "slow-display"; dotnet run --project src/StateScope.Host -- run sample/statescope
powershell -File sample/eval.ps1     # すべてのバグを順に（12 分ほど）
```

`eval.ps1` は、バグごとに「合格しないはずのシナリオ」（スクリプトの `$Expect`）と、出力に出るはずの文（`$ExpectText`: `display-no-reconnect` では `gave up on Listing`）を照らし、表の `check` の列と最後の行（`check: N ok, M missed or unexpected, K flaky miss`）に出す。見逃しか、バグ無しでの不合格があれば終了コード 1。`race-number` は 2 台の登録の間隔に依るので、見逃しても `missed (flaky)` として数えない。`cancel-reuse` は探索でだけ見つかるので照らさない。

起動し直しのシナリオ `server-restart`（S1、2026-12-07）: 起動の直後に「新規受付」を押し（0.8 秒の準備を待つ）、1 件受け付けた後にサーバーを起動し直し、表示端末がつなぎ直して（`再接続中` → `接続中`）一覧を読み直すことと、その後の受付が表示に出ることを確かめる。操作が押せるまで待つ（1.36A X-5）、故障の後の到達（1.36A X-1）、早めにあきらめる到達の実行時（1.35A `giveUpAfter`）を関門で通るためのシナリオ。

## 画像の切り出し（2026-12-08）

利用者の端末へ画像を送り、利用者が範囲を決めて切り出し、サーバーが取り込む流れ。2 台構成では切り出し端末が VM で動くので、画像（`photo-b` は約 2 MB）と切り出した PNG が LAN を通る。

1. 管理画面の「画像 A」（`btnSendImage`、640x480）か「画像 B」（`btnSendLarge`、1600x1200）で依頼 `J0001…` を作る。サーバーは SignalR で切り出し端末に知らせ、ログに `image sent J0001 photo-a 640x480` を出す。
2. 切り出し端末は画像を取り（`image delivered`）、編集の画面を出す。範囲が画像の外なら「切り出す」を押せない（状態 `Invalid`）。
3. 「切り出す」: 端末が切り出した PNG を `POST /api/jobs/{job}/result?x=&y=&w=&h=` で送る。サーバーは画素を検査して `<db>.crops/J0001.png` に保存し、`crop saved J0001 200x150 at 40,100 match` を出す（合わなければ `mismatch` とエラーのログ）。
4. 「キャンセル」: 何も送らず `POST /api/jobs/{job}/cancel`。サーバーは `crop canceled J0001` を出し、画像を保存しない。

| 定義 | 内容 |
|---|---|
| `system.yaml` の `cropper` | 切り出し端末（UIA）。2 台構成では VM（`make-defs.ps1` の既定の VM の端末に入れた） |
| `system.yaml` の `jobs` | データ源（`GET /api/jobs`）。最後の依頼の状態・大きさ・ファイルの有無、キャンセルしたのに画像がある依頼の数、画素が合わない依頼の数 |
| `model/cropper.yaml` | 切り出し端末の状態（待機・受信中・編集・範囲の誤り・送信中・保存しました・キャンセルしました）と `jobs` の状態・禁止状態 |
| `model/constraints.yaml` | 送った画像が 3 秒以内に開く／切り出すと決めた範囲が 2 秒以内に同じ大きさで保存される／キャンセルが 2 秒以内に取り消される／保存したら端末が「保存しました」になる |
| `scenarios/crop-save.yaml`・`crop-cancel.yaml`・`crop-large.yaml` | 保存、キャンセル、大きい画像を続けて 2 回（保存とキャンセル） |

範囲は UIA の値の設定（`type: { txtX: "40", … }`）で入れるので、合成の入力は要らない。人が試すときは画像の上をドラッグしてもよい。

## 自動の探索（1.8A）

```powershell
# モデルの状態ごとの操作(actions)から、種で操作を選んで流す。不合格なら、再現用のシナリオを repro/ に書く
dotnet run --project src/StateScope.Host -- run sample/statescope --scenario explore --seed 7
# 種を 1 ずつ変えて 3 回。不合格になった回は、同じ不具合が出る範囲で手順を縮める
$env:SAMPLE_BUGS = "cancel-reuse"; dotnet run --project src/StateScope.Host -- run sample/statescope --scenario explore --seed 1 --episodes 3 --shrink
```

- 操作は `model/reception.yaml`（`reception2` は `like` で同じもの）、`admin.yaml` の状態の `actions`（受付の新規・登録・戻る・ホーム、管理画面の呼出・取消。取消の番号は今の待ちの一覧から選ぶ）。
- 探索のシナリオ `scenarios/explore.yaml` は、2台の受付端末と管理画面を操作し、2割の確率で2つの操作を同時に出し、5% の確率でサーバーを起動し直すか表示端末を強制終了する（system.yaml の `faults` で許可）。夜間の一括実行には入れていない（`skip: true`）。
- 実行の終わりに網羅（`coverage.json`、`coverage: states …`）を出す。

## 開発中の確認と手動試験の見張り（1.4A）

```powershell
# 自分で起動したサーバーと表示端末を借りて(起動も終了もしない)、保存か Enter のたびに流し直す
src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe --token-file sample/statescope/secrets/agent.token --no-tray --allow-attach
dotnet run --project src/StateScope.Host -- run sample/statescope --attach server,display --watch
# 今の画面で、要素の指定とモデルの状態を確かめる
dotnet run --project src/StateScope.Host -- check sample/statescope --terminal reception --launch
# 手動試験の見張り: DB を消してから 4 端末を起動し、"observing ... from now" が出たら操作を始める
dotnet run --project src/StateScope.Host -- observe sample/statescope --seconds 120
```

- サーバーを借りたとき、初期化 `reset-db` は DB のファイルを消す代わりに初期化の API（`POST /api/reset`）を呼ぶ（system.yaml の `attached:`）。
- 観測の既定（初期化・起動する端末）は system.yaml の `observe:`。

## 内部の出来事（1.5A）

- サーバーのログの行 `registered / called / canceled <番号>` を出来事にしている（`model/server.yaml` の `events`）。受付端末は番号を受け取ると `StateProbe.Event("ticket.issued", ("number", 番号))` を申告する（`model/reception.yaml` の `events`）。
- 呼出と取消の制約は、管理画面の状態ではなくサーバーの出来事をきっかけにした（`model/constraints.yaml`）。管理画面から操作しても、API や別の道具から操作しても、続けて呼び出しても確かめられる。表示の呼出番号が変わったら、サーバーがその番号を呼び出していることも確かめる（`changes`）。
- 1.7A: 実行・観測の途中で、確定した指摘が `! +5.6s [constraint] …` と出る（例: `SAMPLE_BUGS=slow-display` で register を流すと、到達の期限の 3 秒の時点で出る）。観測中にコンソールに文を打って Enter すると、試験者の印になる。
- 1.6A: データ源の端末 `db`（`adapter: http`、`GET /api/tickets` を 300ms ごとに読む）と一致の規則（`model/constraints.yaml` の `agreements`: 表示端末・管理画面の待ちの番号がサーバーの待ちの番号と 2 秒以内に一致する）、表示の待ちに増えた番号の「原因」を確かめる制約（`adds`）。シナリオの `setup.launch` と `observe.launch` に `db` を入れた。
- 見張りで画面を使わずに API から操作すると、1.4A のモデルでは `cancel-no-notify` と `recall-no-notify` を見逃し、1.5A のモデルでは両方を見つける（[../docs/proposals/rev-1.5A-results.md](../docs/proposals/rev-1.5A-results.md)）。
