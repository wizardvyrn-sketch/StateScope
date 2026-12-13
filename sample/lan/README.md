# サンプルを 2 台で動かす(S3 夜間の無人運用のリハーサル)

サンプルシステムの端末を 2 台の Windows に分けて、夜間に無人で回します。
目的は LAN での遅延、時計のずれ、トークン、ファイアウォールを測ること(S-4 の残り)と、ロック・電源・常駐の問題を洗い出すことです。

| 機械 | 動かすもの |
|---|---|
| PC(ホスト) | `statescope`(ホスト)、エージェント `local`、端末 server・db・jobs・reception・admin |
| VM(2 台目の Windows 10/11 x64) | エージェント `vm`、端末 display・reception2・cropper(画像の切り出し端末。画像と切り出しが LAN を通る) |

VM は、この PC の上の VirtualBox でも、別の機械の上でもかまいません。
ここでは例として PC を `192.168.56.1`、VM を `192.168.56.101` と書きます。自分の環境のアドレスに置き換えてください。

| ファイル | 役割 |
|---|---|
| `make-defs.ps1` | `sample/statescope` から 2 台構成の定義 `sample/statescope-lan/` を作る(PC で)。作った定義は Git の対象外 |
| `vm-setup.ps1` | VM の準備(VM で)。配布物・トークン・ランタイムを確かめ、ファイアウォールの規則とログオン時の起動を作る |
| `vm-push.ps1` | 新しい配布物を VM の共有フォルダ(`ss`)の `update` に写す(PC で)。`-Build` で先に作る |
| `vm-update.ps1` | 共有フォルダの新しい配布物で VM の `C:\StateScope` を置き換え、エージェントを起動し直す(VM で) |
| `gate-lan.ps1` | クラウドのセッションで作った版を、この PC と VM で確かめる 1 本(PC で。D6)。PC 1 台の関門 → VM の配布物 → 2 台構成のサンプル → 報告と貼るための要約 |
| `latency.ps1` | 実行の記録から遅延・時計のずれ・操作の時間の内訳（1.41A から。1.43A から `sync` の操作の遅れ `late`）・証拠の画像の数を表にする |
| `watch-procs.ps1` | エージェント・ブラウザー・サンプルのアプリのメモリ・ハンドルを 1 分ごとに CSV に書き、まとめる(長い運転の確認。`nightly.ps1` が PC で使う) |
| `prune-runs.ps1` | `runs/` の古い記録を、名前の日付で消す(実行のフォルダ、`eval-*.md`、`nightly-*`。ほかは残す)。`nightly.ps1` が毎晩、流す前に使う。`-WhatIf` で消すものだけ数える |
| `../nightly.ps1` | 夜間の 1 回分(PC のタスク スケジューラーから)。エージェントの応答を確かめ、`eval.ps1` を流して `runs/nightly-<日時>.md` を書く |

## A. ネットワーク

1. VirtualBox の VM のネットワークを設定します。
   - **VM がこの PC の上にある場合**: 「ホストオンリー アダプター」または「ブリッジ アダプター」を選びます。ホストオンリーでは、PC が `192.168.56.1`、VM が `192.168.56.101` 前後になるのが既定です。
   - **VM が別の機械の上にある場合**(Fedora 機など): 「ブリッジ アダプター」を選びます。
   - **NAT は使えません**。PC から VM のエージェントに届かないためです。インターネットが要るときは、2 枚目のアダプターに NAT を足します。
2. それぞれの機械で `ipconfig` を実行して、互いに見えるアドレスを確かめます。
   Windows は既定で ping に答えないので、ping が通らないことは問題になりません。
3. アドレスが変わると定義を作り直すことになります。
   - ブリッジでは、ルーターで VM のアドレスを固定しておきます。
   - ホストオンリーでは、通常は変わりません。

## B. PC の準備

1. 動いているエージェントや実行を止めてから、ビルドします。

   ```powershell
   dotnet build StateScope.slnx
   ```

2. トークンがまだ無ければ作ります。

   ```powershell
   dotnet run --project src/StateScope.Host -- token new sample/statescope/secrets/agent.token
   ```

3. VM に持っていく配布物を作ります。`deploy/out/StateScope-<版>-win-x64/` ができます。

   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy/build.ps1 -NoZip
   ```

4. 2 台構成の定義を作ります。`sample/statescope-lan/` ができ、検証(`validate`)まで行います。
   - アドレスが変わったら作り直します。
   - トークンを作り直したときも作り直します(トークンを写すため)。
   - VM に配布物を `C:\StateScope` 以外に置くときは `-VmRoot` を付けます。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample/lan/make-defs.ps1 -Vm 192.168.56.101 -Pc 192.168.56.1
   ```

5. ファイアウォールを設定します(管理者の PowerShell で、リポジトリのフォルダから)。サンプルのサーバー(5080)に VM からだけ入れるようにします。

   ```powershell
   New-NetFirewallRule -DisplayName 'StateScope sample server' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5080 -RemoteAddress 192.168.56.101 -Program (Resolve-Path sample\Server\bin\Debug\net10.0\Sample.Server.exe).Path -Profile Any
   ```

   `-Program` を付けておくと、サーバーが初めて待ち受けるときに「アクセスを許可しますか」の確認が出ません。夜中にこの確認が出ると、そこで止まります。
   その確認で「キャンセル」を選ぶと遮断の規則ができ、遮断は許可より優先されます。出てしまったときは「許可」を選んでください。

6. PC のエージェントは、ログオン時にトレイに常駐させます。`--keep-awake` を付けます(S3 では画面の消灯・ロックの設定は今のまま)。
   ビルドの前には止めてください。

   ```powershell
   src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe --token-file sample/statescope/secrets/agent.token --keep-awake
   ```

## C. VM の準備

1. VM に **.NET 10 Desktop Runtime** と **ASP.NET Core Runtime 10** を入れます(Microsoft の .NET のダウンロードのページから)。
   VM ではブラウザーを使いません(admin は PC で動きます)。
2. B-3 の配布物のフォルダを、中身ごと VM の `C:\StateScope` に写します。VirtualBox の共有フォルダ、USB、ネットワーク共有のどれでもかまいません。
3. PC の `sample/statescope/secrets/agent.token` を、VM の `C:\StateScope\secrets\agent.token` に写します。
   トークンは合言葉なので、共有フォルダに置いたままにしないでください。
4. VM の管理者の PowerShell で、準備のスクリプトを流します。
   - スクリプトがすること: 配布物・トークン・ランタイムを確かめ、PC からだけエージェントに入れるファイアウォールの規則を作り、スタートアップに `StateScope agent.cmd` を置きます。
   - `-Start` を付けると、エージェントを今すぐ起動します。

   ```powershell
   powershell -ExecutionPolicy Bypass -File C:\StateScope\sample\lan\vm-setup.ps1 -Pc 192.168.56.1 -Start
   ```

5. 次の項目は、スクリプトでは変えないので自分で設定します。
   - **自動サインイン**: VM の試験用のアカウントで設定します。パスワードの保存は Windows の仕組み(`netplwiz` など)に任せます。
   - **電源**: スリープしないようにし、画面のロックとスクリーンセーバーを切ります。`--keep-awake` は画面の消灯を防ぎますが、ポリシーで決まったロックは防ぎません。
   - **リモート デスクトップで VM に入らない**: 切断すると VM のセッションがロック状態になり、UI Automation が働きません。VirtualBox の画面から使ってください(最小化してかまいません)。
   - **時計**: Guest Additions の時刻の同期が入っていると、時計のずれはほぼ 0 になります。ずれの影響を見たいときは、VM を止めてから PC で次を実行し、一晩だけ同期を切ります。元に戻すには、最後の `1` を `""` にします。

     ```powershell
     VBoxManage setextradata "<VM の名前>" "VBoxInternal/Devices/VMMDev/0/Config/GetHostTimeDisabled" 1
     ```

6. VM を再起動して、サインインと同時にエージェントがトレイに出ることを確かめます。

## D. つながりの確認(PC で)

1. VM のエージェントに届くかを確かめます。`TcpTestSucceeded : True` なら届いています。

   ```powershell
   Test-NetConnection 192.168.56.101 -Port 7700
   ```

2. シナリオを 1 つ流します。display が VM の画面に出て、`pass` になれば通っています。

   ```powershell
   dotnet run --project src/StateScope.Host -- run sample/statescope-lan --scenario register
   ```

3. すべての仕込みバグを流します(約 10 分)。`check: N ok, 0 missed` なら、2 台でも 1 台と同じだけ見つかっています。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample/eval.ps1 -Defs sample/statescope-lan
   ```

## D2. 90 分の連続運転(E の前の試行)

夜間に 3 晩回す前に、長く回したときの処理時間・資源・後片付けを 1 回確かめます。全部の仕込みバグの eval を 3 回続けて流します(1 回約 25 分、全体で約 80 分)。

1. VM で、プロセスの見張りを起動します(配布物の `sample\lan\watch-procs.ps1`。100 分で自分で止まります)。

   ```powershell
   powershell -ExecutionPolicy Bypass -File C:\StateScope\sample\lan\watch-procs.ps1 -Out C:\StateScope\procs-vm.csv -Minutes 100
   ```

2. PC で、リポジトリのフォルダから流します。PC 側の見張りは `nightly.ps1` が起動・停止します。始めたら PC に触らずに離れます(スクリーンセーバーが入る状態で確かめるため。ロックはしない)。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample\nightly.ps1 -Defs sample\statescope-lan -Rounds 3
   ```

3. 終わったら、VM の `C:\StateScope\procs-vm.csv` を PC に写し、まとめます。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample\lan\watch-procs.ps1 -Summary <写した procs-vm.csv>
   ```

`runs/nightly-<日時>.md` で見るところ:

| 見るところ | 問題の目安 |
|---|---|
| rounds の表の minutes | 回を追って伸びる(1 回目より 10% 以上) |
| rounds の表の check | 回によって見逃しが出る(`race-number` の揺れは別) |
| rounds の表の VM clock offset | 回を追ってずれが広がる |
| rounds の表の agent MB / handles、resources の表 | 回を追って増え続ける(エージェント・Playwright の node・ブラウザー) |
| rounds の表の left behind | `none` 以外(実行の後にサンプルのアプリ・ホスト・ブラウザーが残っている) |
| resources の runs folder | 1 回の実行で約 0.6 MB。大きく外れる |
| evidence の表 | 小さくそろった画像(スクリーンセーバーの間に黒い画像) |

## D3. 操作の時間の内訳を測る(1.41A、N-1)

VM の端末への操作は 1 回 0.3〜2 秒かかり、2 台の「ほぼ同時の登録」が離れて `race-number` を見逃します(`docs/proposals/nightly-trial-issues-2026-12-08.md`)。1.41A から記録の操作に時間の内訳が入るので、どこで時間がかかっているかを測ります。

1. PC と VM のエージェントを 1.41A 以降にします(PC はリポジトリをビルド、VM は D4 の手順で置き換える)。
2. PC で、競合のシナリオだけを 10 回流します(約 5 分)。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample\eval.ps1 -Defs sample\statescope-lan -Bugs race-number -Scenario concurrent-register -Repeat 10
   ```

3. 流した実行の表を出します(`<実行>` は eval の表の run の列。`runs\` の下のフォルダ)。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample\lan\latency.ps1 sample\statescope-lan\runs\<実行1> sample\statescope-lan\runs\<実行2> ...
   ```

「action time」の表の見方: `ms` = ホストが送ってから応答まで、`find` = 要素を探して押せると分かるまで、`call` = 呼び出し(Invoke など)、`read` = その端末の直前の読み取り 1 回、`rest` = ms − find − call(通信とエージェントの中の待ち)。VM の端末(`reception2`・`display`・`cropper`)で `find` が大きければ要素の探し方(N-2)、`call` が大きければ対象の UI スレッドの処理、`rest` が大きければ通信かエージェントの中の待ちが原因です。1.42A から列 `reused` = エージェントが保持していた要素を使った回数(このとき find は呼び出し 1 回の時間。N-2)。

## D4. VM の配布物を新しい版にする

VM の `C:\StateScope` を、PC で作った新しい配布物に置き換えます。VirtualBox の共有フォルダ `ss`(VM からは `\\VBOXSVR\ss`)を通します。

1. PC で、リポジトリのフォルダから流します。配布物を作り(`-Build`)、共有フォルダの `update` に写します。
   - 共有フォルダの PC 側の場所は、動いている VM の設定から VBoxManage で調べます。VM が複数動いているときは `-Vm <VM の名前>`、別の名前の共有フォルダなら `-ShareName`、場所を直接書くなら `-Share <フォルダ>` を付けます。
   - トークンは写しません。共有フォルダにトークンが残っていると警告が出ます。VM に写し終えていれば消してください。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample\lan\vm-push.ps1 -Build
   ```

2. VM の PowerShell(管理者でなくてよい)で、共有フォルダの新しい配布物から流します。
   - スクリプトがすること: `C:\StateScope` から動いているもの(エージェント、サンプルのアプリ)だけを止め、古い `bin`・`probes`・`sample\apps` を `C:\StateScope\previous` に移し(1 世代)、新しい配布物を上に写して、スタートアップの `StateScope agent.cmd` でエージェントを起動し直します。
   - `secrets`(トークン)、`agent.log` など VM の中で作ったファイルは残ります。場所が変わらないので、ファイアウォールの規則とスタートアップはそのまま使えます。
   - PC で実行が流れている間は使わないでください(エージェントを止めるため)。

   ```powershell
   powershell -ExecutionPolicy Bypass -File \\VBOXSVR\ss\update\sample\lan\vm-update.ps1
   ```

   最後に `agent 1.41A started and listening` のように版が出れば終わりです。
3. 戻すとき: エージェントを止め、`C:\StateScope` の `bin`・`probes`・`sample\apps` を消して、`previous` の中のものを元の場所に移します。

## D5. 同じ時刻に押すを測る(1.43A、N-3)

1.43A から `concurrent-register` の 2 つの登録は `parallel` の `sync: true` で押します(各端末で要素を探し終えてから、時計のずれで直した同じ時刻に呼ぶ)。2 台の構成で競合を毎回見つけられるかを測ります。

1. PC と VM のエージェントを 1.43A 以降にします(VM は D4)。1.42A までのエージェントでは、このシナリオは `unknown op 'prepare' (sync needs an agent of 1.43A or later)` で中断します。
2. 2 台用の定義を作り直します(サンプルのシナリオが変わったため。B の `make-defs.ps1` と同じ引数で)。
3. D3 の 2. と 3. のとおり、`concurrent-register` を 10 回流して表を出します。
   - 「action time」の `click btnSubmit (sync)` の行: `late` / `late max` = 決めた時刻より何 ms 遅れて呼び始めたか(0〜数 ms が目安)。`ms` は両方の端末の準備と 100 ms の間を含むので、`rest` は出しません。
   - 2 つの登録がサーバーに着いた時刻の差は、`sample\statescope-lan\runs\server.jsonl` の `registered A0001` / `registered A0002` の `time` の差です。

## D6. クラウドのセッションで作った版を確かめる(1.58A)

Claude のクラウドのセッション(Linux)で作った版は、Windows の画面(UIA)・2 台構成を確かめていません。必要なときに、PC のリポジトリのフォルダで 1 行流します。
A〜C の準備が済んでいること、VM が起きていてエージェントがトレイにいることが前提です。

0. **初めて(またはこのスクリプトがまだ手元に無いとき)**: スクリプト自体が作業のブランチにあるので、先に PC のリポジトリのフォルダで取ってきて切り替えます。2 回目からは 1. の `-Branch` が最新にしてくれます。

   ```powershell
   git fetch origin <作業のブランチ>
   git checkout <作業のブランチ>
   git pull --ff-only origin <作業のブランチ>
   ```

1. PC で流します(`<作業のブランチ>` はクラウドのセッションが伝えるもの)。
   - 手元に未コミットの変更があると止まります。
   - PC のトレイのエージェント(B-6)は止まります(ビルドのため)。終わったら必要なら起動し直します。

   ```powershell
   powershell -ExecutionPolicy Bypass -File sample\lan\gate-lan.ps1 -Vm 192.168.56.101 -Pc 192.168.56.1 -Branch <作業のブランチ>
   ```

   - 1.59A から、PC 1 台の確認(PC の画面にサンプルのアプリを開く)は既定で流しません(PC をほかの作業に使えるように)。流すときは `-WithPc` を付けます。PC の画面に開くのは、2 台構成の PC 側の端末(server・reception・admin など)だけです。

2. 途中で「VM で次の 1 行を流して Enter」と止まります(1 行はクリップボードに入っています)。VM の PowerShell に貼って流し(D4 の 2 と同じ)、終わったら PC で Enter を押します。
   - VM がすでに同じ版なら、`-SkipVmUpdate` を付けるとこの段を飛ばします。版が違えば、ホストの警告(`the agent runs …, this host is …`)でこの関門は不合格になります。
3. 終わると、段ごとの結果の要約がクリップボードに入ります。そのままクラウドのセッションに貼ってください。報告は `runs\gate-lan-<日時>.md`(Git の対象外)です。

**VM 側で動いているもの(待ち受け)**: VM で常に動かしておくのは **StateScope のエージェント 1 つだけ**です(配布物の `C:\StateScope\bin\agent\StateScope.Agent.exe`)。C-4 の `vm-setup.ps1` がスタートアップに置いた `StateScope agent.cmd` で、サインインのときにトレイに起動します。

```text
StateScope.Agent.exe --listen 0.0.0.0 --port 7700 --allow <PC のアドレス> --token-file C:\StateScope\secrets\agent.token --keep-awake --log C:\StateScope\agent.log
```

| 確かめること(VM で) | やり方 |
|---|---|
| エージェントが動いている | 通知領域に StateScope のアイコン。または `Get-Process StateScope.Agent` |
| 動いていなければ起動する | スタートアップの `StateScope agent.cmd` を開く(`Win+R` → `shell:startup`)。または `vm-setup.ps1 -Pc <PC のアドレス> -Start`(管理者) |
| **PC のアドレスが C-4 のときと変わった**(ネットワークを付け替えた) | エージェントは `--allow` に書いた PC からしか受けず、ファイアウォールの規則も同じアドレスだけを通す。**管理者の PowerShell で `vm-setup.ps1 -Pc <今の PC のアドレス> -Start` を流し直す**(規則とスタートアップを書き直し、エージェントを起動し直す)。PC 側も、サンプルのサーバーの規則(B-5)の `-RemoteAddress` を今の VM のアドレスにする |
| PC から届く | PC で `Test-NetConnection <VM のアドレス> -Port 7700` が `True` |
| 画面が操作できる状態 | VM の画面がサインイン済みでロックされていない(リモート デスクトップで入って切断しない)。スクリーンセーバー・スリープなし |
| 共有フォルダ | VirtualBox の VM の設定に共有フォルダ `ss`(PC の任意のフォルダ)があり、VM から `\\VBOXSVR\ss` が開ける(配布物の受け渡し。D4) |

`vm-update.ps1`(D4、`gate-lan.ps1` の途中で流す 1 行)は、エージェントを止めて配布物を置き換え、スタートアップのエントリーで起動し直します。

| 段 | 合格の目安 |
|---|---|
| PC quick | build・unit・sample がすべて pass |
| VM package | 共有フォルダに置けた(VM での置き換えは手で)。落ちたら要約の `vm-push.ps1 failed: <理由>` を見る: `python not found`(配布物の検査に Python 3 が要る)、`VBoxManage not found`(VirtualBox の場所。`-Share <共有フォルダの PC の場所>` で渡せる)、`found N running VMs`(`vm-push.ps1` に `-Vm <VM の名前>`)、`no shared folder named 'ss'`(VirtualBox で共有フォルダを足す) |
| LAN sample | `result: pass`、版の警告なし |
| package scan | `ok`。VM に渡す配布物に、この PC のユーザー名などの個人・環境の情報が入っていないか(`deploy/scan.py`。値は `<term>` で伏せて出る)。見つかっても VM での確認は続ける(VM に渡すだけなので)。ただし配布してはいけない状態なので、見つかった行(ファイル名と前後)をクラウドのセッションに伝える |

## E. 夜間に回す(PC のタスク スケジューラー)

PC の PowerShell(管理者でなくてよい)で、リポジトリのフォルダから登録します。

- 「ログオンしているときだけ」動きます。UI Automation に対話のデスクトップが要るためです。
- `-WakeToRun` で、PC がスリープしていれば起こします。
- 1 台だけで回す夜は、`-Defs` の部分を消します(既定の `sample/statescope` で流れます)。

```powershell
$repo = (Get-Location).Path; $a = New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$repo\sample\nightly.ps1`" -Defs `"$repo\sample\statescope-lan`"" -WorkingDirectory $repo; $t = New-ScheduledTaskTrigger -Daily -At 2:00; $s = New-ScheduledTaskSettingsSet -WakeToRun -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 3); Register-ScheduledTask -TaskName 'StateScope nightly' -Action $a -Trigger $t -Settings $s
```

すぐに 1 回試すときは、次を実行します。

```powershell
Start-ScheduledTask -TaskName 'StateScope nightly'
```

流す前に、`runs/` の 14 日より古い記録を消します(実行のフォルダ・eval の表・夜間の報告とログ。エージェントのログやサーバーの記録は残します)。日数は `-KeepDays` で変え、`-KeepDays 0` で消しません。何を消したかは報告の `cleanup:` の行に出ます。全バグの eval は 1 晩約 9 MB なので、14 日で約 130 MB です。

朝は `sample/statescope-lan/runs/nightly-<日時>.md` を見ます。

| 見るところ | 何が分かるか |
|---|---|
| `check:` の行と見逃しの一覧 | 仕込みバグをどれだけ見つけたか。`missed` があれば、その実行の `report.html` と `statescope-triage` で調べる |
| 始まりと終わりのロックの状態 | PC がロックされていても回ったか(LogonUI が動いているかで見ているので、目安) |
| clock の表 | エージェントごとの往復時間と時計のずれ(接続のたびに測る。補正はしない) |
| delay の表 | 端末ごとの状態記号の遅延(`rt − t`)。`adjusted` は時計のずれを引いた値。VM の端末(display・reception2)と PC の端末を比べる。目安は 500 ms 以内 |
| evidence の表 | 証拠の画像の数と、いちばん小さいファイル。ロック中の黒い画像は小さく、大きさがそろう |

エージェントが応答しない夜は、終了コード 3 で止まり、どのエージェントかを書いて終わります。原因は、VM の電源、スリープ、ファイアウォール、アドレスの変化のどれかです。

## F. S-4 の残りを確かめる

| 項目 | 確かめ方 |
|---|---|
| 遅延 | delay の表の、VM の端末の `adjusted` |
| 時計のずれ | clock の表。C-5 の同期を切った夜と、入れた夜を比べる |
| トークン | VM の `secrets\agent.token` を一時的に別の値にして D-2 を流し、認証で断られることを見る。終わったら写し直す |
| ファイアウォール | VM の規則 `StateScope agent` を一時的に無効にして `nightly.ps1` を流し、`NO ANSWER` で止まることを見る |

## G. 片付け

PC で次を実行します。

```powershell
Unregister-ScheduledTask -TaskName 'StateScope nightly' -Confirm:$false
```

PC の管理者の PowerShell で次を実行します。

```powershell
Remove-NetFirewallRule -DisplayName 'StateScope sample server'
```

VM の管理者の PowerShell で次を実行します。

```powershell
Remove-NetFirewallRule -DisplayName 'StateScope agent'
```

VM では最後に、スタートアップの `StateScope agent.cmd` を消します(`shell:startup` で開くフォルダにあります)。
