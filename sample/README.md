# sample/

StateScope の検証用のマルチクライアントシステム「受付・呼出システム」（concept §5.5, U-1）と、その定義ファイル。

| フォルダ | 内容 |
|---|---|
| `Server/` | ASP.NET Core ＋ SQLite。端末への通知は SignalR。管理画面（Web: 呼び出し、取消）もここから配る。ログは JSON（1行1件）でファイルに出す |
| `Reception/` | 受付端末（WPF）。ホーム → 入力 → 完了。受付番号を発行する。プローブ SDK（C#）で `app.sending` などを申告する。1.31A: プローブへの命令 `new`（ホームの「新規受付」と同じ。シナリオ `name-symbol` が `do: { probe: new }` で使う） |
| `Display/` | 呼出表示端末（WinForms）。待ちの番号（`lstWaiting`）と呼出中の番号（`lblCalling`）。画面 ID をプローブで申告する |
| `Shared/Bugs.cs` | 仕込んだバグのスイッチ |
| `statescope/` | このシステム用の定義ファイル: `system.yaml`, `screens/`, `model/`, `scenarios/` |
| `eval.ps1` | 検出率・誤検出の計測（バグなし＋バグ1つずつ） |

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

```powershell
$env:SAMPLE_BUGS = "slow-display"; dotnet run --project src/StateScope.Host -- run sample/statescope
powershell -File sample/eval.ps1     # すべてのバグを順に（10 分ほど）
```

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
