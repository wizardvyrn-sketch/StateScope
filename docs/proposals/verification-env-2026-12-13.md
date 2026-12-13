# 動作確認の環境の拡張の検討 — Windows の VM と、Linux × Windows のクロス構成（2026-12-13、1.56A の後）

利用者の依頼（2026-12-13）: 「段 3 が終わったら、ソフト製作での動作確認環境の拡張を検討して。Windows PC については、開発端末 PC 上に仮想マシンがある。当初に使っていた IP（VM のアドレス）があるので、これを活用する案を考えて試して。Linux と Windows のクロス環境で確認もできると良い」。

この文書は検討。準備のファイル（`scripts/gate-windows.ps1`・`.github/workflows/windows-gate.yml`）は作ったが、**VM ではまだ動かしていない**（下の §2 のとおり、このクラウドのセッションからは VM に届かない）。

> **アドレスについて**: 実際のアドレスはこの文書に書かない（公開の決まり: 環境の情報を入れない）。以下 `<VM>` と書く。利用者の挙げたアドレスは LAN の範囲（`192.168.x.x`）でなかったので、LAN の範囲に直した形と両方を試した（§2）。→ **利用者の答え（2026-12-13）: 実験用に分かりやすい番号を意図して付けた（書き違いではない）**。ランナーの案では VM から GitHub へ外向きにつなぐだけなので、VM のアドレスは関門に効かない（ただし VM がインターネットへ出られることは要る、§5.3）。

> **方針の変更（2026-12-13 続き、利用者）**: 「Windows での確認は、Claude のセッションでの製作を受けて、必要なときに手元の開発 PC から VM を使って起動する方法にしたい。当初の開発 PC と VM をつないだ環境は残っている」。→ **§3 の案 A（開発 PC から）を、2 台構成（PC ＋ VM）まで 1 本のコマンドにした §9 に替えた**。セルフホストのランナー（案 B、§5.2・§5.3）は採らず、ワークフローのファイルは消した（`scripts/gate-windows.ps1` は §9 が PC 1 台の段に使う）。以下の §0〜§8 は検討の経緯として残す。

## 0. 結論（先に）

1. **クラウドのセッションから VM には直接届かない**（試した: 利用者の挙げたアドレスと、それを LAN の範囲に直したアドレスの 7700 / 7710 は、どれもすぐ「接続拒否」。クラウドのコンテナは許可された外のホストにしか出られず、利用者の LAN には経路が無い）。リモート コントロールで開発 PC をこのセッションにつなぐ道も、今は「クラウドのセッションには出していない」と出て使えない。
2. **推奨は「VM を GitHub Actions のセルフホストのランナーにする」**。VM から GitHub へ外向きにつなぐだけなので、LAN への入口は要らない。クラウドのセッションが push すると、VM が Windows の関門（ビルド・単体・サンプル、夜は eval・自己試験）を流し、**結果をクラウドのセッションが GitHub の check-runs で読める**（試した: check-runs と注記〔annotations〕はこのセッションから読める。Actions の実行の一覧・成果物の API は通らない）。これで「クラウドで作る → Windows で確かめる → クラウドで結果を見て直す」が、利用者の手を介さずに回る。
3. **クロス構成（Linux × Windows）は LAN の中で組む**: ホストは Windows の VM、エージェントは VM（UIA: WPF・WinForms の端末）と **LAN の Linux の機械**（Qt の端末・サーバー・Web）。1 つのシナリオが両方の OS をまたぐ（Linux の Qt の受付で登録 → Windows の WinForms の表示に 2 秒以内に出る）。Linux の機械は **開発 PC の上の Ubuntu の VM（クラウドと同じ作り）を推奨**、代案は WSL2（ミラーのネットワーク）か Fedora 44 の PC（L-4 と兼ねる）。クラウドのコンテナは LAN から見えないので、クロス構成には入れない。
4. **今日作ったもの**: `scripts/gate-windows.ps1`（Windows の関門を 1 本で。開発 PC でも VM でも同じ）と `.github/workflows/windows-gate.yml`（セルフホストのランナー用。リポジトリの変数 `STATESCOPE_WINDOWS_GATE=on` のときだけ動くので、今は何もしない）。公開のリポジトリには写さない（`docs/publishing.md` に書いた）。

**利用者に決めてほしいこと**は §8（ランナーの案でよいか、クロスの Linux の機械、アドレス、関門の重さ）。

---

## 1. 目的・ゴール・範囲

- **目的**: クラウドのセッション（Linux）で作った版を、Windows の画面（UIA・WPF・WinForms・デスクトップ画面）でも毎版確かめる。1.51A 以降、Windows の関門（自己試験・UIA のサンプル・eval）が流れていない穴を埋める。あわせて、Linux と Windows の端末が混ざったシステムを 1 回の実行で確かめる。
- **ゴール**:
  - G-1 クラウドの push から 10 分以内に、Windows の quick の関門（ビルド・単体・サンプルの全シナリオ）の合否と要約が、クラウドのセッションから読める。
  - G-2 夜または手動で full（＋eval の全部の仕込みのバグ・自己試験）を流せる。
  - G-3 クロスのサンプル（Linux の Qt の受付・サーバー・Web ＋ Windows の WPF の受付・WinForms の表示）が 1 回の実行で流れ、OS をまたぐ制約が判定される。
- **初版の範囲**: G-1・G-2（準備のファイルは作った）。G-3 は Linux の機械が決まってから（クロスの定義を作るスクリプト `sample/cross/make-defs.ps1` を足す）。
- **入らない**: クラウドのコンテナを LAN のエージェントにすること（中へつなげない）、VM を公開のリポジトリの CI に使うこと（公開のリポジトリのコードを VM で動かさない）。

## 2. 試したこと（このクラウドのセッションから）

| 試したこと | 結果 |
|---|---|
| `<VM>` の 7700・7710 に TCP（挙げられたアドレスと、LAN の範囲に直したもの） | すべて即座に接続拒否（コンテナの外向きの制限。LAN への経路が無い） |
| 同じアドレスへ HTTP（プロキシ経由） | 応答なし（許可されたホストでない） |
| リモート コントロールの開発 PC のフォルダ（StateScope など） | どれも「この機械はクラウドのセッションにフォルダを出していない」（原因は確かでない: アプリの版、設定でクラウドからのコマンドを許していない、など） |
| GitHub の check-runs・注記を API で読む（開発のリポジトリ） | **読める**（`main` の CI の結果と注記 3 件） |
| GitHub の Actions の実行の一覧・ランナーの一覧の API | 通らない（このセッションのプロキシが Actions の経路を止める）→ 結果は check-runs と注記、ジョブの要約で受け取る形にした |
| PowerShell 7（Linux）で `gate-windows.ps1` の構文 | 誤りなし（実際の動作は Windows で確かめる） |

## 3. 案の比べ方

| 案 | 中身 | 良い点 | 弱い点 |
|---|---|---|---|
| A. 開発 PC のローカルのセッション | 利用者が PC の Claude Code で `gate-windows.ps1` を流し、結果を伝える | 今すぐできる。VM も 2 台構成の手順書のまま | 毎版、利用者の手が要る |
| **B. VM をセルフホストのランナーに（推奨）** | VM に GitHub Actions のランナーを入れ、ログオン時に起動。push で関門が流れる | 利用者の手が要らない。LAN の入口が要らない（外向きだけ）。結果をクラウドから読める | ランナーの登録（1 回）。VM を常に起こしておく。VM が開発のリポジトリのコードを動かす（非公開のリポジトリに限る） |
| C. GitHub のホストの Windows のランナー（`windows-latest`） | VM を使わない | 機械が要らない | 非公開のリポジトリは課金の分（Windows は 2 倍）。UIA は動く見込みだが未確認。クロス構成は組めない（ランナー間はつながらない） |
| D. リモート コントロールで開発 PC をクラウドのセッションにつなぐ | セッションのコマンドを PC で流す | PC から VM に届く。対話で直せる | 今は使えない（§2）。PC のアプリ・設定しだい |

B を主に、A を予備（ランナーが止まっているときや手元で直すとき）にする。C は VM を止めたいときの代わりとして残す。

## 4. 構成

```
クラウドのセッション(Linux)
  │ git push claude/...                          ▲ check-runs・注記を読む(gh api)
  ▼                                              │
GitHub(開発のリポジトリ、非公開) ──ジョブ──▶ Windows の VM(<VM>)
                                               ランナー(ログオン時に run.cmd、対話のセッション)
                                               └─ scripts/gate-windows.ps1
                                                   ビルド → 単体 → エージェントを起動 → サンプル(→ eval・自己試験)
                                                   → 注記(::notice / ::error)・ジョブの要約・runs/gate-windows-*.md
クロス構成(G-3、LAN の中):
  Windows の VM: ホスト ＋ エージェント win(WPF の受付・WinForms の表示)
  Linux の機械(Ubuntu の VM など): エージェント linux(Qt の受付・サーバー・Web の管理画面・データ源、Xvfb の上)
```

## 5. 詳細設計

### 5.1 関門のスクリプト（`scripts/gate-windows.ps1`、作った）

- `-Level quick`: ビルド → `dotnet test` → エージェントを起動（`--no-tray`）→ `run sample/statescope`（バグ無し）→ 止める。約 5 分の見込み。
- `-Level full`: quick ＋ `sample/eval.ps1`（全部の仕込みのバグ）＋ `scripts/selftest.ps1 -NoBuild`。約 20 分の見込み。
- 段ごとに合否・分・要約の 1 行（`result: pass`、`check: N ok, 0 missed` など）を表にし、`runs/gate-windows-<日時>.md` と（Actions の中では）ジョブの要約・注記に書く。画面の値は書かない。
- 始めと終わりに、**このリポジトリのフォルダから起動したプロセスだけ**を止める（ほかの StateScope は止めない）。
- 終了コード: すべて合格で 0、ほかは 1。

### 5.2 ワークフロー（`.github/workflows/windows-gate.yml`、作った）

- きっかけ: `claude/**` への push（quick）と手動（`level` を選ぶ）。夜の full は、動き出してから `schedule` を足すか、VM のタスク スケジューラーで `gate-windows.ps1 -Level full` を流す（§8 Q-4）。
- `if: vars.STATESCOPE_WINDOWS_GATE == 'on'`: 変数を立てるまでジョブは飛ばされる（キューに溜まらない）。
- `runs-on: [self-hosted, windows, statescope-vm]`、`timeout-minutes: 60`、`concurrency` で 1 本ずつ。
- `actions/checkout` は `clean: false`（自己試験のテスター版 `.selftest/` を回をまたいで残す。テスター版を新しくするのは版を確かめた後に手で `selftest.ps1 -Refresh`）。

### 5.3 VM の準備（利用者、1 回）

1. VM の試験用のアカウントで自動サインイン、スリープ・画面のロック・スクリーンセーバーを切る（`sample/lan/README.md` の C-5 と同じ。**リモート デスクトップで入らない**: 切るとセッションがロックになり UIA が働かない）。
2. .NET 10 SDK（ランナーがビルドする）、Git、Python 3（eval・プローブの試験）を入れる。**VM はインターネット（`github.com`・`*.actions.githubusercontent.com`・NuGet）へ出られること**（ランナーは外向きにつなぐ。ホストオンリーだけの VM なら、2 枚目のアダプターに NAT を足す。手順書 `sample/lan/README.md` の A-1 と同じ）。quick だけなら Python は無くてよい。
3. GitHub の開発のリポジトリの Settings → Actions → Runners → New self-hosted runner（Windows x64）の手順で、ランナーを `C:\actions-runner` に入れ、`config.cmd` で登録する。**ラベルに `statescope-vm` を足す**。**サービスにしない**（`config.cmd` の「サービスとして動かすか」に No）。
4. ログオン時に `C:\actions-runner\run.cmd` が起動するよう、スタートアップにショートカットを置く（エージェントの常駐と同じ形）。
5. リポジトリの Settings → Secrets and variables → Actions → Variables に `STATESCOPE_WINDOWS_GATE` = `on`。
6. 確かめ: 何かを `claude/...` に push → 数分で GitHub のコミットに「Windows gate」の結果が付く。クラウドのセッションからは `gh api repos/<owner>/StateScope-dev/commits/<sha>/check-runs` で見える。

### 5.4 クロス構成（G-3、Linux の機械が決まってから）

- `sample/cross/make-defs.ps1`（新設の案）: `sample/statescope` と `extensions/qt/sample/statescope` から `sample/statescope-cross/` を作る。エージェントは `win`（ホストの VM 自身、`127.0.0.1:7700`）と `linux`（Linux の機械のアドレス）。サーバー・データ源・Web の管理画面・Qt の受付を `linux` に、WPF の受付・WinForms の表示を `win` に。Windows のアプリはサーバーに LAN でつなぐ。
- Linux の機械では、エージェントを `scripts/linux-session.sh` の中で常駐させ（Xvfb・D-Bus・AT-SPI）、版を VM のジョブと合わせる（Linux の機械もランナーにすれば、同じワークフローの 2 つのジョブで同じ版を流せる。最初は手で合わせる）。
- 見るもの: OS をまたぐ制約（Qt で登録 → WinForms の表示に 2 秒以内）、時計のずれ（`clock` の記録）、操作の時間の内訳（`latency.ps1`）、証拠の画像（Windows は `PrintWindow`、Linux は 1.56A の X11）。
- 逆向き（ホストを Linux、エージェントを Windows）も同じ定義で `agents:` のアドレスを入れ替えれば流せる。

## 6. デバッグ容易性

- 関門の報告は Markdown 1 枚（段・合否・分・要約）。失敗の段は出力をそのままジョブのログに出す（`runs/` の記録は VM に残り、Git には入れない）。
- クラウドのセッションは注記で「どの段が落ちたか」まで分かる。詳しく見るときは VM の `runs/` を利用者が見る（または A の案で PC のセッションから）。
- ランナーが動いていないときは、ジョブが「待ち」のまま（`timeout` なし）になるので、クラウドのセッションは check-runs の `status: queued` で気づける。

## 7. 安全

- ランナーは**非公開の開発のリポジトリだけ**に登録する（公開のリポジトリの誰かの変更が VM で動かないように）。ワークフローは `push` と手動だけで、外からの pull request では動かない。
- VM は試験用の機械・アカウント。開発 PC の資料・認証は置かない。ランナーの登録の合言葉は登録のときだけ使う（Git に入れない）。
- 関門はエージェントを `127.0.0.1` で待たせる（quick・full）。クロス構成で LAN に開くときは、今の 2 台構成と同じくトークンと `--allow`（ホストのアドレスだけ）。
- ワークフローのファイルは公開のリポジトリに写さない（`docs/publishing.md` §2 の 3）。

## 8. 利用者に決めてほしいこと

| # | 問い | 推奨 | 代案 |
|---|---|---|---|
| Q-1 | Windows の関門の回し方 | **B: VM をセルフホストのランナーに**（§5.3 を VM で 1 回） | A: PC のセッションで手で / C: GitHub のホストのランナー |
| Q-2 | クロス構成の Linux の機械 | **開発 PC の上の Ubuntu 24.04 の VM**（ブリッジ。クラウドと同じ apt の一覧で作れる） | WSL2（ミラーのネットワーク）/ Fedora 44 の PC（L-4 と兼ねる。Wayland の扱いが先に要る） |
| Q-3 | VM のアドレス | 挙げられたアドレスが LAN の範囲（`192.168.x.x`）の書き違いか確かめる（ブリッジなら、ルーターで固定） | ホストオンリーの `192.168.56.x` のまま |
| Q-4 | push ごとの関門の重さ | **push は quick（約 5 分）、full（eval・自己試験、約 20 分）は夜に VM のタスク スケジューラー** | push ごとに full |

> **2026-12-13 の利用者の決定**: Q-1 は **B（VM をセルフホストのランナーに。ランナーを入れる作業は利用者が行う）**、Q-3 は**挙げたアドレスのまま**（意図した番号）、Q-4 は**まず quick だけで試す**（full・夜の運用は後）。Q-2（クロスの Linux の機械）は後で。試すのは次の機会。

決まったら: §5.3 を利用者が VM で → クラウドのセッションから push して G-1 を確かめる → 1.51A〜1.56A の Windows の関門の結果を plan.md に書く → Q-2 の機械でクロス構成（§5.4）。

## 9. 採った方法: 開発 PC から VM と一緒に確かめる（1.58A）

**流れ**: クラウドのセッションが版を作って push → 利用者が必要なときに、開発 PC のリポジトリのフォルダで次の 1 行 → 終わると要約がクリップボードに入るので、クラウドのセッションに貼る（セッションは plan.md の「版ごとの関門の結果」に書く）。

```powershell
powershell -ExecutionPolicy Bypass -File sample\lan\gate-lan.ps1 -Vm <VM のアドレス> -Pc <PC のアドレス> -Branch <作業のブランチ>
```

| 段 | 中身 | 使うもの |
|---|---|---|
| 0 | ブランチを取ってきて切り替える（手元に変更があれば止まる） | git |
| 1 | PC 1 台の quick: ビルド → 単体 → サンプルの全シナリオ | `scripts/gate-windows.ps1 -Level quick` |
| 2 | VM の配布物を新しくする: 配布物を作って VirtualBox の共有フォルダ `ss` に置く → **VM で 1 行**（クリップボードに写す）→ Enter | `sample/lan/vm-push.ps1 -Build`、VM で `vm-update.ps1` |
| 3 | 2 台構成の定義を作り直す → VM のエージェントに届くのを最大 60 秒待つ | `sample/lan/make-defs.ps1`、`Test-NetConnection` |
| 4 | 2 台構成のサンプルの全シナリオ（PC のエージェントはこのスクリプトが起動・停止）。**VM のエージェントの版がこの版と違えば不合格** | `run sample/statescope-lan` |
| 5 | 報告 `runs/gate-lan-<日時>.md`（Git の対象外）と、貼るための要約（段・合否・要約の 1 行。画面の値は入らない） | — |

- **版の食い違いの検出（製品の改善、1.58A）**: ホストがエージェントの版（hello の `version`）を記録の `preflight` に書き、ホストと違えば `agent vm: warning: the agent runs …, this host is …` と出す（spec 06 §6.1）。VM の配布物の替え忘れで「古い版の結果」を新しい版の合格と取り違えないため。
- **手の作業は VM での 1 行だけ**（VM の中で `vm-update.ps1` を流す。ほかのアプリを止めず、配布物から起動したものだけ止めて置き換え、エージェントを起動し直す）。VM の中を PC から遠隔で動かす仕組み（WinRM など）は足さない（VM に入口を増やさない）。VM が同じ版のままでよいときは `-SkipVmUpdate`。
- **前提**: `sample/lan/README.md` の A〜C（ネットワーク、トークン、ファイアウォール、VM のログオン時のエージェント、共有フォルダ `ss`）が済んでいること（利用者によると当初の環境が残っている）。PC のトレイのエージェント（B-6）はこのスクリプトが止める（ビルドのため）。終わったら必要なら起動し直す。
- **確かめていないこと**: このスクリプトは Linux の PowerShell 7 で構文を確かめただけ。最初に PC で流すときは、段 2 の後に VM の `C:\StateScope\BUILD-INFO.txt` が新しい版になったこと、段 4 で警告が出ないことを見る。
- **クロス構成（Linux × Windows）**: §5.4 のまま（Linux の機械が決まってから）。この方法なら、Linux の機械も LAN の中に置けば、同じスクリプトに Linux のエージェントを足す形で広げられる。

> **2026-12-13 続き（結果と決定）**: 1.58F で `gate-lan.ps1` が最後まで通った（VM の配布物の更新、2 台構成のサンプル 11 本すべて合格、配布物の検査 ok。1.58E では `crop-large` が 1 回だけ要確認、流し直しで合格）。利用者の決定: **今後の開発の流れは「Windows での確認が要るときに、この VM での確認を入れる」**。手元の PC はほかの作業に使うので、**PC 1 台の段は既定で流さない**（1.59A、`-WithPc` で足す）。取り決めは CLAUDE.md の Conventions に書いた。
