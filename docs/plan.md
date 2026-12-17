# plan.md — 進捗と再開ポイント

セッション間の引き継ぎはこのファイルで行う。会話履歴には頼らない。
第一版の振る舞いの正は [spec/](spec/README.md)。決定の根拠は [requirements-decisions.md](requirements-decisions.md)、版の履歴は [Version.md](Version.md)。
このファイルの順: 現在のステップ → 次の作業 → 動かし方 → 確かめていないこと → 仮案の一覧（代案と確定の条件）→ 作業上の注意 → 実施済みの履歴（版ごと、新しい順）。**設計・仕組みの決定はこのファイルではなく [spec/](spec/README.md) に書き、制作は仕様書を基に進める。**

## 現在のステップ

**1.61B — 自己試験の `lang` の要確認を直した（2026-12-17、手元の PC）**。1.61A の full の関門で自己試験だけ要確認 → `selftest/statescope/model/desktop.yaml` に `undefinedSettle: 1s`（Version.md の行、selftest/README）。あわせて `review` が手元の過去の記録に頼っていたのを直した。テスター版を 1.61A で作り直した。関門の結果（1.61B の作業ツリー、PC 1 台）: build・unit・sample・eval（16 ok）は `gate-windows.ps1 -Level full` で合格し、その回の自己試験は `review` で不合格 → 定義を直して `selftest.ps1` だけ流し直して 7/7 合格。2 台構成は流していない。**未確認の点**: デスクトップ画面の「止める」で中断した実行には `verdicts.json` と `run.end` が残らない（仕分けの画面は「判定が無い」と出る）。意図した動きかは次に確かめる。**次: 公開側への反映（publishing.md §2。統合運用のセッションが受け持つ）**。版のコミット後は `scripts/selftest.ps1 -Refresh` を忘れない。

**1.61A — ステップの確認 `check:`（スクリプトで合否を決める）**（2026-12-16、クラウド。利用者の依頼「規定の操作の後にスクリプトを実行して、結果が True なら OK とするなど」→ 推奨の進め方で）。`check: { command, pass: exit0 | "true", within, every, env }`。実行はホストだけ（`commands` の `run`）、記録 `check`、判定は記録から（不合格 `check-failed`・決められない = 中断）[仮案-91]。見本の `register` に PowerShell の確認（`checks/ticket-stored.ps1`）。単体テスト 325 合格（Linux）。**Windows の関門が未実施**: `gate-lan.ps1 -Branch claude/dazzling-archimedes-6asx88 -WithPc`（PC 1 台の段で sample の `register` が PowerShell の確認ごと合格するか、自己試験の `desktop-run`・`desktop-fail-stop` が見本の変更で崩れないか、LAN の sample で `checks/` が写されるか）。結果をこの表（版ごとの関門の結果）に書く。

**1.60A — 定義の索引に giveUpAfter・stopOnFailure**（2026-12-13）。追跡の台帳の道具の照合の改善のサイクル 2 回目（StateScope の履歴の回帰: selftest/README の「拡充の効果」「関門の穴埋め」の表を正解に）で、道具の変更を「その機能を使うシナリオ」に絞るのに要った。到達の `giveUpAfter`（無ければモデルの `settings.reachGiveUpAfter`）、シナリオの `stopOnFailure`（書いたときだけ）。単体テスト（Linux）全部合格。Windows の関門は流していない（Core の索引の出力だけの変更）。

**1.59A — Windows の確認を開発の流れに（2026-12-13）**。1.58F の結果（利用者の PC と VM）: **all passed** — VM package pass、**LAN sample: 11 本すべて合格**（`crop-large` も合格。1.58E の 1 回の要確認は再現せず。中身は見ていない。また出たら指摘の 1 行が要約に出る）、package scan ok。利用者の決定: Windows での確認が要るときに VM での確認（`gate-lan.ps1`）を入れる。PC 1 台の段は既定で流さない（`-WithPc` で足す）。CLAUDE.md の Conventions に取り決め（クラウドのセッションは作業のブランチを push → 利用者に gate-lan を頼む → 貼られた要約をこの plan の「版ごとの関門の結果」に）。
**次: [次ステップの進め方の整理（1.59A の後）](proposals/next-steps-after-1.59A-2026-12-13.md)。推奨: 段 1 = Windows の full の関門（利用者の PC）＋ 見直しの小さな直し 2 つ → 段 2 = 公開 1.50A〜1.59A → 段 3 = 追跡の台帳の道具の側の連携の製品化を大きな画面の読み取りより先に → 段 4 = Fedora・クロス構成。利用者の決定待ち（整理の §4）。**

**1.58F — 2 台構成の関門が初めて最後まで通った（利用者の PC と VM、2026-12-13）**。1.58E の結果: **VM package pass**（配布物を共有フォルダへ・VM で置き換え）、**LAN sample: 11 本中 10 本合格、`crop-large` が要確認**（結果は needsreview）、package scan: 8 件。直したこと: (1) scan の 8 件は .NET 10 SDK の apphost に入った Microsoft のビルド機の pdb のパス `C:\a\_work\…`（自分たちのでない）→ `deploy/scan.py` の許可に足した。(2) `gate-lan.ps1` が途中の指摘のあるシナリオの結果の行を拾えず要約から抜けていた → 拾い、最初の指摘を添える。**まだ分からないこと: `crop-large` の要確認の中身**（VM の切り出し端末に 1600x1200 の画像を 2 回送る。LAN を通る転送の時間か、VM の画面の途中の状態の可能性）。
（→ 1.58F で all passed。1.59A の段落）

**1.58E — 配布物の検査で VM の確認を止めない**（2026-12-13）。1.58D の結果: `vm-push.ps1 failed: scan found personal or environment data in …StateScope-1.58D-win-x64`（`deploy/build.ps1` の最後の `scan.py`）。何が見つかったか（scan の PROBLEMS の行）はまだ見ていない。VM に渡すだけの配布物なので、`gate-lan.ps1` は `vm-push.ps1 -Build -NoScan` で作り、検査は最後の段 `package scan` として流して、見つかった行（値は `<term>` で伏せる）を要約・報告に出す。**見つかったもの自体は配布の前に直す**（scan の候補: その PC のユーザー名・マシン名・ホームフォルダ・Git の名前とメールの文字、自分の exe・dll の中の pdb のパス）。
（→ 1.58F で続き）

**1.58D — 2 台構成の関門: VM の配布物の段の失敗の理由を出す**（2026-12-13）。1.58C で流し直した結果: **PC 1 台の段は全部合格（build・unit・sample。PC の Windows で初めて通った）**、次の `VM package` で `vm-push.ps1 failed`（理由なし）。`gate-lan.ps1` が子のスクリプトの最初の誤りの行を要約に、最後の 30 行を報告に残すようにした。vm-push の落ちうる所: 配布物の作成（`deploy/build.ps1`: Release のビルド、python が無い〔終了コード 2〕、scan が個人・環境の情報を見つけた）、VirtualBox（`VBoxManage` が無い、動いている VM が 1 台でない、VM に共有フォルダ `ss` が無い、共有フォルダの場所が無い）、robocopy。
（→ 1.58E で続き）

**1.58C — `gate-windows.ps1` の null の不具合**（2026-12-13）。1.58B で流し直した要約: `build pass; script FAIL: null 値の式ではメソッドを呼び出せません`。原因: 段の要約の行が出力に無いと `$line` が null のまま `.Trim()`（Windows の `dotnet build -v q` は要約の行を出さない）。直す前の版で同じ結果を再現し、直した版で単体テストの段まで進むことを Linux の PowerShell 7 で確かめた。
（→ 1.58D で続き。PC 1 台の段は合格）

**1.58B — 2 台構成の関門のスクリプトの修正**（2026-12-13）。利用者が PC で `gate-lan.ps1` を初めて流し、`PC quick | FAIL` で中身なし・後の段なしで終わった（報告 `runs\gate-lan-20261213-134043.md`、PC の中だけ）。原因の候補: `gate-windows.ps1` が報告を書く前に止まった。(1) ビルドの段が落ちると ValidateSet 付きの `$Level` に `"stop"` を入れて例外（PowerShell 7 で再現）、(2) Windows PowerShell 5.1 の「`$ErrorActionPreference = Stop` ＋ `2>&1` で外部のコマンドの標準エラーの 1 行で止まる」。両方を直し、止まっても報告を書く・落ちた段の出力の最後の 40 行を報告に・要約に落ちた段の 1 行を添える形に。Linux の PowerShell 7 で、成功の段と失敗の段（`statescope.exe` が無い）の報告と要約の作り方を確かめた。**そもそもビルド（または後の段）がなぜ落ちたかはまだ分からない**: 利用者の PC で流し直した要約に出る。
（→ 1.58C で続き）

**1.58A — クラウドで作った版を手元の PC と VM で確かめる**（2026-12-13、利用者の方針の変更「Windows での確認は、Claude のセッションでの製作を受けて、必要なときに手元の開発 PC から VM を使って起動する。当初の PC−VM の環境は残っている」）。[検証環境の検討](proposals/verification-env-2026-12-13.md) §9。`sample/lan/gate-lan.ps1`（ブランチを取ってくる → PC 1 台の quick〔`scripts/gate-windows.ps1`〕→ 配布物を共有フォルダに置き VM で 1 行 → 2 台構成のサンプル → 報告と、クラウドに貼る要約をクリップボードに）、手順書 `sample/lan/README.md` D6。ホストの改善: エージェントの版を `preflight` に書き、ホストと違えば警告（spec 06 §6.1、ガイド ja / en。gate-lan はこの警告で不合格）。セルフホストのランナーのワークフローは消した。関門（Linux）: 単体 **309 全部合格**（`AgentVersionTests`）、Linux のサンプル 2/2（`preflight` に `version` が入ることを見た）。**PowerShell のスクリプトは Linux の PowerShell 7 で構文だけ**（PC と VM では未確認）。
**次: 利用者が次の機会に PC で `gate-lan.ps1 -Branch claude/dazzling-archimedes-6asx88` を流し、要約をクラウドのセッションに貼る → 1.51A〜1.58A の Windows の関門の結果をここに書く。段 4 = L-4（Fedora 44、利用者）。**

**1.57A — AT-SPI の読み取りを幅優先・並列に、Qt Quick のダイアログ、id の無い Qt**（2026-12-13、利用者の決定「1.57A は推奨どおりの範囲で」= [S-16 の結果](../prototype/review/spike-S-16-2026-12-13.md) §4）。(1) `AtspiBus.SnapshotAsync` を幅優先・段ごとに並べて投げる形に（**取り逃しの修正**: 1,000 行の表の後ろの要素が見つかる。製品の写しで測り直し: 100 要素 16 ms・500 要素 70 ms・2,000 要素 711 ms・表 1,000 行 297 ms）。(2) `Ax.Windows`: 主ウィンドウの中の表示中の DIALOG / ALERT（一番外側）もダイアログにし、その枝を主ウィンドウの写しから外す（外すものが無ければ写し直さない。見直しで足した）。(3) `docs/tailoring.md` に id の無い Qt（`name:`・`setAccessibleName`。atspi の `path:` は id に当てるので使えない）、Qt Quick、大きな画面の注意。spec 03 §3.1.5（[仮案-88] の確かめの経過）、README（ja / en）、CLAUDE.md。関門（Linux）: 単体 **308 全部合格**（`Qt_quick_dialogs_inside_the_main_window_are_dialogs`）、Linux のサンプル 2/2、Qt のサンプル 3/3、**Qt の eval: バグ無し 3/3・4 つのバグを検出・誤検出なし**、`notice-loop` の答え（3 回目で指摘）も同じ。**QML の確かめ**（`prototype/S16-LinuxScale/statescope-qml`、製品のエージェント）: 入力 → 登録 → `Dialog` を `in: Notice` の `OK` で閉じる → 合格。1.56A の `AxTree` に戻すと `dialog was (none)` で不合格になることも確かめた。Windows の関門は流していない（Windows の側の変更なし）。**残り**: 2,000 要素で約 0.7 秒（要素の使い回しを AT-SPI のイベントで写し直す仕組みと一緒に）、GTK4、Qt の `AccessibleId` がどの版から出るか。
（ランナーの案は 1.58A で方針を変えて採らなかった。上の段落）


**動作確認の環境の拡張の検討（2026-12-13、利用者の依頼「段 3 が終わったら、動作確認環境の拡張を検討して。開発 PC の上の VM〔当初のアドレス〕を活用する案を考えて試して。Linux と Windows のクロス環境でも」）**: [検討](proposals/verification-env-2026-12-13.md)。試した: このクラウドのセッションから VM（挙げられたアドレスと、LAN の範囲に直したもの）には届かない（即座に接続拒否）。リモート コントロールの開発 PC のフォルダもクラウドのセッションには出ていない。GitHub の check-runs・注記はこのセッションから読める（Actions の実行・ランナーの API は通らない）。推奨: **VM を GitHub Actions のセルフホストのランナーに**（外向きだけ。push で Windows の関門 → クラウドが check-runs で読む）。クロス構成は LAN の中（ホストと Windows のエージェントは VM、Linux のエージェントは開発 PC の上の Ubuntu の VM を推奨）。作ったもの（**VM では未確認**）: `scripts/gate-windows.ps1`（quick: ビルド・単体・サンプル、full: ＋eval・自己試験。報告の Markdown と注記）、`.github/workflows/windows-gate.yml`（`vars.STATESCOPE_WINDOWS_GATE == 'on'` のときだけ。公開のリポジトリには写さない: `docs/publishing.md` §2 の 3）。PowerShell 7（Linux）で構文だけ確かめた。
（その後、方針を変えて 1.58A の方法に。上の段落）


**段 3: 試作 S-16 — Qt Quick・C++ の Qt・大きな画面の読み取り**（2026-12-13、[次のステップの検討](proposals/next-steps-2026-12-13.md)の段 3。利用者の依頼「段 3 を始めて」。製品のコードは変えていない）。[結果](../prototype/review/spike-S-16-2026-12-13.md)、`prototype/S16-LinuxScale/`。(1) 今の木の写し（`AtspiBus.SnapshotAsync`）は 100 要素 50 ms・500 要素 244 ms・2,000 要素 1.3 秒（周期 100 ms に収まるのは 150 要素ほどまで）。**不具合: 深さ優先なので、表 1,000 行の画面で上限 3,000 をスクロールの外のセルが使い切り、表の後ろのボタンを取り逃す**。幅優先・段ごとに並べて投げる写しで 13 / 95 / 714 ms、表でも取り逃さない。見つけた要素の使い回しは 1 ms 未満だが、まだ無い要素の出現が写し直すまで分からない。(2) Qt Quick: `objectName` は Widgets と同じ経路の形で出る（押す・入れる・チェックは合格）。**QML の `Dialog` は主ウィンドウの中に役割 DIALOG で出るので、今はダイアログと見なされない**。ListView は木に出ず項目だけ（id は型の名前）、閉じた ComboBox は項目が無い。(3) C++ の Qt 6.4.2（apt）: **accessible id がすべて空**（`name:` で当てるしかない。名前での押す・`QMessageBox` は ALERT で合格）。`Collection` は無い。**1.57A の推奨**（結果の §4）: 幅優先・並べて投げる写し（取り逃しの修正を含む）、主ウィンドウの中の DIALOG / ALERT をダイアログに、id の無い Qt の書き方を `docs/tailoring.md` に。要素の使い回しは AT-SPI のイベントで写し直す仕組みと一緒に後で。
（1.57A は利用者の決定どおり入れた）

**1.56A — Linux（X11）の証拠の画像**（2026-12-13、[次のステップの検討](proposals/next-steps-2026-12-13.md)の段 2。利用者の依頼「段 2 を始めて」）。先に試作 S-15（[結果](../prototype/review/spike-S-15-2026-12-13.md)、`prototype/S15-LinuxCapture/`）: libxcb の P/Invoke で、PySide6 の 2 つの窓・お知らせ・開いたコンボの一覧を `_NET_WM_PID` で見分けて撮れた。窓そのものから撮ると隠れた部分が黒（Xvfb の `+bs` でも同じ）、ルートの同じ範囲からは見えているとおり。→ 製品: エージェントの `X11Capture`（Linux の TFM だけ）、Core の `Imaging/`（`Png`・`Pixels`・`CaptureSource`。基本はルート、対象でない窓が上に重なる窓だけ窓そのもの、[仮案-90]）、`AtspiAdapter.ScreenshotAsync`、ホストの証拠の対象に `atspi` を足した（それまで atspi の端末は画像も要素ツリーも撮っていなかった）。表示・libxcb が無い・扱えない画素・対象の窓が X11 に無い（Wayland）ときは画像なしで理由をログに 1 回。spec 03 §3.1.5・06 §6.3・§6.6・09、SECURITY.md（ja / en）、README（ja / en）、`docs/tailoring.md`、CLAUDE.md。関門（Linux）: 単体 **307 全部合格**（`ImagingTests` 7 件）、Linux のサンプル 2/2、**Qt のサンプル 3/3**、**Qt の eval: バグ無し 3/3、4 つのバグを検出・誤検出なし**、`flash-dialog` で受付端末の画像 2 枚（お知らせと、それが重なった受付の画面）と要素ツリーが撮れ report.html に出た（目で見て正しい）。Windows の関門は流していない（Windows の側の変更は、ホストの証拠の対象に atspi を足した 1 行だけ）。**確かめていないこと**: ウィンドウマネージャー・コンポジターのある X11 のデスクトップ、Xwayland（L-4）、対象でない窓が重なる形（規則は単体テストだけ）、深さ 24 以外の画面。見直しで気づいたこと（変えていない）: `check` と MCP の `check_screen` の既定の端末、`sync` の並行の操作の検証が uia / web だけで、atspi を入れていない（atspi でも動くかは未確認なので、別に確かめてから）。
（段 3 の試作 S-16 は済み、下の段落）

**1.55A — シナリオ別の網羅（V-1）と、定義のキーの使われ方の点検（S-1）**（2026-12-13、[次のステップの検討](proposals/next-steps-2026-12-13.md)の段 1。利用者が §10 Q-1〜Q-3 を推奨どおりに決めた）。`coverage.json` に `scenarios`（シナリオの ID → 通った状態 `端末.状態`・遷移 `端末: A -> B`・制約のきっかけ・出来事 `端末.出来事`。1 回以上のものだけ、[仮案-89]）。Core の `Coverage.Compute`（記録の位置でシナリオに割り当てる、判定と同じ区切り）と `Judge.EventCounts`（判定と同じ出来事の見分け）。CLI の要約・report.html は変えない（`rejudge` は `coverage.json` を書き直さない）。`scripts/definition_key_usage.py`: `statescope schema` の JSON Schema から書けるキーを列挙し（同じ形の型の同じ名前のキーは 1 つの書き方にまとめる）、回帰の定義（`sample/`・`selftest/`・`extensions/*/sample/`、`runs/` の写しは除く）で使っているかを数える。**今の数: 書き方 258（856 か所）のうち使っている 154・単体テストだけ 73・どこにも無い 31**（例: シナリオの `continueOnFailure`・`onlyIn`・`do.goto`・`do.reload`、ダイアログの扱いの `allow` / `off`、`settings.transientSettle`）。PyYAML の `on:` を真偽にしないよう YAML 1.2 寄りで読む。spec 06 §6.1 の 6・§6.6、ガイド（ja / en の記録の表）、README・CLAUDE.md の状態の行。関門（Linux）: 単体 **300 全部合格**（`Coverage_per_scenario_…` を足した）、Linux のサンプル 2/2 合格（`admin-send-image` だけに `jobs.Open` と出来事 `server.imageSent`、制約のきっかけ 1）。Qt のサンプル・eval はこの版では流していない（エージェント・アダプタは変えていない）。Windows の関門は流していない。**連携の確かめ**: 連携の試作に `scenarios` を読む数行を足し、**2 本を流した記録 1 つだけ**で、前に 1 本だけの実行を足して出した結論（`POST /api/jobs` の変更で「シナリオなし」は `jobs.Saved`・`jobs.Canceled` の 2 つだけ）と同じ結果が出た。**見直しで分かったこと（変えていない）**: 判定の制約のきっかけ（`enters`）は、前のシナリオから持ち越した状態をシナリオの初めの「入った」と数える（単体テストで、持ち越した `Done` が次のシナリオで `done shows` のきっかけ 1 になった）。シナリオ別の網羅は判定の数をそのまま写すので同じ数になる。実際の実行ではシナリオの間に対象を起動し直すので起きにくいが、判定の変更になるので直すかは別に決める。
（次の段 2 は 1.56A で済み）

**1.53A〜1.54A — Linux のプローブと、atspi の端末のダイアログの扱い**（2026-12-13、利用者の依頼「次ステップの作業を進めて」= 1.52A の次の作業）。1.53A: エージェントのプローブの受け口を Linux でも（Unix ソケット `CoreFxPipe_<名前>`、`SO_PEERCRED`、`STATESCOPE_PROBE_SOCKET`）、3 つのプローブの規則を Windows と Linux に、atspi はプローブの画面・値を優先・命令も可。1.54A: `dialogs:` を atspi に（ダイアログの中の要素を探す・wait の延長）。spec 02・03 §3.3・§3.1.5・04・09、SECURITY.md、プローブの説明、`extensions/qt`（受付端末に Python のプローブ・バグ `notice-loop`・`dialogs:`）。関門（Linux で流せる分）: 単体 **299 全部合格**、**Python のプローブの試験 6 件・Node の試験が Linux で合格**（往復の試験が Linux でも流れるようにした）、Linux のサンプル 2/2、**Qt のサンプル 3/3**（プローブの出来事の制約も成り立った）、**Qt の eval: バグ無し 3/3、crash-input・flash-dialog・double-register・notice-loop をすべて検出、誤検出なし**、`max: 10` の写しで答え続けて合格（答えが 3 回、記録の `handler`）。**Windows の関門は流していない**（Windows の側の変更: プローブの規則の引数の名前、検証の文、dialogs の検証。Windows のプローブの動きは同じはず）。**確かめていないこと**: C# の SDK のプローブを Linux のエージェントにつなぐこと（同じ .NET の名前付きパイプなので動く見込み。Linux で動く C# の対象が無い）、Node のプローブを実際の対象から（試験だけ）。
（次の作業は [次のステップの検討](proposals/next-steps-2026-12-13.md) にまとめた。段 1 は 1.55A で済み）

**1.52A — Linux の Qt の画面を読み・操作する `adapter: atspi`（L-2）と、別モジュール `extensions/qt`（L-3）**（2026-12-13、利用者の依頼「次の作業を進めて」= 1.51A の次の作業）。`AtspiAdapter` / `AtspiBus`（Linux の TFM だけ、Tmds.DBus.Protocol 0.95.2・MIT）、判断は Core の `Accessibility/AxTree`（spec 03 §3.1.5、[仮案-88]）。定義の検証に `atspi`（`launch.path` 必須、`in`・`all`・ダイアログの `text` を許す）。`extensions/qt/`（Qt の受付・呼出表示端末〔PySide6、同梱しない〕、定義とシナリオ 3 本、`run.sh`・`eval.sh`、README の先頭に依存のライセンス）。`scripts/linux-session.sh`。THIRD-PARTY-NOTICES に Tmds.DBus.Protocol（MIT）。CLAUDE.md の依存の決まりと `docs/publishing.md` に別モジュールの決まり。**作業はクラウドのセッション（Linux）、ブランチ `claude/dazzling-archimedes-6asx88`**。関門（Linux で流せる分）: 単体 **299 全部合格**（`AtspiTreeTests` 6 件、検証の文の変わった 3 件を直した）、Linux のサンプル `statescope-linux` 2/2 合格（1.51A のまま）、**Qt のサンプル `extensions/qt/sample` 3/3 合格**、**Qt の eval: バグ無し 3/3 合格、crash-input → name-hash、flash-dialog・double-register → 3 本とも不合格（見逃し・誤検出なし）**。**Windows の関門は流していない**（エージェントの Windows の TFM には AT-SPI の部品を入れない。Windows の側の変更は検証の文と index の implicit id だけ）。見直しで直したこと: Linux のエージェントが SIGTERM で終わらず、起動した対象も残っていた（Kestrel の仕組みが既定の終了を取り消す → `PosixSignalRegistration` で受ける）、`eval.sh` が途中で指摘の出たシナリオの結果の行（`sc: fail`）を読めず空欄を「合格でない」に数えていた（読めないのは失敗に数えるように）。
**次: L-4（Fedora 44 の実機。利用者の決定で、仕上がりが進んでから）の前に、Linux の残り: プローブ（Linux のパイプ = Unix ソケットと SO_PEERCRED）、ダイアログの扱い（`dialogs:`）、証拠のスクリーンショット（X11 は xwd）、要素の使い回し・大きな画面の速さ、C++ の Qt・Qt Quick の確かめ。** 追跡の台帳の道具との連携は、Qt の端末の定義でも索引が使える（`export --index` は adapter に依らない）。

**1.51A — Linux でエージェントが動く（Linux 対応 L-1）**（2026-12-13、利用者の決定「Linux は初回は Qt 対応で。MIT から変わるので連携用の別モジュールをプラグインとして入れる形が良いか。Fedora 44 での確認はある程度仕上がってから。ほかは推奨案で」）。エージェントを `net10.0-windows` / `net10.0` の 2 つに、Linux はトレイ・プローブのパイプ・`--keep-awake` なし、SIGTERM・`/proc`。`browser: chromium`（`STATESCOPE_CHROMIUM`）。ホストのコマンドは Windows 以外 `/bin/sh -c`。事前診断の画面の確認は画面を読む端末のあるエージェントだけ（`Runner.NeedsDesktop`）。`sample/statescope-linux/`（サーバー・db・jobs・Web の管理画面、シナリオ 2 本）。spec 02 §2.3・04・07・09、SECURITY.md、手順書（ja / en）、AI の手引き、sample/README。**作業はクラウドのセッション（Linux）、ブランチ `claude/dazzling-archimedes-6asx88`**。関門（Linux で流せる分）: 単体 **293 全部合格**（Linux。Windows 専用だった 2 件を OS で分けた。`LinuxPreflightTests` 1 件を足した）、**Linux のサンプル 3 回とも 2/2 合格**（`runs/20261212-223417`・`223434`・`223444`、JUnit も書けた）、期待を `J0002` に変えた写しは不合格（`last.job was "J0001"`）。エージェントは両方の TFM でビルドが通る（Windows の側は Linux の上で `EnableWindowsTargeting` でビルドしただけ）。**Windows の関門（自己試験・Windows のサンプル・eval）は流していない**（Windows の PC が要る。変えたのは OS で分けた条件・シェルの選び方・事前診断で、Windows の上の動きは同じはず。`deploy/build.ps1` と `selftest.ps1` にエージェントの `-f net10.0-windows` を足した）。見直しで直したこと: `status` の `os` が Windows 以外を全部 `linux` と返していた、構成の途中で失敗した端末を片付けるときの例外（`Thread has not been started`、前の失敗の残りで次の構成も失敗していた）。
**Qt の確かめ S-14**（同日）: PySide6（Qt 6.12）の画面を AT-SPI で読み・押し・入れ・ダイアログまで、C# から 3 回とも合格（[結果](../prototype/review/spike-S-14-2026-12-13.md)）。Qt の accessible id は `objectName` の経路（最後の区切りで当てる）、押す操作の名前は `Press`、役割は数で比べる（`GetRoleName` は道具の文字）。**ライセンス**: 読み・押すのに Qt のコードは要らない（D-Bus だけ）ので本体は MIT のまま。Qt を使う部分（Linux のサンプルの Qt の端末、将来の Qt の中のプローブ）を本体の外の別モジュール `extensions/qt/` に置く（[検討](proposals/linux-support-2026-12-13.md) §9、[仮案-87]）。**次: L-2（`atspi` のアダプタ）と L-3（`extensions/qt` の Qt の受付端末・Linux のサンプルの関門）**。Fedora 44 は仕上がりが進んでから（利用者の決定）。

**1.50A — 定義の索引の書き出し `export --index`**（2026-12-13、利用者の決定「追跡の台帳の道具との連携: 過不足の点検は追跡の台帳の道具、StateScope に `export --index` を足す」。検討は追跡の台帳の道具の側の文書）。`statescope export <defs> --index [--out file]` → `statescope-index/1`（spec 04 §4.5.1、[仮案-86]）。Core の `DefinitionIndex`（純粋関数）、`DefinitionIndexTests` 6 件。**Linux の対象への拡張の検討**（同日、利用者の依頼「Linux アプリにも使えるように。Fedora 44 の PC があるが、クラウドセッションで拡張〜動作確認のサイクルを回したい」。コードは変えていない）: [検討](proposals/linux-support-2026-12-13.md)、試作 S-13（[結果](../prototype/review/spike-S-13-2026-12-13.md)）: クラウドのコンテナで GTK のアプリを Xvfb＋AT-SPI で読み・押せた（Python と C#〔Tmds.DBus.Protocol、MIT〕、3 回とも合格、合成の入力なし）。案: エージェントを OS に依らない本体と Windows の部品に分け、`atspi` のアダプタを足す（L-1〜L-4）。**次: 利用者が検討の §8 Q-1〜Q-4 を決める**（推奨: L-1 から、Linux のサンプルは Avalonia を S-14 で確かめてから）。**作業はクラウドのセッション（Linux）で、ブランチ `claude/dazzling-archimedes-6asx88`**。あわせて索引に http のデータ源の URL のパス（`http.urlPath`）を足した（連携の試作でデータ源をサーバーの API に結ぶのに要った）。関門: 単体 292 中 290 合格（Linux。落ちた 2 件 `TriageTests.Fake_ai_command…`・`NightlyTests.Compute_writes…` は `cmd.exe` を使う Windows 専用のテストで、変更前の 1.49A でも Linux では同じく落ちる）、**自己試験・サンプルの実行は流していない**（Windows のエージェントが要る。この変更は CLI のコマンドの追加だけで、実行・判定・アダプタは変えていない）。

**1.49A — 埋め込みブラウザー（WebView2）の画面の操作**（2026-12-13、利用者の決定「StateScope を直す」）。WPF + WebView2 + React のアプリを uia の端末で試し、読めるが押せない（Web の部分の要素は子のプロセス `msedgewebview2` のもの）と分かったので、操作してよい要素を対象のプロセスの子孫にも広げた（spec 03 §3.1.4、[仮案-85]）。そのアプリの 4 シナリオ・12 状態が 2 回続けて合格、わざと入れた不具合で失敗することも確かめた。関門: 単体 286 合格、自己試験 5/7（`lang`・`live` は以前からの「画面 `-` の 0.5 秒」の要確認、`desktop` を読むのはテスター版なので今回の変更の外）、サンプル全合格。**コミット済み（263d691、開発のリポジトリへプッシュ済み。公開 a9e3b49 に反映、公開側の CI 成功）**。テスターを 263d691（1.49A）に更新し、自己試験は 6/7（`lang` だけ要確認、画面が `-` の 0.6 秒の同じ揺らぎ。`runs/20261213-011302`）。

**1.48A — 次のステップの段 3: 操作の記録からシナリオの下書き**（2026-12-12、利用者の決定「推奨案で進めて」: `observe` に下書きの書き出しを足す、WPF・WinForms から）。`observe --draft [名前]` でエージェントが uia の端末の人の操作を聞くだけで記録（`OperationRecorder`、記録の `operation`）、Core の `OperationRules`（[仮案-83]）・`Drafter`（[仮案-84]）が実行のフォルダに `draft.yaml` を書く。`statescope draft <runDir>` で作り直し。spec 06 §6.8 ほか。試しで 2 つ直した: 押すと消える WPF のボタンは Invoked の送り主が窓になる（直前のフォーカスで補う）、状態の変化が操作の通知より先に届く（区間を 300 ms 前へ）。サンプルを UIA で動かした下書きが、写しの定義でそのまま合格。S-12 の WinForms の画面でも製品のエージェントで全部の操作が下書きになった。関門は下の表の 1.48A の行。**コミット済み（63b80a6、試作 S-12 のファイルも含む。プッシュしていない）**。テスターを 63b80a6（1.48A）に更新し、自己試験は 6/7（`lang` だけ要確認、画面が `-` の 0.5 秒の同じ揺らぎ。`runs/20261212-233356`）。

**試作 S-12（操作の記録、段 3 の前半）**（2026-12-12、利用者の依頼「コミットして、次に進めて」）: [結果](../prototype/review/spike-S-12-2026-12-12.md)。手での操作（B-1・B-2、利用者が操作）で、**WPF も WinForms も、聞くだけで操作したもの全部が余分なく下書きになった**。WinForms のボタンは名前の変化のイベント（マウス・Space・Enter・Invoke のどれでも出る）で取れるので、マウスのフックは要らない。ダイアログはどのボタンで閉じたかも多くの場合分かる（Enter / Esc は区別できない）。製品では解決を対象のプロセスごとに分ける。Web と、ほかの作り方（WinUI・Java など）は未確認。**次は利用者が G-1 の範囲を決める**（推奨: `observe` に下書きの書き出しを足す、WPF・WinForms から）。コードの本体は変えていない。**未コミット**。

**1.47A — 次のステップの段 2: 夜間の運用**（2026-12-12、利用者の決定: 通知の送り先は「コマンドに渡す」）。**F-1** 履歴と比べる（同じ `runs/` のシステム名と `labels` が同じ過去の実行と、新しい・再発・続いている・直った、[仮案-82]）、**F-2** 既知の不具合 `known.yaml`（印だけで判定は変えない。合格でないシナリオの指摘がすべて既知なら終了コード 0・JUnit は skipped、[仮案-81]）、**F-4** 通知 `notify: { command, when }`（`commands` の 1 つを実行、`notify.md` と環境変数）。計算は Core の `KnownIssues` / `History` / `NightlySummary`、ホストは `NightlyRun`、コマンドの実行は `HostCommand` にまとめた。spec 04 §4.1・§4.1.1・§4.5・§4.6、06 §6.7、09、SECURITY.md。関門は下の表の 1.47A の行。**コミット済み（267b3dd、プッシュしていない）**。テスターを 267b3dd（1.47A）に更新し、自己試験は 7/7 合格（`runs/20261212-190908`。新しい履歴の機能が自己試験の中でも働き `1 fixed`・`changed: lang: needsreview → pass` と出た。ただしテスター側のエージェントの事前診断で「スクリーンセーバーが動いている」と警告が出た: `selftest.ps1` はエージェントを `--keep-awake` なしで起動している）。次は段 3: 試作 S-12（G-1 操作の記録。対象を利用者が決める）。

**1.46A — 次のステップの段 1**（2026-12-12、利用者の決定「推奨案で進めて」= [検討](proposals/next-steps-2026-12-12.md) §6 を推奨どおり: 方向 F → G → H、1.46A は F-3・G-3・R3-2、通知（F-4）と G-1 の試作は後）。**F-3** `run --junit` / `report --junit`（Core の `JUnit.Build`、要確認 = `skipped` は [仮案-80]）、**G-3** `rejudge <runsDir>`（変わった実行だけ、Core の `RejudgeDiff`、ファイルは書かない）、**R3-2** 時系列の図に `MatchView`。spec 06 §6.1・§6.4・§6.5・§6.6。見直しで、止めたシナリオの JUnit の `type` を止めた理由の種類にそろえた（判定に `stoppedKind`）。関門は下の表の 1.46A の行。**コミット済み（d30ef87、プッシュしていない）**。テスターを d30ef87（1.46A）に更新し、自己試験は 5/7 合格・`lang`・`live` 要確認（同じ揺らぎ、`runs/20261212-170558`）。次は段 2（F-1 履歴と比べる・F-2 既知の不具合・F-4 通知。F-4 の送り先は利用者が決める）。

**次のステップの検討**（2026-12-12、1.45A の後。利用者の依頼「さらなる活用性・利便性の拡張を狙い、次のステップの検討を進めて」。コードは変えていない）: [検討](proposals/next-steps-2026-12-12.md)。残課題を R1（確かめていないこと）・R2（利用者が決めること）・R3（機能の穴）に整理し、特性（記録だけで決まる判定、短い状態記号、時刻つきの記録、人が見直すモデル、疑似の入力を使わない、夜間の無人実行）から柱 F（夜間の運用を製品に: 履歴との比較・既知の不具合・JUnit・通知）、G（モデルを書く手間を減らす: 操作の記録・観測からの提案・まとめて再判定）、H（判定を深める: 応答の時間・ミューテーション・原因の候補）、I（届く範囲: Windows 以外のエージェント・Web のダイアログ・認証のデータ源）を立てた。推奨の順: 1.46A で F-3・G-3・R3-2 → F-1・F-2・F-4 → 試作 S-12 で G-1。**利用者が §6 の 4 点を決める。**

**1.45A — ダイアログの扱い方（D-1）**（2026-12-12、利用者の決定「推奨案で進めて」= [検討](proposals/design-D1-dialog-handle-2026-12-12.md) §5 の 1〜5 を推奨どおり）。モデルの端末の `dialogs:`（`wait` / `do`＋`max` / `allow`）、シナリオの `setup.dialogs`・ステップの `dialogs` で上書き（`off`）。答えるのはホスト（Runner、記録の `action` に `data.handler`）、`wait` の待ちの延長はエージェント（`act` / `prepare` の `dialogWaits`）、到達の `within` も延ばす。判定は「扱われたダイアログ」の局面と指摘 `dialog`（[仮案-78]: 答えの後 2 秒、`max` の既定 5）。サンプルの仕込みバグは、動きに合わせて名前を `notice-loop` にした（検討では `update-notice`）。検討の §3.4 の「扱いと禁止の両方に書いたときの検証の警告」は入れていない（検証に警告の仕組みが無い。禁止が勝つことを仕様に書いた）。ついでの修正: `like:` のモデルの写しで `ActionDef` の計算した値が YAML に書かれ、読み直せなかった（モデルに `ActionDef` を書いたのは初めて）。spec 03・04・05・06。関門は下の表の 1.45A の行。続けて利用者の依頼「動作テスト中はスクリーンセイバーを止める仕組みも入れて流し直してみて」で、**`--keep-awake` のエージェントが動いているスクリーンセーバーを閉じる**ようにした（[仮案-79]、spec 02 §2.3。専用のデスクトップ `Screen-saver` の窓に `WM_CLOSE`、閉じなければ `.scr` のプロセスを終わらせる。設定は変えない: 起動を止める `SPI_SETSCREENSAVEACTIVE` は誤り 329 で断られた。ポリシー・ロックつきのものは触らない。SECURITY.md・CLAUDE.md の例外にも書いた）。流し直して見つけた 2 件を直した: (1) 扱いのあるダイアログが閉じるたびに同じ状態に「入った」ことになり、`enters` の制約が何度も起きて誤って不合格（→ 状態の当てはめでダイアログを見えなくする `DialogHandles.MatchView`、spec 05 §5.1.1）、(2) `stopOnFailure` が指摘 `dialog` で止まらず、答えないお知らせでふさがれて中断（→ `dialog` でも止める）。`notice-loop` は 1.5 秒ごとだと短いシナリオで 3 回目が後片付けの後になったので 0.7 秒ごとにした。関門は下の表の 1.45A の行。**コミット済み（ae739a5、プッシュしていない）**。テスターを ae739a5（1.45A）に更新し（`selftest.ps1 -Refresh`）、自己試験は 7/7 合格（`runs/20261212-152810`）。

**1.45A の検討: ダイアログの扱い方（D-1）**（2026-12-12、利用者の依頼「コミットして、次ステップを検討して」。コードは変えていない）: [検討](proposals/design-D1-dialog-handle-2026-12-12.md)。1.44A で閉じないダイアログの間の操作は中断するようになったので、出たらどう扱うか（`wait` / `do` / `allow` / `off`）を定義に書く。推奨: モデルの端末の `dialogs:` に書き、シナリオ・ステップで上書き。答えるのはホスト（記録の `action` に `data.handler`）、`wait` の待ちはエージェントが延ばす（要求に `dialogWaits`）、判定は「扱われたダイアログ」の局面と新しい指摘 `dialog`。**次: 利用者が検討の §5 の 1〜5 を決める。** 決まったら spec 03・04・05 に書いて実装し、S-11 の m2-notice とサンプルの新しい仕込みバグ `update-notice`（足すなら）で確かめる。

**1.44A — モーダルの下を押さない・隠れた主ウィンドウを見失わない**（2026-12-12、利用者の依頼「次は 1.44A（モーダルの下を押さない、隠れた主ウィンドウを見失わない）を進めて」）。[検討](proposals/modal-dialog-handling-2026-12-12.md) §0 の 1.44A のうち D-0・D-2・D-3（`window.state` を含む）。**D-6（証拠の画像にダイアログ）は入れていない**: スクリーンショットは 1.38A から対象の表示中の窓をすべて撮っているので、残りは「1 枚に並べる」だけ（急がない）。D-0（[仮案-77]）: 操作の前に要素の入ったトップレベルの窓が Win32 で無効なら押せないとして `actWait` まで待つ（要素から Raw view で親へたどり、最初の窓のハンドルの `GA_ROOT`。表示中の窓がすべて有効なら UIA を呼ばない）。D-2: 待ちの誤りの文にダイアログの ID。D-3（[仮案-76]）: 隠れた主ウィンドウは、窓が残っていて、ほかに選べる窓が無いか選べる窓がダイアログの規則に当たる間は保つ（Core の `ScreenResolver.KeepHiddenMain`）。隠れている間は値を最後のまま、ダイアログは表示中の窓から、主ウィンドウの要素への操作は戻るまで待つ。記号の値 `window.state`、要素の名前 `window` / `ui` / `process` は予約（検証）。spec 03 §3.1・§3.1.1・§3.1.4・`act`、04 §4.4・§4.5。S-11 で流し直した結果は [S-11 の結果](../prototype/review/spike-S-11-2026-12-12.md) の末尾（m1-busy は 2.0 秒待って押し合格、m2-notice は名指しの文で中断、m3-login 合格）。関門は下の表の 1.44A の行（自己試験の `lang`・`live` の要確認は既知の型で、1.43B のときより出やすい。自己試験のモデルの側で直す候補）。**コミット b1682b7（2026-12-12、利用者の指示。push はしていない）**。テスター版を b1682b7 に更新（`selftest.ps1 -Refresh`）: **7 本中 7 本合格**（2 回とも。`lang`・`live` の要確認は出なかった）。このときシナリオの時間が約 2 倍（desktop-run 9.5 → 22.3 秒、操作が毎回 2.0 秒で `pending`）になったが、原因は**スクリーンセーバー**（テスターのエージェントとホストを 1.43B に差し替えても同じで、警告 `the screen saver is running` が出ていた）。1.44A の問題ではない。**確かめていないこと**: WinForms・Win32 の窓（S-11 は WPF だけ）、`window.state` の `minimized` / `maximized` を実際に読んだこと（m3 の `hidden` / `normal` だけ見た）、ダイアログの規則を書かずに主ウィンドウを隠す対象（乗り換える。単体テストの規則だけ）、2 台の構成。

**1.43B — 依存の脆弱性の修正**（2026-12-12、利用者の依頼「このタスクをここで実行してください：System.Text.Json の脆弱性警告（NU1903）に対処」）。ビルドで NU1903: Microsoft の 11.0.0 のパッケージ（Host の `Microsoft.Extensions.Hosting`、サンプルの `Microsoft.AspNetCore.SignalR.Client`・`Microsoft.Data.Sqlite`）が持ち込む `System.Text.Json` 11.0.0 に重大度「高」のサービス拒否の脆弱性（GHSA-jhxf-6qff-p2jg・GHSA-mr7c-36pq-2g89、修正は 11.0.1）。4 つの csproj の 11.0.0 を 11.0.1 にし、`THIRD-PARTY-NOTICES.md` を作り直した（版だけ、MIT のまま）。関門は下の表の 1.43B の行。SECURITY.md は報告の窓口だけで依存の方針を書いていないので変えていない。**注意**: 同じ脆弱性は .NET の実行環境（10.0.0〜10.0.15）の中の `System.Text.Json` にもあり、配布物はフレームワーク依存なので、Agent など NuGet の版を持ち込まない実行ファイルは入れてある実行環境の版を使う。利用者の PC は 10.0.16（修正済み）。配布物の README で実行環境を最新に保つよう書くかは未決。 **コミット（2026-12-12、利用者の指示「別々にコミット」）**: S-11 の検討と試作は d2af032、1.43B は 8eb1005（push はしていない）。テスター版を 8eb1005 に更新（`selftest.ps1 -Refresh`）: 7 本中 5 本合格、`lang`・`live` が既知の型（ページの切り替え中の画面「なし」0.5〜0.6 秒）で要確認。`live` だけを 3 回流して 2 回合格。この型は 1.41A から出ており、自己試験のモデルの側（切り替えの途中の一瞬を状態として扱うか、`transientSettle`）で直す候補。

**モーダルのダイアログの扱いの検討**（2026-12-12、利用者の依頼「モーダルダイアログが表示された場合の処理（待ち、かつフォーカスが外れたり元のウィンドウが隠れたりして操作が途切れがち）。ある程度柔軟性を持たせた機能を組み込みたいので検討して」。コードは変えていない）: [検討](proposals/modal-dialog-handling-2026-12-12.md)。1.37A で「操作の呼び出しの中で開いたモーダル」は扱えるようになった。残る穴は M-1 自分で閉じるダイアログ（処理中）、M-2 いつ出るか分からないダイアログ、M-3 ダイアログの間に主ウィンドウが隠れる、M-4 最小化、M-5 フォーカスに頼る対象の処理（WPF の `LostFocus` の束縛など）、M-6 ふさがっている間の WPF のモーダル。M-1〜M-5 は仕組みからの推測でまだ再現していない。案: D-1 ダイアログの規則に扱い方 `handle`（`wait` / `do` / `allow`、シナリオ・ステップの `dialogs:` で上書き、答えるのはホストで記録に残す）、D-2 待ちの時間切れの文にダイアログを名指す、D-3 主ウィンドウを隠れても保つ・`window.state`、D-4 窓を戻す操作、D-5 フォーカスを動かす `commit: focus` と `WM_CLOSE`（要判断、CLAUDE.md の取り決めと SECURITY.md の変更）、D-6 証拠の画像にダイアログ。利用者が「S-11 から始める」と決めた。 → **S-11 を作って測った（2026-12-12）**: [結果](../prototype/review/spike-S-11-2026-12-12.md)、`prototype/S11-ModalScenes/`（WPF の対象・UIA3 のプローブ・1.43A の定義とシナリオ 5 本、エージェントはポート 7732）。M-1・M-2 は推測より悪く、WPF はモーダルの間も UIA の `IsEnabled` が true のままで、**モーダルの下のボタンを押せてしまい処理も動く**（m1-busy は誤って合格）。M-3 は主ウィンドウが隠れると画面もダイアログも `-`。M-4（最小化）と M-5（`LostFocus` の束縛）は WPF では問題なし。M-6 は `WM_CLOSE` で閉じ、止まった呼び出しが 0.32 秒で戻る。新しく、**WPF の欄への `type`（`SetValue`）が対象の窓を前面にする**ことが分かった（1.43A までの全版とみられる）。見直した順番は検討の §0: 1.44A D-0 モーダルの下を押さない（操作の前に要素の窓が Win32 で無効なら待つ、時間切れの文にダイアログ）＋ D-3 ＋ D-6 → 1.45A D-1 → 利用者の決定しだいで `WM_CLOSE` と前面を移さない入れ方の試作。**次: 利用者が 1.44A から入れるかを決める。**

**1.38A〜1.40A — WPF の標準コントロールの対応の拡張（S-9 の W-1〜W-11、利用者が「全部を順に」と決めた）**（2026-12-08）。スパイク `prototype/S9-WpfControls/`（標準コントロールを並べた WPF の対象・UIA のパターンを書き出す Probe・定義とシナリオ 28 本）で調べ（[結果](../prototype/review/spike-S-9-2026-12-08.md)）、3 版に分けて入れた。1.38A: 読み取りの誤りの直し（ラジオ・タブの `checked`、Selection パターンの `selected` と新しい `selectedItems`、PasswordBox の `filled`、三状態の `indeterminate`）、WPF の Popup の窓をダイアログにしない、読み取り専用の欄の文。1.39A: `value` の広げ（Slider・閉じたコンボ・RichTextBox）、`expanded`、`expand` / `collapse` / `addSelect`、Slider への `type`、`select` の広げ（仮想化・ツリーの経路・見えた項目の名前を文に）。1.40A: `itemName: text`（項目の名前を中の文字から）、`cell: { row, column }`（表のセル）、`FindAll` の null で読み取り全体が失われていた不具合の修正。各版の関門（単体テスト・自己試験・サンプル・eval）は下の表。S3 の切り出しのサンプルと夜間の仕組みと一緒に 1 つのコミット 3c075a2 にした（利用者の指示）。テスターは 3c075a2 に更新し、自己試験 7/7 合格。常駐のエージェント（S3 用、`--keep-awake`）は、ビルドのたびに止めて同じ引数で起動し直した。

**90 分の試行で残った課題 (2)〜(4) の検討**（2026-12-08、利用者の依頼「次の改善検討を進めて」。コードは変えていない）: [検討](proposals/nightly-trial-issues-2026-12-08.md)。`race-number` の見逃しの原因は VM の端末への操作の遅さ（0.3〜2 秒）で、2 台の構成の検出は 1/5。案 N-1〜N-5 と推奨の順は「次の作業」の先頭。利用者が「N-1 から始める」と決めた。

**1.41A — N-1 操作の時間の内訳**（2026-12-08）。エージェントの `act` の応答に `findMs`（UIA: 要素を探し押せると分かるまで）・`callMs`（呼び出し。Web は Playwright の操作の全体）・`readMs`（その端末の直前の読み取り 1 回）、ホストの記録の `action` に `data.ms`（送ってから応答まで）とその 3 つ。`sample/lan/latency.ps1` に表「action time」（端末と操作ごとの中央値など、残り = ms − find − call）。spec 03 の `act`・06 §6.2。この PC のサンプルの実行（`20261208-234420`）で、受付の `click btnSubmit` は ms 55・find 47・call 6（ms の大部分は要素を探す時間、全体の木をたどる `FindAllBuildCache`）、`type txtName` は find 17・call 32、残りは 0〜2 ms。関門は下の表の 1.41A の行。**VM ではまだ測っていない**: 利用者が VM のエージェントを 1.41A に差し替え、`concurrent-register` を 10 回流して内訳を見る（次の作業の先頭）。差し替えのスクリプト（利用者の依頼「VM のエージェントを 1.41A の配布物に差し替えのためのスクリプトを作って」）: PC の `sample/lan/vm-push.ps1 -Build`（配布物を作り、VBoxManage で共有フォルダ `ss` の PC 側の場所を調べて `update` に写す。トークンは写さず、共有フォルダに残ったトークンを警告）→ VM の `\\VBOXSVR\ss\update\sample\lan\vm-update.ps1`（`C:\StateScope` から動くものだけ止め、古い `bin`・`probes`・`sample\apps` を `previous` に 1 世代残し、写してスタートアップの cmd で起動し直し、ログの `StateScope Agent <版> starting` / `listening` を待つ）。README D4。この PC で確かめたこと: `vm-push.ps1 -Build` で 1.41A を作って共有フォルダの `update` に写した（scan ok）。`vm-update.ps1 -NoStart` を UNC（`\\localhost\C$\…`）から作業フォルダの偽の 1.37A の設置先に流し、そこから動く偽のプロセスだけ止まる・`previous` に 1.37A・トークンと `agent.log` と CSV が残る・2 回目も通る・設置先から流すと断る、を確かめた。**確かめていない**: VM の上での実行と、エージェントの起動と `listening` の待ち（スタートアップの cmd はこの PC に無い）。ついでの修正: `deploy/build.ps1` が配布物の `system.yaml` の Cropper の場所を書き換えず失敗していた（1.38A の cropper 追加から。1.37A の配布物には cropper が無く、共有フォルダの `cropper-update` で手で補っていた）。

**VM で測った（2026-12-09、利用者の依頼「入れ替えできたと思うので確認し次ステップを進めて」）**: VM のエージェントが 1.41A であることを事前確認の記録（`preflight` の `version`）で確かめ、`eval.ps1 -Defs sample/statescope-lan -Bugs race-number -Scenario concurrent-register -Repeat 10` → 10 回中 0 回検出（`eval-20261209-055236`）。`latency.ps1`: VM の `reception2` の `click btnSubmit` は ms 550・find 455・call 80・rest 4（PC は find 15〜18）。2 つの登録の間 221〜525 ms は 2 台目の find とほぼ同じ → 原因は要素を探す時間（[検討](proposals/nightly-trial-issues-2026-12-08.md) §1.3）。よって N-2 に進んだ。

**1.42A — N-2 要素の使い回し**（2026-12-09、[仮案-74]）。ホストが操作する要素のキー（`DefinitionSet.ActionKeys`）を configure の `targets` で渡し、エージェントは参照要素を探すときに一緒に探す（それだけのためには画面が変わったときとその後 3 回）。操作は保持している要素を 1 回の `BuildUpdatedCache`（プロセス・押せるか・画面外）で確かめて使い、外れたら今までどおり探す。記録の `action` に `reused: true`、`latency.ps1` に列 `reused`。spec 03 §3.1.3・configure、06 §6.2。この PC のサンプル（`20261209-055957`）: `concurrent-register` の両端末の操作は全部使い回し（find 1〜8 ms）、全体で 7 回は画面が変わった直後で探し直した（成功）。VM で測った（2026-12-09、利用者の依頼「入れ替えたので測って」。preflight で VM のエージェント 1.42A を確かめた）: `concurrent-register` 10 回で **10 回中 5 回検出**（1.41A は 0 回。`eval-20261209-063400`）。VM の `reception2` の中央値: `click btnSubmit` ms 550 → 196・find 455 → 128（11 回中 8 回 `reused`）、`type txtName` ms 430 → 136・find 238 → 6、`click btnNew` ms 433 → 247・find 135 → 4。2 つの登録の間は 22〜711 ms（1.41A は 221〜525）。見逃した 5 回のうち 3 回は `btnSubmit` を使い回せず全体を探した回（366〜711 ms）、2 回は使い回したが確かめの 1 回の呼び出しが VM で 120〜140 ms かかった回（入力の直後で対象の UI スレッドが忙しいと見られる）と 37 ms の回（窓に入っても登録の順が競合にならなかった）。残る差は N-3（呼び出しの時刻合わせ）で詰める。

**1.43A — N-3 同じ時刻に呼ぶ `sync: true`**（2026-12-09、[仮案-75]。利用者が書き方を「`sync: true` で」と決めた）。先に spike S-10（[結果](../prototype/review/spike-S-10-2026-12-09.md)、`prototype/S10-TimedCall/`）: この PC では `Task.Delay` だけは −1〜+7 ms、20 ms 手前まで眠って残りを回すと 0.01 ms 以下。`parallel` のステップに `sync: true` を書くと、ホストは各端末に新しい要求 `prepare`（要素を探し押せると確かめて呼ばずに保持。`actWait` と使い回しは普通の操作と同じ）を同時に送り、すべてそろったら T = 今 + 100 ms を接続のときに測った時計のずれで各エージェントの時計に直して `fire` を送る。エージェントは `TimedWait`（20 ms 手前まで眠り、残りを回す）で待って呼ぶ。中は `on` と要素への操作 1 つの `do`、端末はすべて別、`uia` / `web` だけ（検証）。記録の `action` に `data.sync` / `data.lateMs`、`latency.ps1` の「action time」に `(sync)` の行と列 `late` / `late max`、手順書 D5。サンプルの `concurrent-register` を `sync: true` に書き換えた。この PC（`20261209-091448`）: 両端末とも `lateMs` 1、`findMs` 3〜4（`reused`）、サーバーに 2 つの登録が 3.5 ms 差で着いた（1.42A までは数十 ms）。spec 03 の `prepare` / `fire`、04 §4.4・§4.5・§4.6、06 §6.2。関門は下の表の 1.43A の行。**VM ではまだ測っていない**: VM のエージェントを 1.43A にし（D4。1.42A のエージェントでは `unknown op 'prepare'` で中断する）、`make-defs.ps1` を流し直して、D5 のとおり 10 回流す。10 回とも見つけたら `eval.ps1` の `$Flaky` から `race-number` を外し、[仮案-75] を確定する。spike S-10 の VM の側（`\\VBOXSVR\ss\s10\vm-s10.ps1`）は、VM の待ちの精度を知るため任意で流す。 → **VM で測った（2026-12-09、`eval-20261209-131243`、run `20261209-131053`〜`131234`）: 10 回中 8 回検出**（1.42A は 5 回、1.41A は 0 回）。押し始めはそろった: `lateMs` は 20 回中 17 回 0、ほかは 1（PC）、4 と 25（VM）。VM の時計のずれ −63 ms は毎回同じで、往復は 1 ms 未満。残る揺れは VM の端末の `callMs`（UIA の Invoke の呼び出しそのもの）が 23〜303 ms と揺れること: サーバーに 2 つの登録が着いた間は 43〜353 ms で、ほぼ VM の `callMs` + 30 ms。見逃した 2 回は間が 326 ms と 353 ms で、サンプルの競合の窓 300 ms（`sample/Server/Program.cs` の `RegisterRacy`）の外。ツールが押し始めの時刻を合わせる仕組みは働いている。残りは VM の対象の側の反応の遅さで、ツールからは縮められない。`$Flaky` の `race-number` はそのまま。**利用者が「揺れの扱いで確定」と決め、[仮案-75] を確定した**（印を外し、行を「確定・解消した仮案」に移した）。**1.43A は `579f735` としてコミットし、origin に push した**。テスター版を `579f735` に更新（`selftest.ps1 -Refresh`）: 7 本中 6 本合格、`lang` は既知の型（ページの切り替え中に画面が 0.6 秒決まらない）で要確認。

**90 分の連続運転の試行の準備**（2026-12-08、版は 1.37A のまま。製品のコードは変えていない）。利用者の依頼「連続運転は 90 分程度で一度試行して運用性・処理時間など課題有無を確認したい」。全仕込みバグの eval を 3 回続けて流す（1 回約 25 分）。足したもの: `sample/lan/watch-procs.ps1`（エージェント・Playwright の node・Playwright のブラウザー・ホスト・サンプルのアプリのメモリ・ハンドル・スレッドと空きメモリを 1 分ごとに CSV に、`-Once`・`-Summary`。読むだけ）、`nightly.ps1 -Rounds N`（回ごとの表: 所要時間・check・VM の時計のずれ・PC のエージェントのメモリとハンドル・残ったプロセス。資源の表と `runs/` の増分は毎晩出る）、手順書 [sample/lan/README.md](../sample/lan/README.md) の D2、配布物に `watch-procs.ps1`。短く確かめた: `nightly.ps1 -Defs sample/statescope-lan -Bugs ",crop-offset" -Rounds 2`（`nightly-20261208-153318.md`、6 分、2 回とも `check: 2 ok`、1 回 3.1 / 3.0 分、PC のエージェント 149 → 147 MB・ハンドル 779 → 794、残ったプロセス none、`runs/` は 4 回で 2.1 MB）。VM の時計のずれが −69.4 ms になった（午前は +25 ms 前後。VM の時計の同期が動いたとみられる。遅延の `adjusted` は接続ごとのずれを引くので影響しない）。VM の共有フォルダに `watch-procs.ps1` と手順書を置いた（VM の `C:\StateScope\sample\lan\` へ写すのは利用者）。**90 分の試行の結果**（`nightly-20261208-155452.md`、利用者が流して離れた）: 75 分、3 回とも見逃し 0（`check: 14 ok / 14 ok / 15 ok`、`race-number` の揺れが 1・2 回目）。1 回の所要時間 24.3 / 25.6 / 25.2 分（1 回目との差 +5% 以内、伸び続けない。バグごとの 1 実行は 74〜106 秒で、回による差は最大 13 秒）。資源は増え続けない: PC のエージェント 146〜158 MB・ハンドル 780〜974（終わり 837）、Playwright の node 94 MB 前後、ブラウザー 8 プロセス 420 MB 前後（実行中だけ）、VM のエージェント 115〜121 MB・ハンドル 642〜964（終わり 659）。後片付け: 回の終わりに PC で残ったプロセス none、VM でも試行の後はサンプルのアプリ 0。VM の時計のずれは −69.4〜−69.0 ms（75 分で 0.4 ms の変化）、遅延の `adjusted` は VM の端末で中央値 0.5〜0.6 ms・最大 57 ms。`runs/` は 48 実行で 26 MB（1 実行 0.55 MB）。PC の空きメモリが 16:25 ごろに 1.7 GB 段差で減ったが、見張りの対象のプロセスは増えていない（対象外のプロセス。原因は見ていない）。スクリーンセーバーは入らなかったとみられる（エージェントの `--keep-awake` がディスプレイの電源の要求を出す設計どおり。証拠の画像の最小は 2401 バイトで、日中と同じ。直接は見ていない）。課題（E の前に直すかは利用者が決める）: (1) 記録を消す仕組みが無い（毎晩全バグの eval で約 9 MB、1 年で約 3 GB）、(2) VM の資源は VM で手で見張りを起動しないと分からない、(3) 報告の証拠の画像の表が実行ごとの行で長い（48 行）、(4) `race-number` の揺れが 3 回中 2 回。(1) は利用者の依頼「整理を足して」で直した: `sample/lan/prune-runs.ps1`（`runs/` の実行のフォルダ・`eval-*.md`・`nightly-*` を名前の日付で消す。ほかの名前は残す、`-WhatIf`）、`nightly.ps1 -KeepDays 14`（既定 14 日、0 で消さない。流す前に消し、報告に `cleanup:` の行）。仮の `runs/` で、古い 1 フォルダ・5 ファイルだけが消え、新しいもの・ほかの名前（`.txt`・`.stop`・`x` 付きのフォルダ・ログ・`sample.db`・`secrets`）が残ることを確かめ、`nightly.ps1 -Bugs crop-offset` で `cleanup:` の行が出て `check: 1 ok`。(2)〜(4) は手を付けていない。次は E（3 晩、タスクの登録は利用者の了解待ち）。

**サンプルに画像の切り出しの流れ**（2026-12-08、版は 1.37A のまま。製品のコードは変えていない。利用者の依頼「デモアプリを拡張し、別 PC への通信を含む動作確認を拡充」）。管理画面から画像を送る → 切り出し端末（新しい WPF アプリ `sample/Cropper`、2 台構成では VM）が範囲を決めて切り出し PNG をサーバーへ送る／キャンセルなら何も保存しない。サーバーは画素を作り物の式（`Shared/TestImage.cs`）で検査する。定義: 端末 `cropper`・データ源 `jobs`、`model/cropper.yaml`、制約 4 つ、シナリオ `crop-save`・`crop-cancel`・`crop-large`、仕込みバグ `slow-image`・`crop-offset`・`cancel-uploads`（`eval.ps1` に追加）。1 台: 全 11 シナリオ合格（`20261208-132647`、網羅 29/30・制約 13/13）、3 つのバグはそれぞれ狙ったシナリオで不合格。2 台（利用者が VM の `C:\StateScope\sample\apps\Cropper` に写した、切り出し端末は VM）: 全 11 シナリオ合格（`statescope-lan/runs/20261208-135643`、網羅 28/30・制約 13/13）、3 つのバグはそれぞれ不合格。最初は `crop-large` が `crop-offset` を見逃した（範囲の Y＋高さが画像の下端で、バグの側の条件で取り違えが起きなかった）ので、X と Y を違う値にした（600,700。1 台・2 台で合格、`crop-offset` で不合格）。サーバーのログの `image sent` → `image delivered`（端末が画像を取りに来た時点）は 11〜86 ms。転送そのものの時間は測っていない。2 台での eval の通し（`eval-20261208-142738`、約 25 分）: `check: 14 ok, 0 missed or unexpected, 1 flaky miss`（`race-number`、前回と同じ）。新しい 3 つのバグは、他のシナリオを不合格にせず、狙ったシナリオだけで不合格。自己試験・`dotnet test` はまだ流していない（製品のコードは変えていない）。

**S3 の A〜D（本物の 2 台、PC＋VirtualBox の VM）**（2026-12-08、版は 1.37A のまま）。`register`・`concurrent-register` 合格。全仕込みバグの eval（`eval-20261208-111312`）は 11 ok、見逃し 0、環境で見逃しうる `race-number` 1（直す前の集計は「1 missed」）。状態記号の遅延（時計のずれを引いた値）は VM の端末で中央値 0.6 ms・最大 22 ms、VM の時計のずれ 24.5〜24.8 ms。直した不具合（コミット済み、push はしていない）: `make-defs.ps1` がシナリオの `launchWith` の `localhost` を書き換えず VM の表示端末がつながらない／作り直しで `runs/` の中身を消す、`vm-setup.ps1` がランタイムの無い機械で生のエラー、`eval.ps1` が `-like` で flaky を 2 重に数える。`call-twice` の誤った不合格も直した（`name-check-modal` の回。「1 件」の待ちが 2 件目の表示前でも成り立ち、2 回目の呼出が早すぎた。表示端末に 2 件出るのを待ち、次は呼出番号 `A0001` も待つ）: 2 台で、バグ無し 5/5・`name-check-modal` 9/9 合格、`recall-no-notify` 3/3 不合格。`stale-notify` は `call-twice` でも不合格になるようになった。main へ取り込んだ（push はしていない）。main の側にトークン・`sample/statescope-lan`・PC のエージェントを用意し、1 台構成の `register` は合格。PC のサーバーのファイアウォールの規則を main のパスで作り直し（利用者、管理者）、main から 2 台構成の全シナリオを流して 8/8 合格（`sample/statescope-lan/runs/20261208-125434`、網羅は状態 15/17・制約 9/9）。E の準備として `nightly.ps1` を手で 1 回流した（`nightly-20261208-125929.md`、13 分、`check: 11 ok, 0 missed or unexpected, 1 flaky miss`（`race-number`）、前後ともロックなし、VM の端末の遅延（ずれを引いた値）は中央値 0.5 ms・最大 19.6 ms、時計のずれ 25.2〜25.4 ms、証拠の画像は黒くない）。PC の設定は変えていない（スリープ 3 時間でエージェントの `--keep-awake` が防ぐ、スリープ解除タイマー有効、スクリーンセーバー 5 分・パスワードなし）。次は手順書の E のタスク登録（利用者の了解待ち）で 3 晩回す。3 晩の間は PC と VM を再起動せず、両方のエージェントを止めない（PC のエージェントはログオン時の自動起動が無い。main をビルドするときは止めて起動し直す）。

**S3 の準備（2 台構成）**（2026-12-08、版は 1.37A のまま。製品のコードは変えていない）。[改善のステップ](proposals/improvement-steps-2026-12-07.md)の S3。利用者の 2 台目は Fedora 機か Windows の VirtualBox の VM で、推奨した VM に決めた（「VM で準備する」）。PC = ホスト・server・db・reception・admin、VM = display・reception2。作ったもの: `sample/lan/`（`make-defs.ps1` が `sample/statescope` から 2 台構成の `sample/statescope-lan/`（Git の対象外）を作る、`vm-setup.ps1` が VM でファイアウォールの規則とログオン時のエージェントの起動を作る、`latency.ps1` が記録から遅延・時計のずれ・証拠の画像を表にする、手順書 `README.md`）、`sample/nightly.ps1`（タスク スケジューラー用の 1 晩分。エージェントの応答 → `eval.ps1` → `runs/nightly-<日時>.md`）、`eval.ps1 -Defs`。配布物に `sample/lan/` を入れた（VM は配布物から動かす）。1 台の上で模擬した（2 つ目のエージェントをポート 7701、VM の端末を配布物のパスから）: 下の「版ごとの関門の結果」の S3 準備の行。コミット済み（S1・1.37A と 1 つのコミット、push はしていない）。次は利用者が手順書の A〜D で VM を用意し、E で 3 晩回す（`claude -p` の利用方法はまだ聞いていない）。

**1.37A**（2026-12-07）。[改善のステップ](proposals/improvement-steps-2026-12-07.md)の S2: [故障パターンの検討](proposals/failure-patterns-and-extensions-2026-12-07.md)の X-8（ふさがない操作、`pending`）・X-9（ふさがり、`ui.blocked`、UIA の時間切れ 5 秒）・X-10（標準のダイアログのボタンを Win32 の `WM_COMMAND` で、端末の `win32Dialogs: true`。利用者が案 B に決めた、決定 2.7-6）・X-3（ダイアログの `class` / `text`）・X-4（要素の `in`）。先に S-8 を足して測った（持ち主の無いダイアログ、UIA の時間切れはプロセス全体に効く、C# からの Win32 の手順）。S-8 の h〜k が合格、サンプルの `name-check-modal` は中断（28.7 秒）→ 不合格（6.8 秒）。関門: テスト 230、自己試験 7/7、サンプル 8/8、eval `check: 12 ok`。1.36A の仮案-59〜63 の行が「確定・解消した仮案」の表に誤って入っていたので、仮案の表に戻した。コミット済み（S1・S3 の準備と 1 つのコミット、push はしていない）。次は S3（夜間の無人運用のリハーサル。PC と `claude -p` の利用方法を利用者に聞く）。

**S1 関門の穴埋め**（2026-12-07、版は 1.36A のまま。製品のコードは変えていない）。[改善のステップ](proposals/improvement-steps-2026-12-07.md)の S1（利用者が「S1 から始める」と決めた）。サンプルに起動し直しのシナリオ `server-restart` と仕込みバグ `display-no-reconnect`・`name-check-modal`、受付端末の起動の準備（0.8 秒押せない）を足し、`eval.ps1` を「見つけるはずのシナリオ」と照らして見逃しを終了コード 1 にする関門にした。eval は `check: 12 ok, 0 missed`。回帰の仕込みで M7（`giveUpAfter`）と X-5（押せるまで待つ）を捕まえることを確かめた（[selftest/README.md](../selftest/README.md)「関門の穴埋め」）。コミット済み（1.37A・S3 の準備と 1 つのコミット）。次は S2（1.37A、下の 0000.）。

**1.36A**（2026-12-07）。[故障パターンの整理と拡張の検討](proposals/failure-patterns-and-extensions-2026-12-07.md)（利用者の依頼。根拠は試用 E とスパイク S-8）の 1.36A 分 X-1（端末の局面: 起動中・後片付け・故障の後の到達。試用 E の Q-1〜Q-3）・X-2（題名を問わない主ウィンドウ、`screens` の `main`）・X-5（操作は押せるまで待つ `settings.actWait`）を入れた（利用者が「1.36A 着手」と決めた。推奨どおり X-1 はまとめて直す、`actWait` は 3s）。試用 E の記録の `rejudge` と、同じ環境での流し直しで効果を確かめた（関門の結果の 1.36A の行）。コミット済み（bd74216 検討・S-8、965694b 1.36A）、開発・公開の両方に push し、公開側は v1.36A の Release（2026-12-07）。続けて利用者の依頼で[改善のステップの検討](proposals/improvement-steps-2026-12-07.md)を書いた（推奨 S1 関門の穴埋め → S2 1.37A モーダル → S3 夜間の無人運用のリハーサル → S4 試用 B → S5 試用 C。**順番・X-10・S3 の PC・`claude -p` の利用方法は利用者が決める**）。

**1.35A**（2026-12-06）。1.33A〜1.35A: 試用 A の測り直しの改善案 U-3（到達の時間切れの文に直前の操作）・U-1（同梱のプローブはエージェントが起動したときだけ有効、`enabled` / `flush`）・U-2（不合格が確定したら止める `stopOnFailure` 既定 true、長い到達を早めにあきらめる `giveUpAfter`）を、[検討](proposals/design-U1-U3-2026-12-06.md)（利用者が D-1-1〜D-3-2 を決めた）どおりに入れた。自己試験に不合格の流れを通る `desktop-fail-stop` を足した。結果は「版ごとの関門の結果」の 1.35A の行と、検討の末尾の「実装の記録」。以下はそれまでの経緯。

**1.32A**（2026-12-06）。第一版（1.0A）の後、デスクトップ画面（1.1A）、機能案 P-4 / P-5 / P-2（1.4A）、ロードマップの 1.5A〜1.8A（内部の出来事、全体の整合、その場で知らせる、自動の探索）を作った。2 つ目の OSS の題材（Uptime Kuma）で評価し（1.8B）、見つけた案のうち G-4・G-6（1.8C）と G-3（`then.expect`、1.9A）を入れた。1.10A で、対象に合わせた読み方・プローブを AI で作るためのテーラリング・ガイド（[tailoring.md](tailoring.md)、スキル `statescope-tailor`）と Node.js のプローブを作り、Uptime Kuma のサーバーで試した（結果 [proposals/rev-1.10A-results.md](proposals/rev-1.10A-results.md)）。1.11A で評価の案 G-5（期限がシナリオの終わりより後の制約: 終わりに上限付きで待ち、決まらなければ要確認 `constraint-open`）を入れた。1.12A で自己試験（前の版の StateScope が開発版のデスクトップ画面とエージェントを動かして試す。[selftest/README.md](../selftest/README.md)）と、版ごとの品質の関門・見直しの決まり（CLAUDE.md「Self-test」）を作った。1.13A〜1.19A で Uptime Kuma の評価の案（G-7、G-2、G-9、G-11、G-10、G-8、G-1、G-12）を 1 版ずつ入れ、1.21A でレポートに時系列の図と網羅の地図（ロードマップ E-1 / E-2）、1.22A で AI の仕分けに内部の文脈（E-3）、1.23A〜1.24A で Web の `goto` / `reload` / `locale`（機能案 P-6。探索の操作と `check --goto` まで）、1.25A で Web の属性 `covered` と操作の失敗の理由（G-13、画面を覆う知らせ）、1.26A で UIA の要素の `all: true`（G-1 の残り）を足した。Uptime Kuma の評価の案 G-1〜G-13 はすべて入った。1.27A で公開の準備（配布物 `deploy/`、利用者向けマニュアルの日本語・英語、AI 向けのデバッグ対象の分析・セットアップ要領書（英語）、公開向けの文書の整理）をした。テスト 156 件、自己試験 6 シナリオ、サンプル 7 シナリオすべて合格。コミット f6cab62（1.26A + 1.27A）の後、テスター版を 1.27A に作り直して自己試験 6/6 合格。続けて自己試験の `desktop-run` に実行の一覧の行（`all: true`）の確かめを足し、6/6 合格（このときは live の `LiveBusy` を通らず状態の網羅 8/9。短い状態で、足した確かめとは別のシナリオ）。段階 2（2026-12-06）: 利用者がマニュアルの各項目を「OK」と報告（未確認と書いた手順を実際に試したかの内訳は聞いていないので、マニュアルの「未確認」の記述は残した）。README に「単体テストとの違いと、併用のねらい」（英語・日本語。比べる表、台本型の UI 試験との違い、併用のねらい 5 点、サンプルの仕込んだバグでの例。単体テストの側は考察で計測ではないと明記）を足した（利用者の指示。文書だけなので版は上げない）。続けて README の冒頭を箇条書き（仕組み・決定的・AI の使いどころ・単体テストの代わりではない・併用の効果）にし、日本語の既知の制限を箇条書きにした。利用者がマニュアルと README を「OK」と確認（2026-12-06）。段階 2 の残りは AI の要領書をほかの AI で試すこと（任意）。**1.28A**: 利用者の指示「本ツールが動作している間に画面がロックされないよう、一定時間で入力を入れるミニツール」→ 疑似の入力は使わず（判定を乱しうる・組織のポリシーのロックを回避してしまう）、エージェントの `--keep-awake`（OS の電源の要求）として作った（[仮案-54]）。**1.27B**: 利用者が別の PC で配布物を試し、`-Bugs flash-dialog` で流したのに合格した（記録の `labels: bugs=` が空）。`run-sample.ps1` が打ち間違えた引数を黙って無視していたのを直し、マニュアルに「設定の全体像」「サンプルで見る」「AI で作る事例」を足した（利用者の指示）。**1.28B**: 利用者が運用試行（Pygame のゲーム、1.27B の配布物）の改善案を出した（[proposals/trial-pygame-game-2026-12-06.md](proposals/trial-pygame-game-2026-12-06.md)）。高優先度 T-1〜T-4 を検討し（[検討](proposals/trial-pygame-game-2026-12-06-study.md)）、利用者が推奨の順で進めることにした。1 件目の T-4 を 1.28B で直した（疑似コンソールのウィンドウを補助ウィンドウとして数えない。S-6 で原因を確かめた）。**1.29A**: 2 件目の T-1（到達の時間切れに、一番近かった時点と外れた条件を付ける。`Evaluator.Mismatches` を `check` と共有、[仮案-57]）。テスト 162 件、自己試験 6/6、サンプル 7/7 合格。直近の eval の記録 11 件を `rejudge` して判定の結果が 1 件も変わらないことを確かめた。利用者の指示で 1.27B〜1.29A をまとめて 1 つにコミットした（f92bd82）。その後 `selftest.ps1 -Refresh` でテスター版を 1.29A（f92bd82）に作り直し、自己試験 6/6 合格（このときは live の `LiveBusy` を通らず状態の網羅 8/9。短い状態で、前にもあった形）。**1.30A**: 3 件目の T-3（シナリオの `setup.launchWith` で端末の `args` を置き換え・`env` を重ねる、初期化コマンドの終了コード・標準出力・標準エラーを記録）。検討の §8 の 2（書き方）は推奨の `setup.launchWith` で入れ、利用者が確定した（仮案-56 は解消）。続けて試作 S-7（命令のパイプの形）を行い、利用者が 2 本の形に決めた。**1.31A**: 4 件目の T-2＋T-7（シナリオの `do: { probe: … }` で対象のプローブへ命令を送る、命令用のパイプ `<名前>.cmd`、C#・Node の受け口、Python のプローブの新設）。これで運用試行の改善案の高優先度 T-1〜T-4（＋T-7）はすべて入った。1.30A・S-7・1.31A は未コミット。

- **利用者の決定（2026-12-06、1.31A 公開の後）**: 使い勝手の磨き込みは「実際のソフトでの試用を物差しにして、測る → 直す → 測り直す」で進める（[proposals/brushup-with-real-trials-2026-12-06.md](proposals/brushup-with-real-trials-2026-12-06.md)）。最初の一歩は、試用 A（試用済みの Canvas のゲーム）の 1.31A での測り直し（別のセッションで対象のフォルダで進行中。エージェントはポート 7720・パイプ `statescope-probe-trial`。**7700 と 7710 はこのリポジトリのサンプル・自己試験が使う**）と、1.32A T-6 の並行。

- **利用者の指示（2026-12-06、1.27A）**: Git での公開を検討したい。Deploy 用のフォルダに導入物をまとめ、公開用に資料の不要な記述を整理し、利用者向けの導入設定・操作マニュアル（HTML、日本語・英語）と、AI 向けの「デバッグ対象分析・セットアップ要領書」（英語）を作る。これまでの製作・試行で要ったセットアップ・操作の説明を盛り込む。→ 1.27A で作った。公開そのもの（新しいリポジトリ、push、公開への切り替え）はしていない（[publishing.md](publishing.md) §3、利用者の確認を取りながら 1 操作ずつ）。
- **利用者の指示（2026-12-06）**: 自己試験を土台に、plan の残りの拡張を一気に進め、品質が安定するかを見極める。版ごとにコミットする（push はしない）。順番は「一気に進める拡張の順番」、各版の関門の結果は「版ごとの関門の結果」に書く。

- 最新の評価: [proposals/oss-eval-uptime-kuma-2026-12-05.md](proposals/oss-eval-uptime-kuma-2026-12-05.md)（設定の機能の案 G-1〜G-13 は §4 と §7）。
- 試用 E（2026-12-06、1.35A、利用者の指示「別の OSS で、Windows でクライアントが複数動くシステムを題材に有効性を確かめる」）: [proposals/trial-qt-multiclient-2026-12-06.md](proposals/trial-qt-multiclient-2026-12-06.md)。Qt 5 のネイティブ・クライアント 2＋サーバー、対象のコード変更なし。最初の合格まで 15 分、注入した故障 3/3 を検出、誤検出は要確認 2/9（後片付け）。改善案 Q-1〜Q-10、高は Q-1（故障の直後の `reach` が前の状態で通る）・Q-2（起動し直しの最中の null を比べる）・Q-3（後片付けが制約のきっかけになる）。**採る案は利用者が選ぶ**（まだ直していない）。
- 故障パターンの整理と拡張の検討（2026-12-07、利用者の依頼「試用 E を踏まえた故障パターンと対応したい機能の整理」「運用試行の指摘 3 件（題名の無い XAML の窓、待ちの柔軟さ、モーダルの入力待ちで問い合わせが戻らない）の拡張」）: [proposals/failure-patterns-and-extensions-2026-12-07.md](proposals/failure-patterns-and-extensions-2026-12-07.md)。根拠のスパイク S-8（[結果](../prototype/review/spike-S-8-2026-12-07.md)）。未対応の故障パターンは試用 E で 4、S-8 で 3。案 X-1〜X-12、最初は X-1（端末の局面 starting / running / blocked / stopping で Q-1〜Q-3 をまとめて直す）・X-2（題名を問わない主ウィンドウ）・X-5（押せるまで待つ）。spec 03 の [仮案-25] は持ち主のあるダイアログでは実際と違う（中の要素を操作できた）。X-10（Win32 のメッセージでダイアログのボタンを押す）は取り決めの変更なので**利用者が決める**。
- ロードマップ: [proposals/roadmap-2026-12-05.md](proposals/roadmap-2026-12-05.md)（残りは「全体を見せる」）。
- 推奨案で決めたところは「仮案の一覧」にあり、利用者の確認を待っている。

## 一気に進める拡張の順番（2026-12-06 の指示）

各版: 実装（判定は Core の純粋関数＋単体テスト）→ 関門（`dotnet test` → `scripts/selftest.ps1` → サンプル全シナリオ、判定・アダプタを変えたら `eval.ps1`）→ 文書 → コミット → `selftest.ps1 -Refresh`。

| 版 | 内容 | 元 |
|---|---|---|
| 1.13A | 標準出力のログ（`log: { stdout: true }`） | G-7 |
| 1.14A | 同じ種類の端末の定義の共有（`like:`） | G-2 |
| 1.15A | 期待値のリスト（完全一致）と分かりやすいメッセージ | G-9 |
| 1.16A | `${secret:名前}`（`secrets/` のファイルから） | G-11 |
| 1.17A | 状態ごとの禁止（禁止状態の `in: [状態]`） | G-10 |
| 1.18A | データ源の最後の項目・添字 | G-8 |
| 1.19A | Web の条件で絞った一覧（`all: true`） | G-1 |
| 1.20A 以降 | 操作の後の保持（`hold`）、全体を見せる（E-1〜E-3）、決まった URL へ行く操作（P-6） | G-12、ロードマップ E、P-6 |

## 版ごとの関門の結果

| 版 | 単体テスト | 自己試験（テスター版） | サンプル | eval | 備考 |
|---|---|---|---|---|---|
| 1.61A | 325 合格（Linux） | 流していない（Windows が要る） | Linux: 端末なしの確認の定義で実行〜再判定（`CheckTests`）。Windows の sample は流していない | 流していない | **gate-lan 待ち**（見本の `register` に PowerShell の確認を足した） |
| 1.58F | 309 合格（Linux） | 流していない | **2 台構成（PC ＋ VM）: 11 本すべて合格**、VM の配布物の更新、配布物の検査 ok | 流していない | gate-lan の all passed（利用者の PC と VM、2026-12-13） |
| 1.58C〜1.58E | 309 合格（Linux）、**Windows（利用者の PC）でも合格**（gate-windows の unit） | 流していない | **Windows の PC 1 台: 全シナリオ合格**（1.58C）、**2 台構成（PC ＋ VM）: 11 本中 10 本合格、crop-large が要確認**（1.58E） | 流していない | 2 台構成の関門 `gate-lan.ps1` の初めての通し。配布物の scan の 8 件は SDK の apphost（1.58F で許可） |
| 1.58A | 309 合格（Linux、全部） | 流していない（Windows が要る） | Linux 2/2 合格（`preflight` の `version`） | 流していない | `gate-lan.ps1` は構文だけ（PC・VM で未確認） |
| 1.57A | 308 合格（Linux、全部） | 流していない（Windows が要る） | Linux 2/2・Qt 3/3 合格（クラウド）。QML の試作の定義も合格 | Qt の eval: バグ無し 3/3、4 つのバグを検出・誤検出なし | 表 1,000 行の後ろの要素が見つかる、QML の Dialog を見分ける |
| 1.56A | 307 合格（Linux、全部） | 流していない（Windows が要る） | Linux 2/2・Qt 3/3 合格（クラウド、Xvfb） | Qt の eval: バグ無し 3/3、4 つのバグを検出・誤検出なし。Windows の eval は流していない | atspi の端末の証拠の画像（`flash-dialog` で 2 枚と要素ツリー） |
| 1.55A | 300 合格（Linux、全部） | 流していない（Windows が要る） | Linux 2/2 合格（クラウド、`coverage.json` の `scenarios` を確かめた）。Qt のサンプルは流していない | 流していない（判定・アダプタは変えていない） | 定義のキーの点検（参考）: 書き方 258 のうち回帰の定義で使っている 154・単体テストだけ 73・どこにも無い 31 |
| 1.53A〜1.54A | 299 合格（Linux、全部）。Python のプローブ 6 件・Node の試験も Linux で合格 | 流していない（Windows が要る） | Linux 2/2・Qt 3/3 合格（クラウド） | Qt の eval: 4 つのバグを検出・誤検出なし。Windows の eval は流していない | プローブが Linux で届く・お知らせに答える |
| 1.52A | 299 合格（Linux、全部） | 流していない（Windows が要る） | Linux 2/2・**Qt 3/3** 合格（クラウド、Xvfb）。Windows のサンプルは流していない | **Qt の eval（`extensions/qt/sample/eval.sh`）: 見逃し 0・誤検出 0**（crash-input・flash-dialog・double-register）。Windows の eval は流していない | Linux のエージェントが SIGTERM で終わるようになった |
| 1.51A | 293 合格（Linux、全部） | 流していない（Windows が要る） | Linux の部分 `statescope-linux` 3 回とも 2/2 合格（クラウド）。Windows のサンプルは流していない | 流していない | エージェントの両 TFM のビルドが通る。期待を外した写しは不合格 |
| 1.50A | 290 合格（Linux。落ちた 2 件は Windows 専用のテスト） | 流していない | 流していない | 流していない | CLI のコマンドの追加だけ |
| 1.12A | 110 合格 | 6/6 合格（1.11A） | 7/7 合格 | 1.11A と同じ検出（flash-dialog の call-twice に連鎖の制約違反が 1 件増えた。仮案-22 の既知の形） | 自己試験で画面の不具合 1、エージェントの弱点 2、画面の作り 2 を発見して直した |
| 1.13A | 114 合格 | 6/6 合格（1.12A、回避を外して既定の設定で） | 7/7 合格 | — | Uptime Kuma 4/4 合格（標準出力のログで） |
| 1.14A | 118 合格 | 6/6 合格（1.13A） | 7/7 合格 | 1.11A と同じ検出 | サンプルの reception2 を like に変えた |
| 1.15A | 120 合格 | 6/6 合格（1.14A） | 7/7 合格 | — | 判定の当てはめ（ExpectValue）の追加だけ。既存の書き方は変わらない |
| 1.16A | 122 合格 | 6/6 合格（1.15A） | 7/7 合格 | — | Uptime Kuma 2/2 合格（秘密でログイン）、記録に値 0 件 |
| 1.17A | 124 合格 | 6/6 合格（1.16A） | 7/7 合格 | 1.11A と同じ検出 | 判定の禁止の処理を変えた |
| 1.18A | 126 合格 | 6/6 合格（1.17A） | 7/7 合格 | 省いた（取り出しの追加だけ。既存の書き方の結果は変わらない） | Uptime Kuma outage 合格、公開 API の最新の状態 1→0→1 |
| 1.19A | 128 合格 | 6/6 合格（1.18A） | 7/7 合格 | 1.11A と同じ検出（Web のアダプタを変えたので流した） | Uptime Kuma outage 合格、異常の監視の名前 `[web-shop]` → `[]`。eval をエージェント無しで流した 1 回目に「preflight failed」なのに `result: pass`・終了コード 0 になる不具合を見つけた（1.19B で直す） |
| 1.19B | 130 合格 | 6/6 合格（1.19A） | 7/7 合格 | 省いた（シナリオ 0 件の実行だけが変わる。シナリオのある実行の判定は同じ） | エージェント無しで `run` → `result: aborted`・終了コード 3 を確かめた。CLI のテストを 1 件足した |
| 1.20A | 132 合格 | 6/6 合格（1.19B） | 7/7 合格（スクリーンセーバーが動いていて UI の操作が各 2 秒。それでも合格） | 省いた（判定は変えていない。`hold` を書かない定義の動きは同じ） | Uptime Kuma 探索 合格、止める・戻すの間 1.1 秒 → 4.1 秒以上 |
| 1.21A | 134 合格 | 6/6 合格（1.20A） | 7/7 合格（スクリーンセーバーあり） | 省いた（判定は変えていない。レポートの図だけ） | 図は eval の記録（stale-notify）で描いて内蔵のブラウザーで見た。サンプルの実行のレポートに時系列の図 7 つと網羅の地図 |
| 1.22A | 135 合格 | 6/6 合格（1.21A、review のシナリオで仕分けを含む） | 7/7 合格（スクリーンセーバーあり） | 省いた（判定は変えていない。仕分けのプロンプトだけ） | 過去の実行 3 つで `triage --dry-run`、文脈が入ることを見た |
| 1.23A | 148 合格 | 6/6 合格（1.22A） | 7/7 合格 | 省いた（判定は変えていない。Web のアダプタは移動の操作と言語の設定を足しただけで、書かなければ動きは同じ。サンプルの Web の端末は合格） | Uptime Kuma navigate 合格、navigate-refused は中断（正しい）。デスクトップの保存の直しは単体テストだけ（自己試験に保存の場面が無い。画面での保存は未確認） |
| 1.25A | 153 合格 | 6/6 合格（1.24A） | 7/7 合格 | 合格（前回と同じ検出。cancel-reuse はシナリオでは出ない既知の形） | Uptime Kuma `covered` 合格（覆われた → 3 回閉じる → 押せる）、`covered-click` で理由 `covered by div.Vue-Toastification__toast-body "…"` で中断、探索 合格（網羅の操作 14/34） |
| 1.27A | 156 合格 | 6/6 合格（1.25A） | 配布物から 7/7 合格（展開した ZIP の `tools/run-sample.ps1`。Release の実行ファイル、書き換えた起動のパス）、`-Bugs flash-dialog` で register が不合格・終了コード 3 | 省いた（判定・アダプタは変えていない。版の番号と文書・配布の仕組みだけ） | `deploy/build.ps1` で ZIP（約 131 MB 展開、SHA-256 付き）、`scan.py` で ok（作業 PC の固有の語 0 件。初回は同梱の node.exe の ICU の文字列と Node.js の配布元の PDB パスを誤検出したので、鍵の形は数字と大小の英字を含むものだけ、PDB パスは自分たちのアセンブリだけを問題にするよう直した。仕込んだ値での検出は確かめた）。配布物のデスクトップ画面が起動しウィンドウが出た。マニュアル 2 つを内蔵のブラウザーで表示（画像 15 枚、目次のリンク切れなし）。AI の要領書の構文の早見表を組み立てて `validate` が通った（初めは `actions` の置き場所を誤っていたのを見つけて直した） |
| 1.36A | 222 合格（`PhaseTests` 14 件を追加） | 7/7 合格（テスター 1.35A、b9f2c3c） | 7/7 合格 | 前回（1.35A 相当、12-06 20:32）と同じ検出。違い 2 セル（race-number が concurrent-register で出た、stale-notify の call-twice が出なかった）は、同じ記録を 1.35A の判定で `rejudge` しても同じ結果なので、判定の変更ではなく実行の揺れ（11 件すべてシナリオ単位で 1.35A と 1.36A の判定が一致） | 試用 E の記録 11 件を `rejudge`: 見かけの合格 1 件 → 不合格、起動し直しの誤った不合格 2 件・後片付けの要確認 3 件 → 合格。試用 E の環境で `server-restart` の旧い形: 自動の再接続なしで不合格・ありで合格。S-8: 題名の無い主ウィンドウの起動・起動直後のクリック（0.9 秒待った）が合格 |
| S1（1.36A のまま） | 222 合格（`CliTests` のシナリオ数 8 → 9） | 7/7 合格（テスター 1.35A。自己試験の定義は変えていない） | 8/8 合格（`server-restart` を含む） | 流した: `check: 12 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261207-231100`）。既存の 10 件の検出は前回と同じ（slow-display × name-hash と stale-notify × name-symbol に `unreached` が加わった。どちらも不合格のまま）。`display-no-reconnect` は `server-restart` が 12 秒であきらめて不合格、`name-check-modal` は `name-symbol` が禁止のダイアログを +5.2 秒で見つけたが `act` が 18 秒で時間切れになり中断（S2 の対象） | 回帰の仕込み: R1（`giveUpAfter` を無視）と R3（押せるまで待たない）を捕まえた。R2（故障の後の規則を実行が無視）はサンプルでは表に出ない（判定の側は単体テスト）。`eval.ps1 -Bugs` を `-File` で渡すとカンマ区切りが 1 つの文字列になっていた（README の例も同じ）のを、カンマで分けるように直した |
| 1.37A | 230 合格（`ModalTests` 8 件を追加） | 7/7 合格（テスター 1.35A、b9f2c3c） | 8/8 合格 | 流した: `check: 12 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261208-000544`）。既存の 10 件と `display-no-reconnect` は前と同じ。`name-check-modal` は `name-symbol` が中断（28.7 秒）→ 禁止のダイアログで不合格（6.8 秒）。`eval.ps1` に「中断でなく不合格」の照合（`$ExpectVerdict`）を足した | S-8: a〜c・e・h〜k 合格、d・f・g（UIA だけで答える形）は 8.6 秒で「ふさがっている」と中断（1.35A は 24 秒の時間切れ）。j は最初、2 回目の `click` が閉じかけの 1 つ目のダイアログに届いて不合格 → 押した後にダイアログが閉じるまで待つように直した。CLI の行の途中に途中の知らせを出して `name ... pass` の行が割れたので、知らせは出さず記録だけにした |
| 1.38A | 235 合格（`WpfControlTests` 5 件を追加） | 7/7 合格（テスター 1.37A、273a6e1） | 11/11 合格 | 流した: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261208-220558`） | 自己試験の `nav` の端末の数 6 → 8 と、単体テストのサンプルのシナリオ数 9 → 12 は、未コミットの切り出しのサンプル（S3）による古い期待値を直した。S-9 `v38-fixes` 5 回連続合格 |
| 1.39A | 237 合格（2 件追加） | 7/7 合格（テスター 1.37A） | 11/11 合格 | 流した: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261208-223504`） | S-9 `v39-read-operate` 5 回中 4 回合格（1 回は起動直後の最初の操作の 2 秒の待ち、観察） |
| 1.40A | 239 合格（2 件追加） | 7/7 合格（テスター 1.37A） | 11/11 合格 | 流した: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261208-230749`） | S-9 `v40-items-cells` 3 回連続合格、S-9 の 28 本は設計どおり（中断・不合格は意図したものと既知の制限） |
| 1.41A | 239 合格（追加なし: 変えたのは Agent・Runner の記録とスクリプトで、Core は変えていない） | 7 本中 6 合格・`lang` 要確認（テスター 3c075a2。`lang` は 3 回中 2 回、ページの切り替えの途中で画面が「なし」の時間 0.54 秒が未定義の閾値 0.5 秒を超えた既知の型（selftest/README「スクリーンセーバー」の項、夜間 23 時台）。観測はテスター版なので今回の変更の経路ではない。3 回目は合格。初回は常駐のエージェントと sut-agent がポート 7700 で衝突して `agent crash`（常駐を止めて流し直した）） | 11/11 合格（`20261208-234420`、記録の `action` に `ms`・`findMs`・`callMs`・`readMs` が入ることを確かめた） | 流した: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261209-000902`）。`eval.ps1 -Bugs race-number -Scenario concurrent-register -Repeat 2` は `check: 2 ok` | `latency.ps1` の「action time」を 1 台の実行で確かめた。VM では未測定 |
| 1.43A | 242 合格（`sync` の検証、`ActionDef.Ordered` の 2 件を追加） | 7 本中 6 合格（テスター 0e74ccf = 1.42A）。`lang` が「要確認」: ページの切り替えの途中で画面が「なし」の 0.6 秒、1.42A と同じ既知の型。`-Scenario lang,live` で流し直して 2 本とも合格 | 11/11 合格（`20261209-091517`。版の番号を上げる前の同じコード）。`concurrent-register` だけ（`20261209-091448`）: 両端末 `sync`・`lateMs` 1、登録の間 3.5 ms | 流した: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261209-093625`） | 2 台の構成は未測定（VM のエージェントの差し替え待ち）。1.43A の配布物を共有フォルダの `update` に写した |
| 1.43B | 242 合格（追加なし: 依存の版だけ） | 7 本中 6 合格（テスター 579f735 = 1.43A）。`live` が「要確認」: ページの切り替えの途中で画面が「なし」の 0.5 秒、既知の型。`-Scenario live` で流し直して合格 | 11/11 合格（`20261212-090452`） | 流した（サンプルの依存を上げたため）: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261212-092623`） | `dotnet list package --vulnerable` で全プロジェクトに脆弱なパッケージ無し、ビルドで NU1903 が出ない |
| 1.44A | 247 合格（`HiddenMainTests` 5 件を追加） | 1 回目 7 本中 6 合格（`lang` 要確認）、起動し直しのフラグの直しの後の 2 回目 7 本中 5 合格（`lang`・`live` 要確認）、2 本だけの流し直しも 2 本とも要確認（テスター 8eb1005 = 1.43B）。どれもページの切り替えの途中で画面が「なし」0.5 秒の既知の型。`desktop` 端末を読むのはテスター版のエージェントで、今回の変更（試験対象のエージェントの UIA）は通らない | 11/11 合格（直しの前と後の 2 回） | `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261212-114338`、直しの前のビルド。直しは起動のときのフラグの初期化だけ） | S-11 の対象で m1-busy・m3-login・m4-minimize 合格、m2-notice は名指しの文で中断（`runs/20261212-111954`） |
| 1.48A | 286 合格（`DraftingTests` 12 件） | 5/7 合格、`lang`・`live` 要確認（画面が `-` の 0.5 秒の同じ揺らぎ。履歴で `lang` は過去 10 回中 9 回、`live` は 9 回中 6 回同じ指摘。2 つだけ流し直しても同じ）。テスター 267b3dd = 1.47A | 11/11 合格（`runs/20261212-230830`）。`observe --draft` をサンプルで UIA で動かして下書き（`runs/20261212-230321`）→ 写しの定義（`sample/tmp-148`、確かめた後に消した）でそのまま合格。S-12 の WinForms の画面の最小の定義（一時フォルダ）で、文字・チェック・コンボ・一覧・ラジオ・Save が全部下書きになった | `check: 16 ok, 0 missed or unexpected, 0 flaky miss`（`runs/eval-20261212-233217.md`。エージェントの中を変えたので流した。操作の記録は既定で無効） | 最初の試しで、画面が切り替わるボタン（`btnNew`・`btnHome`）が窓の Invoked になった（キャッシュの要求でも直らず、WPF が送り主を窓にする）→ 直前のフォーカスで補う。`type` の手順に次の押下の状態が付いた → 区間を 300 ms 前へ |
| 1.47A | 274 合格（`NightlyTests` 7 件。既存の `A_run_that_cannot_reach_its_agent_fails_instead_of_passing` が「何も流さずに合格でない実行が『すべて既知』で 0 になる」誤りを見つけ、直した） | 6/7 合格、`lang` 要確認（同じ揺らぎ）。テスター d30ef87 = 1.46A | 11/11 合格（`runs/20261212-172338`、`history: 0 new … (vs. 10 earlier run(s) with the same labels)`）。サンプルの写し（`sample/tmp-147`、確かめた後に消した）に `known.yaml` と `notify` を書き、`notice-loop` で `register,name-hash`: `result: fail (all findings are known issues)`・終了コード 0・期限切れの表示・通知のコマンドが要約と環境変数を受けた。`known.yaml` を消すと終了コード 3、`1 continuing (seen 3/3 before)` | 省いた（判定は変えていない。足したのは判定の後の印・比較・通知） | 最初の実機の確認で、書き込み中の今の実行の `events.jsonl` を読めず「比べる実行が無い」になった → 鍵を定義（システム名と `labels`）から作るように直した |
| 1.46A | 267 合格（`RunOutputTests` 6 件を追加） | `lang`・`live`・`nav` が「要確認」になりやすい（ページの切り替えの途中に画面が `-` になる 0.5 秒）。1.46A の変更を退けて 1.45A を試験対象にしても同じ割合で出たので、環境の揺らぎ（1.41A・1.42A と同じもの）。残りの 4 本は合格。テスター ae739a5 = 1.45A | 11/11 合格（`--junit` で 11 件の testcase、`runs/20261212-165943`）。`notice-loop` を入れた `register,name-hash` は 2 件とも `<failure type="dialog">` に止めた理由 | 省いた（判定・アダプタ・サンプルは変えていない。変えたのは時系列の図の帯だけ） | `rejudge sample/statescope/runs`: 258 実行を約 7 秒、4 件が変わった（判定の無い中断の実行 2 件と、`MatchView` を入れる前の `notice-loop` の実行 2 件。どちらも正しい差） |
| 1.45A | 261 合格（`DialogHandleTests` 14 件を追加） | 1 回目 6/7（`lang` 要確認）、`lang,live,nav` の流し直しで `live` 要確認（どちらも「ページの切り替えの途中に画面が `-` になる 0.5 秒」、1.41A・1.42A と同じ揺らぎ）。テスター b1682b7 = 1.44A | 11/11 合格（スクリーンセーバー無し。所要は 1 回目の約半分） | `check: 16 ok, 0 missed or unexpected`（`eval-20261212-152240`）。`notice-loop` は全シナリオで `[stopped: reception: dialog 'Notice' appeared 3 times (max 2) …]` | S-11（`runs/20261212-152310`）: `m1-busy`・`m2-notice`（「後で」に 37 ms で答えた）・`m3-login`・`m4-minimize` 合格。確認用の `m1-busy-wait-short`（`stayed open … (wait 1s)`）・`m2-notice-max0`（`appeared 1 times (max 0)`、その後文言を `1 time` に直した）・`m2-notice-off`（未定義＋中断）・`m6`（1.44A から不合格）は想定どおり。スクリーンセーバーの下で流した 1 回目（`runs/20261212-122030`）の `still open 2.1s after the answer` は、操作 1 回 2 秒の遅さのせいだった |
| 1.42A | 240 合格（`ActionKeys` の 1 件を追加） | 7 本中 5〜7 合格（テスター 3c075a2）。`lang` と `live` が「要確認」になることがある: どちらもページの切り替え（`NavLive` など）の途中で画面が「なし」の時間 0.5〜0.6 秒が未定義の閾値 0.5 秒を超えた既知の型。通しで 3 回（`lang` 2 回・`live` 2 回が要確認）、`-Scenario live,lang` で 3 回（1 回目は両方合格）。スクリーンセーバーは動いていない（preflight）。切り替えの間に動くのはデスクトップ画面とテスター版のエージェントで、今回変えたホストのコードは接続（Connect）より後にしか通らないので、今回の変更の経路ではないと判断した。1.41A では `live` は 2 回とも合格だったので、揺れが増えたかは見張る | 11/11 合格（`20261209-055957`。使い回しを確かめた: `concurrent-register` の両端末の操作は全部 `reused`、全体で 7 回は画面の直後で探し直し） | 流した: `check: 15 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261209-062603`） | 2 台の構成（VM 1.42A）: `concurrent-register` 10 回中 5 回検出（`eval-20261209-063400`。1.41A は 0 回、`eval-20261209-055236`）。VM の `btnSubmit` の ms 中央値 550 → 196 |
| S3 準備（1.37A のまま） | 変えていない（製品のコードは同じ） | 変えていない | `sample/statescope-lan` の模擬で `register`・`concurrent-register`・`server-restart` 合格 | 1 台の上の模擬（エージェント 2 つ: `local` 7700 と VM 役 7701、VM 役は配布物のエージェント、display・reception2 は配布物のパスから `--server` 付きで起動）で `nightly.ps1` を 3 回。1 回目（サーバーのポートを 5081 に変えて `--server` が効くかを見た）: VM 役の display は 5081 の Board に出たが、`--server` の無い PC 側の受付が 5080 に行って全不合格（模擬の作り方の誤り。夜間の報告は終了コード 1 と見逃しの一覧を正しく出した）。2 回目（サーバーを `127.0.0.1` で待ち受け）: `check: 7 ok, 5 missed`。`localhost` の `::1` で毎回 2 秒待ったため（起動 0.5 → 2.2 秒、登録 0.1 → 2.2 秒）。`make-defs.ps1` の待ち受けを `0.0.0.0` から `http://*:5080` に直した。3 回目（`localhost`）: `check: 12 ok, 0 missed or unexpected, 0 flaky miss`（`eval-20261208-090224`、12 分）。`name-check-modal` は不合格のまま、禁止のダイアログより先に次の `click` が「ふさがっている」（3.0 秒）で断られた（時間の揺れ。1.37A の eval では先に止まった） | 遅延（`rt − t`）はループバックで中央値 0.2〜0.3 ms・最大 10.5 ms、時計のずれ 0（同じ PC）。証拠の画像の数・最小の大きさが表に出ることを確かめた。本物の 2 台目・LAN・ファイアウォール・ロックは未確認（確かめていないこと） |
| 1.35A（1.33A〜1.35A をまとめて） | 208 合格（U-3 の 6 件、U-1 の 11 件、U-2 の 13 件）。Python のプローブのテスト 6 件・Node の試験 1 本も合格（それぞれ 5 回続けて） | 7/7 合格（テスター 1.32A、25d8963。新しい `desktop-fail-stop` を含む）。スクリーンセーバーが動いている間は `nav` / `live` / `lang` に画面の切り替えの途中の未定義 0.5 s（要確認）が出た。止まってから流し直して 7/7 | 7/7 合格（C# のプローブが `auto` で有効。`name-symbol` の命令も届く） | 流した。検出は前回と同じ（race-number だけ見逃し: スクリーンセーバー中で 2 台の登録の間隔が 2.02 s、前回 0.04 s。環境の要因）。不合格のシナリオは `[stopped: …]` で止まり、後ろの `unreached` が出なくなった | ゲーム（試用 A）で PB2 の `practice` が 204 s → 2.7 s（止める）/ 40.6 s（giveUpAfter だけ）、バグ無し＋giveUpAfter は合格。R1・R3 の記録の rejudge で直前の操作の節。自己試験の拡充の効果は回帰を 9 つ仕込んで測った（[selftest/README.md](../selftest/README.md)「拡充の効果」）: 新シナリオだけが Runner の止め方の回帰 3 つを捕まえた。コミット b9f2c3c の後、テスター版を 1.35A に作り直して自己試験 7/7（2 回）、サンプル 7/7（スクリーンセーバー無し） |
| 1.32A | 178 合格（T-6 のテスト 2 件を追加） | 6/6 合格（テスター 1.31A、8830037） | 7/7 合格 | 省いた（判定とアダプタの読み取り（Observe）は変えていない。変えたのは `inspect` だけ） | 実際のエージェントで確かめた: サンプルの写しの表示端末のモデルにプローブのキー `board.waiting` を足し、`check --launch` を 1.31A と比べた。1.31A は `MISSING board … 0 matches`・1 problem・終了コード 3、1.32A は `ok  board  probe value  reported by the probe  waiting=0`・`check: ok` |
| 1.31A | 176 合格（＋Python のプローブの往復のテスト 2 件、3 回とも合格） | 6/6 合格（1.29A。live の `LiveBusy` を通らず状態の網羅 8/9、前にもあった形） | 7/7 合格（`name-symbol` は `do: { probe: new }` で入力の画面へ。エージェントのログに `probe command sent to 1 connection(s)`） | 前回（1.30A）と同じ検出。違いは call-twice の 2 か所（slow-display に `constraint-open` が出た、flash-dialog の連鎖の制約違反が出なかった。どちらも 1.28B にもあった仮案-22 の既知の揺れ）。命令に書き換えた `name-symbol` も name-exception を検出 | 1 回目のサンプルの実行で遷移 13（前回 14）: 受付の `Sending -> Sent` を読み落とした（送信中は一瞬で、命令とは別のシナリオでも出る時間の揺れ。版を上げた後の実行では 14） |
| 1.30A | 168 合格 | 6/6 合格（1.29A） | 7/7 合格（`register` は表示端末の `args` を上書き） | 前回（1.28B、14:39）とすべてのセルが同じ検出（サンプルとアダプタを変えたので流した。仕込んだ 9 個を検出、cancel-reuse はシナリオでは出ない既知の形） | サンプルの写しで: 受付だけに `flash-dialog` を入れた `lw-flash` が禁止状態で不合格、サーバーに `double-register` を入れて `restart` した `lw-restart` が重複で不合格（起動し直した後も上書きが効いた。エージェントのログに `launching with the scenario's args / env` が 2 回）、上書きの無い `call` と `register` は合格。記録の `launch.launchWith` は `env` の名前だけ。失敗する初期化コマンドで `exitCode: 3`・`stdout`・`stderr` が記録に残った |
| 1.29A | 162 合格 | 6/6 合格（1.27A） | 7/7 合格 | 流さず、直近の eval の記録 11 件（14:31〜14:39、1.28B のエージェント）を新しい判定で `rejudge` した: 全シナリオの結果が同じ。時間切れの文が新しい形で出た（例 `display did not reach Listing within 3s (was Empty); closest at +1.1s on screen Board: lstWaiting.count was 0 (expected >= 1)`、受付が落ちる `crash-input` は `screen Done never appeared (seen: Edit)`） | 判定の文と `detail` だけの変更（結果は変えない）。再判定で、状態とステップの `expect` が同じキーで外れると 2 つ並ぶのを見つけ、1 つにまとめた（`expected >= 1, = 2`） |
| 1.28B | 156 合格 | 6/6 合格（1.27A） | 7/7 合格 | 前回（1.26A 以降の 08:36）と同じ検出（UIA のアダプタを変えたので流した。仕込んだ 9 個を検出、cancel-reuse はシナリオでは出ない既知の形。揺れは 2 か所: slow-display の call-twice で前回出た `constraint-open` が今回は出ず、flash-dialog の call-twice に連鎖の制約違反が 1 件。どちらも仮案-22 の既知の揺れ） | 試作 S-6（`prototype/S6-HelperWindows/`）: `python.exe` を新しいコンソールで起動したときだけ `PseudoConsoleWindow`（持ち主あり、タイトル空）が見えた。使い捨ての定義（`python.exe` で Tk のウィンドウ）で、1.27A のエージェントでは `check` が `dialog  is open`・実行が要確認、1.28B のエージェントでは `check: ok`・合格。`ConsoleWindowClass` はこの PC では見えなかった（一覧には入れた） |
| 1.28A | 156 合格 | 6/6 合格（1.27A） | 7/7 合格 | 省いた（判定・アダプタは変えていない。エージェントの起動オプションだけ） | `--keep-awake` 付きのエージェントを別のポート・パイプで起動し、`CallNtPowerInformation(SystemExecutionState)`（管理者不要）で、起動前 0x0 → 動作中 0x3（システム・ディスプレイ）→ 強制終了後 0x0 を確かめた。ログに `keep-awake on`。`powercfg /requests` は管理者が要るので見ていない。実際に無操作で置いてロック・画面オフが起きないかは未確認（利用者の試験機で） |
| 1.27B | 156 合格 | 6/6 合格（1.27A。desktop-run に足した行の確かめを含む） | 7/7 合格（リポジトリのビルド）。配布物 1.27B から `-Scenario register -Bugs flash-dialog` で `planted bugs ON`・register 不合格・終了コード 3・`labels: bugs=flash-dialog` | 省いた（判定・アダプタは変えていない。配布物のスクリプトとサンプルの説明用の辞書だけ） | 原因の再現: 旧スクリプトは `[CmdletBinding()]` が無く、`-Bugs=flash-dialog`・全角の空白入り・名前の誤りが `$args` に入って黙って無視された（引数の結び付けだけを取り出して確かめた）。直した後、それぞれエラーで止まることを確かめた。配布物を作り直し、`scan.py` ok。マニュアルは日本語・英語とも内蔵のブラウザーで表示し、図の文字のはみ出しを JS で測って 2 か所直した、表を 4 列にまとめた、目次のリンク切れなし |
| 1.26A | 156 合格 | 6/6 合格（1.25A） | 7/7 合格 | 1.11A と同じ検出（UIA のアダプタを変えたので流した。flash-dialog の call の連鎖の制約違反が今回は出なかった。仮案-22 の既知の揺れ） | この版のエージェントで、自己試験の定義の一時的な写し（`all: true` の要素を 4 つ足したもの）の `desktop-run` が合格。実行の一覧の行の状態 `[]` → `[WAITING]` → `[RUNNING]` → `[PASS]`、行の ID `[name-hash]`、`path` 無し（ウィンドウ全体）でも数 1、`all` の要素を押して最初の1つが選ばれた。`check` で 0 件の `all` の要素が MISSING と出た（Web の `all` も同じ）のを直し、直した後の `check` で `ok … (all) 0 matches` を確かめた |
| 1.24A | 152 合格 | 6/6 合格（1.23A） | 7/7 合格 | 省いた（判定は変えていない。探索の操作の種類と check の引数を足しただけ） | Uptime Kuma 探索 合格（goto 5 回・reload 2 回）、`check --goto` で奥の URL の画面を確かめた、ほかのオリジンは断った |

### 一気に進めた拡張の品質のまとめ（2026-12-06、1.13A〜1.22A）

- 10 版（機能 9、不具合の直し 1）すべてで、単体テスト・自己試験（前の版がテスター）・サンプル 7 シナリオが合格。判定・アダプタを変えた版の eval は、1.11A と同じ検出（flash-dialog の連鎖の制約の 1 件の揺れは仮案-22 の既知の形）。
- 関門が見つけた問題: 1.19A の eval をエージェント無しで流して、事前診断の失敗でも「合格」・終了コード 0 になる不具合を発見（1.19B で直し、CLI のテストを追加）。自己試験は 1.12A で画面・エージェントの問題 5 件を見つけた後、1.13A 以降は回避を外したまま毎版合格。
- 実地の確かめ: Uptime Kuma で G-7 / G-11 / G-8 / G-1 / G-12 を毎版流して合格。図（1.21A）は内蔵のブラウザーで見て 2 点直した。
- 弱いところ: 1.20A〜1.22A の途中からスクリーンセーバーが動き、UI の操作が各 2 秒（合格はしたが時間に敏感な検出は弱くなる）。AI の仕分け（1.22A）は `--dry-run` だけで、実際の AI の答えの質は未確認。eval を省いた版（判定を変えていないもの）は理由を表に書いた。
- 次の版: P-6 は 1.23A〜1.24A で入れた（残りは MCP の `check_screen` の `goto`）。G-13 は 1.25A、G-1 の UIA の `all` は 1.26A で入れ、Uptime Kuma の評価の案はすべて済み。次は利用者が「次の作業」から選ぶ。

## 次の作業

000000000. **次のステップ（2026-12-12）**: [検討](proposals/next-steps-2026-12-12.md)。利用者が推奨案で決めた。**段 1（1.46A）・段 2（1.47A）・段 3 の G-1（試作 S-12 → 1.48A、`observe --draft`、WPF・WinForms）は済み。** 次: (1) 利用者が自分の手でサンプルか業務アプリを `observe --draft` で操作し、下書きの取りこぼし・余分を見る（[仮案-83]・[仮案-84] の確かめ）、(2) Web の端末の記録（Playwright のページのイベント、1.49A の候補）、(3) G-2（観測からモデルの提案）。自己試験の `lang`/`live` の揺らぎ（画面が `-` の 0.5 秒）は、テスターが 1.47A になったので `selftest/statescope/known.yaml` で既知にできる（ただし本当に直すべきかを先に見る）。
00000000. **モーダルのダイアログの扱い（2026-12-12）**: [検討](proposals/modal-dialog-handling-2026-12-12.md)。S-11 は済み（[結果](../prototype/review/spike-S-11-2026-12-12.md)）。**1.44A（D-0・D-2・D-3）は入れた**（b1682b7、D-6 は急がない）。**1.45A の D-1 は入れた**（推奨案、[検討](proposals/design-D1-dialog-handle-2026-12-12.md)）。残り: スクリーンセーバーの無い状態での関門の流し直し、(3) `WM_CLOSE` で閉じる（D-5 の案 C）を端末ごとの許可で認めるか、(4) WPF の `type` が前面を移すことへの対処、D-6。利用者が決めること: (2) D-1 の書き方、(3) `WM_CLOSE` で閉じる（D-5 の案 C）を端末ごとの許可で認めるか、(4) WPF の `type` が前面を移すことへの対処（試作で WinForms と別の入れ方を測る）。
0000000. **90 分の試行で残った課題の検討（2026-12-08、1.40A のまま。コードは変えていない）**: [検討](proposals/nightly-trial-issues-2026-12-08.md)。記録（84 実行）を読み直して、(4) `race-number` の揺れは環境でなくツールの制限と分かった: VM の端末への操作は 1 回 0.3〜2 秒（PC の端末は 0.03〜0.06 秒、往復は 1 ms 未満）、`concurrent-register` の 2 つの登録が 0.17〜1.37 秒離れ、競合の窓 0.3 秒に入らない。2 台の構成で 5 回中 1 回しか見つけていない（`missed (flaky)` で関門は黙って通る）。案: N-1 操作の時間の内訳を記録に（小）→ VM で測る → N-2 読み取りで見つけた要素を操作に使い回す（中）→ N-3 `parallel` の時刻合わせ（準備してから時刻 T に呼ぶ、中）。(2) は N-4 エージェントが接続のときに自分と対象のプロセスの資源の数を返す、(3) は N-5 証拠の画像の表をまとめと外れだけに。**利用者が決めること**: E（3 晩）の前に N-1〜N-3 に手を付けるか（推奨: 付ける）、N-3 の書き方、N-4 で記録に入れる数。→ 利用者が「N-1 から始める」と決め、**N-1 は 1.41A で入れた**。次: VM で測る（[sample/lan/README.md](../sample/lan/README.md) の D3: VM のエージェントを 1.41A の配布物に差し替え、`eval.ps1 -Defs sample/statescope-lan -Bugs race-number -Scenario concurrent-register -Repeat 10` → `latency.ps1` の「action time」。`eval.ps1 -Scenario` は 1.41A で足した）。`find` が大きければ N-2、`call` なら対象の UI スレッド、`rest` なら通信かエージェントの中の待ち。その結果で N-2 / N-3 の範囲を決める。 → **VM で測った（2026-12-09）**: 原因は要素を探す時間（VM の `btnSubmit` の find 455 ms、2 つの登録の間は 221〜525 ms、10 回中 0 回検出）。**N-2 は 1.42A で入れた**。VM で 1.42A を測った: 10 回中 5 回検出（1.41A は 0 回）、VM の `btnSubmit` の ms 550 → 196。次: N-3（`parallel` の時刻合わせ。先に `prototype/` で 2 台の揺れを測る spike、書き方は利用者が決める）。 → **利用者が「`sync: true` で」と決め、N-3 は 1.43A で入れた（2026-12-09）。次: VM のエージェントを 1.43A に差し替え（D4。配布物は共有フォルダの `update` に写した）、D5 のとおり `concurrent-register` を 10 回流す（`sample/statescope-lan` のシナリオは写し済み）。10 回とも見つけたら `eval.ps1` の `$Flaky` から `race-number` を外し、[仮案-75] を確定する。** → **spike S-10 を作った（2026-12-09、利用者の依頼「次のステップを進めて」）**: [結果](../prototype/review/spike-S-10-2026-12-09.md)。この PC では `Task.Delay` だけは −1〜+7 ms、`Task.Delay(残り − 20 ms)` の後に回すと 0.01 ms 以下、ループバックの 2 者の差 0.00 ms。exe と `vm-s10.ps1` を共有フォルダの `s10` に置いた。**次: 利用者が VM の管理者の PowerShell で `\\VBOXSVR\ss\s10\vm-s10.ps1 -Pc <PC のアドレス>` を流し、PC から `timedcall probe <VM> 7710 30 300` で測る。並べて N-3 の書き方を決めてもらう（案は spike の結果の下、推奨は `parallel` の隣の `sync: true`）。** → **VM で 1.43A を測った（2026-12-09）: 10 回中 8 回検出。押し始めはそろった（`lateMs` はほぼ 0）が、VM の Invoke の呼び出しが 23〜303 ms 揺れ、2 つの登録の間が窓 300 ms を超えた 2 回を見逃した（詳しくは上の 1.43A の段落）。**
000000. **WPF の標準コントロールの対応範囲（S-9、2026-12-08）**: [結果](../prototype/review/spike-S-9-2026-12-08.md)。利用者が「全部を順に」と決めた。**1.38A・1.39A・1.40A（W-1〜W-11）はすべて入れた。** 利用者の指示で S3 の作業と 1 つのコミット 3c075a2 にした。テスターを 3c075a2 に更新し、自己試験 7/7 合格（2026-12-08）。次:(2) 実際の WPF の業務アプリ（試用 B）で、仮案-68〜73 と、閉じたコンボの選択・起動直後の最初の操作の待ちを確かめる。(3) 残り: 右クリックのメニュー・`Click` のイベントで書いたトグル・リッチテキストへの入力・仮想化した一覧の全部を読むことは、対象側の改造（プローブ）で補う（S-9 の結果の「小さな改造」）。WinForms とサードパーティのコントロールは別のスパイクで。
00000. **改善のステップ**（[検討](proposals/improvement-steps-2026-12-07.md)、2026-12-07）: 利用者が「S1 から始める」と決めた（順番は推奨どおり）。**S1・S2（1.37A、X-10 は案 B）は済み**。S3（夜間の無人運用のリハーサル）は、2 台目を Windows の VirtualBox の VM に決め、仕組みと手順書を作った（[sample/lan/README.md](../sample/lan/README.md)）。手順書の A〜D は済み（2026-12-08、main から 2 台で 8/8 合格）。90 分の連続運転の試行（手順書の D2）は済み（2026-12-08、問題なし）。次は**タスク スケジューラーで 3 晩回す（E）**。朝の `nightly-*.md` を見て、ロック・電源・遅延・時計のずれ・証拠の画像の問題を拾い、S-4 の残り（手順書の F）を記録する。**まだ聞くこと: §6 の 3 の `claude -p` の利用方法（本物の仕分けを 1 回）と、4（S4・S5 の対象）**。
0000. **（1.37A で X-8・X-9・X-10・X-3・X-4 は済み）故障パターンの拡張の続き**（[検討](proposals/failure-patterns-and-extensions-2026-12-07.md) §4）: 1.36A（X-1・X-2・X-5）は済み。次は 1.37A: X-8（操作を切り離し、モーダルが開いたら「途中」で戻す）・X-9（ふさがりの局面、Win32 で窓を読む、UIA の待ちの上限）・X-3（ダイアログをクラス・AutomationId・本文・中の要素で見分ける、未定義の文に窓の記述）・X-4（要素の `in:`）。先に S-8 に持ち主の無いダイアログ・WPF のモーダルへの `WM_CLOSE`・UIA の待ちの上限を足して確かめる。**X-10（Win32 のメッセージで標準のダイアログのボタンを押す）は CLAUDE.md の取り決めと SECURITY.md の変更なので、利用者が決める。** その後 X-6・X-7 の待ちの書き方、X-11 の故障の注入: stop / suspend / 通信の中継（版の番号は S-9 の W の後。2026-12-08 に 1.38A を W に使った）。
000. **使い勝手の磨き込み（2026-12-06、利用者が「測り直しと T-6 を並行」と決めた）**: 案: [proposals/brushup-with-real-trials-2026-12-06.md](proposals/brushup-with-real-trials-2026-12-06.md)。済: 1.32A T-6、試用 A の測り直し（[結果](proposals/trial-pygame-game-2026-12-06-retrial.md): 通し 4.5 分 → 2 分 26 秒、誤検出 0/24、仕込み 2/2、履歴の不具合 2/5（単体テストは 5/5、単体テストに無いバグを 1 件）、曲を変えても定義を直さずに全合格。新しい案 U-1〜U-10）。**1.33A U-3・1.34A U-1・1.35A U-2 は済み**（[検討と実装の記録](proposals/design-U1-U3-2026-12-06.md)、効果: PB2 の practice 204 s → 2.7 s）。次（利用者が選ぶ）: 推奨は T-8 → U-5・T-10・T-9 → 試用 B（WPF の業務アプリ）。関門の穴（`giveUpAfter` の実行時・借りた端末の案内、selftest/README「拡充の効果」）を埋めるかも選ぶ。試用 A の対象側は、同梱のプローブを 1.34A に差し替えると自前の有効化の関数とクラッシュ時の 0.3 s の待ちが要らなくなり、曲の終わりを待つ到達に `giveUpAfter: 3s` を付けられる（対象のリポジトリの作業）。T-5 は試用 C の後。
00. **運用試行（Pygame のゲーム、1.27B）の改善案の高優先度を入れる**（2026-12-06、利用者が推奨の順で進めると決めた。**1.28B T-4・1.29A T-1・1.30A T-3・1.31A T-2＋T-7 はすべて済み。** 次: 利用者が試用の対象（Pygame）で 1.31A の配布物を使い、対象の中の決め打ちの自動操作を `do: { probe: … }` と `reach` の繰り返しに置き換えて、T-1〜T-4 の効果をまとめて確かめる（検討の §7）。その後は検討の §6 の中優先度（T-6 `check` でプローブの値を MISSING にしない、T-8、T-5、T-10）か、公開の準備（下の 0.）。）案: [proposals/trial-pygame-game-2026-12-06.md](proposals/trial-pygame-game-2026-12-06.md)、検討: [proposals/trial-pygame-game-2026-12-06-study.md](proposals/trial-pygame-game-2026-12-06-study.md)。推奨の順: 1.28B T-4（補助ウィンドウの除外）→ 1.29A T-1（到達のタイムアウトに外れた条件）→ 1.30A T-3（`setup.launchWith`、初期化コマンドの出力の記録）→ 1.31A T-2＋T-7（命令用のパイプ `do.probe`、Python のプローブ。先に `prototype/` で試作）。利用者が検討の §8（範囲、T-3 の書き方、T-2 の線の形）を決めてから、spec に書いて実装する。仮案の番号は 55（T-2 の線の形）・56（T-3 の書き方）を予約済み（T-1 は 57 を使った）。
0. **公開: https://github.com/wizardvyrn-sketch/StateScope**（反映の手順は [publishing.md](publishing.md) §2）。反映した版: 1.31A（2026-12-06、`v1.31A`、初回。脆弱性報告を有効にし、匿名で確認）、1.32A〜1.36A（12-07、`v1.36A`）、1.37A〜1.42A（12-09、`v1.42A`）、1.43A（12-09、`v1.43A`）、1.44A〜1.45A（12-12、タグなし。送る前に文書を公開の読者向けに整理した: README の既知の制限を今の状態だけに、CLAUDE.md の状態の行を短く、publishing.md を公開後の手順に）。各回とも `deploy/scan.py --tracked` は ok、公開側の CI は成功。タグを付けた回は release.yml の ZIP を認証なしで取り直してハッシュの一致と `scan.py` の ok を確かめた。旧非公開リポジトリはアーカイブせず、開発の履歴として使い続ける。1.46A〜1.48A（公開 e4ed1cd = 開発 c336612）、1.49A（12-13、タグなし。公開 a9e3b49）、1.50A〜1.60A（12-13、タグなし。公開 4a98c88。送る前に文書を整理した: 追跡の台帳の道具〔別のプロジェクト〕の名前と内部の ID を文書から外し、一般的な言い方にした。`scan.py --tracked` は ok〔クラウドでは git の名義を外して流した。利用者の PC の語の点検は手元でだけできる〕。Windows の関門の全部の合格は 1.58F まで、1.59A・1.60A は Linux の単体テストだけ）。**公開の基点**（次の差分は `git diff <開発の基点> HEAD`）: 公開 4a98c88 の木 = 開発 ca46288 の木（1.60A）。
1. **利用者が Uptime Kuma の評価の案から次に入れるものを決める**（[oss-eval](proposals/oss-eval-uptime-kuma-2026-12-05.md) §4、§7）。済: G-3（1.9A）、G-4・G-6（1.8C）、G-5（1.11A）、G-7（1.13A）、G-2（1.14A）、G-9（1.15A）、G-11（1.16A）、G-10（1.17A）、G-8（1.18A）、G-1（1.19A は Web、1.26A で UIA）、G-12（1.20A）、G-13（1.25A）。**すべて済み。** 1.26A の続き: テスター版を 1.27A（f6cab62）にし、自己試験の `desktop-run` に実行の一覧の行の確かめ（`rowIds` / `rowStatus`、`all: true`。流す前 0 行、終わると `[name-hash]` / `[PASS]`）を足した（済、2026-12-06、6/6 合格。記録で `[]` → `[WAITING]` → `[RUNNING]` → `[PASS]` の値を見た）。MCP の `check_screen` の `goto`（P-6 の残り）。
2. **利用者がテーラリング・ガイドを読み、自分の対象で試す**（[tailoring.md](tailoring.md)。Claude Code に「statescope-tailor で〇〇に合わせて」と頼む）。ルールの過不足、仮案-46・47 を確認する。出来事の値で絞る条件（`when: { event, where }` のような）を足すかを決める（今はプローブの側で名前に条件を入れる）。
3. **ロードマップの残り「全体を見せる」**: E-1 時系列の図・E-2 網羅の地図は 1.21A で入れた。利用者が report.html の図を見て、見やすさ（帯の色、点の大きさ、地図の並べ方）を確かめる。E-3 仕分けへの文脈は 1.22A で入れた（実際の AI での仕分けの質はまだ確かめていない。`--dry-run` でプロンプトだけ見た）。
4. **利用者が 1.4A〜1.10A を自分のシステムで試し、仮案を確認する**:
   - 1.4A: 開発中の確認（エージェントを `--allow-attach` で起動 → 自分のアプリを起動 → `run --attach … --watch`）、`check`、手動試験の観測（`observe`。`observing … from now` が出てから操作する）。仮案-30〜34。
   - 1.5A: ログの行・プローブで `events` を書き、制約のきっかけにする。仮案-35、36。
   - 1.6A: 読み取りの API を `adapter: http` で読み、画面の一覧と `agreements` で突き合わせる。仮案-37、38。
   - 1.7A: 実際のコンソールで `observe` を流し、操作しながら文を打って印を付ける。デスクトップの「確かめる」「借りる端末」を触る。仮案-39、40。
   - 1.8A: モデルに `actions` を書き、`run --scenario <探索のシナリオ> --episodes 5 --shrink` を流す。故障の注入を使うなら、人が使わない端末にだけ `faults` を書く。仮案-41〜45。
   - 1.9A: 画面に依らない相手の条件 `then.expect`。
   - 1.10A: 自分の対象にプローブを入れる（C#、ブラウザーの JS、Node.js）。エージェントのログで `probe pid=… -> terminal …` を確かめる。仮案-46、47。
   - 1.11A: 遅い相手への制約を `within` だけで書き、シナリオの最後の到達の待ちを外す。`waiting for N constraint deadline(s)` と待つ時間を見る。仮案-48（待ちの上限 30 秒、決まらなければ要確認）。
5. 次の機能案の候補（[proposals/feature-proposals-2026-12-05.md](proposals/feature-proposals-2026-12-05.md)。P-1 は 1.5A の `events` で入れた）: P-2 の残り（開始の時点の禁止状態による隠れ、印より前の操作）、P-6（決まった URL へ行く操作。`check` で奥の画面を見るのにも要る）、デスクトップ画面への `--watch`。
6. **利用者がデスクトップ画面を実際に触って確かめる**（見た目、操作の流れ、文言。「確かめていないこと」のデスクトップ画面の項目）。直したいところを挙げてもらう。
7. **利用者が「仮案の一覧」を確認する**（特に ★。デスクトップ画面は仮案-26〜29）。変える仮案は、spec の該当章とコードを直す（`仮案-` を grep）。
8. 利用者の手で確かめる: トレイ常駐のエージェント、`report.html` の見た目、`claude -p` を実際に呼ぶ分類、MCP サーバーを Claude Code に登録して使う。
9. S-5（基準の実測）と §10 の比較。Claude の利用方法（API キーかサブスクリプション）と費用を決めてから。
10. 複数の PC（LAN、端末3台）での遅延と動作（S-4 の残り）。→ S3 で VM を使って測る（上の 00000.、手順書 [sample/lan/README.md](../sample/lan/README.md) の F）。
11. 運用試行（実案件に近いシステムで使う）。公開するかの判断は [publishing.md](publishing.md) §2 の点検項目で行う。公開の作業は同 §3（private のリポジトリを public に切り替えず、1 コミットの新しいリポジトリを作る）。

## 動かし方

```
dotnet build StateScope.slnx
dotnet test StateScope.slnx
dotnet run --project src/StateScope.Host -- token new sample/statescope/secrets/agent.token   # 初回だけ
src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe --token-file sample/statescope/secrets/agent.token --no-tray
dotnet run --project src/StateScope.Host -- run sample/statescope
src/StateScope.Desktop/bin/Debug/net10.0-windows/StateScope.Desktop.exe --defs sample/statescope   # デスクトップ画面
powershell -ExecutionPolicy Bypass -File sample/eval.ps1
```

OSS の題材（Git に入れない。手元で作り直す）: Gitea は `oss-samples/gitea/init.ps1`、Uptime Kuma は `oss-samples/uptime-kuma/README.md` の手順（取得、初期データ、`eval.ps1`）。

## 確かめていないこと

- 1.49A: 子のプロセスの要素の操作は WebView2 の 1 例（WPF + React）だけ。Electron・CEF、子のプロセスが自分の窓を別に出す作り、対象のプロセスが子より先に終わる場合は未確認。**要素ツリーの保存（`explore`・証拠の `-tree.json`）で、Web の部分が古い内容（読み込み中の表示）だった**。同じ時点の画像と、画面の判定・値の読み取り（個別の探索）は正しかった。原因（ツリーを取る経路のキャッシュか、Chromium の木の更新の遅れか）は未調査。WebView2 の画面の操作の記録（`observe --draft`）は対象のプロセスのイベントしか聞かないので、たぶん取れない（未確認）。
- 1.48A: 製品のエージェントでの操作の記録は、UIA の操作機能で動かした場合（サンプルの受付、S-12 の WinForms の画面）だけ。**人が手で操作した場合は、試作 S-12 の記録プログラムでだけ**確かめた（製品のエージェントでは未確認。押すと消える WPF のボタンを直前のフォーカスで補う道は、UIA の Invoke でも WPF がフォーカスを移したので通ったが、マウス・キーボードでは見ていない）。ダイアログの記録は製品では未確認（UIA で押すと止まるため、S-12 の手での操作だけ）。Web の端末、WPF・WinForms 以外の作り方、大きな画面での遅さ、デスクトップ画面からの使用（未実装）は見ていない。下書きの `within` の妥当さは 1 件だけ。
- 1.47A: 履歴・既知・通知は、サンプルの写しで 1 晩分ずつ流しただけ。実際の夜間の連続の実行（何晩も、手で流した実行が混じる `runs/`）、Teams・Slack・メールに送る実際のコマンドは試していない。デスクトップ画面は履歴・既知を計算する（`Runner`）が、画面には出していない（レポートには出る）。
- 1.46A: JUnit の XML は、XML として読めることと属性・中身を単体テストとサンプルで見ただけ。実際の CI（GitHub Actions・Azure DevOps・Jenkins）のテスト結果の画面に読ませてはいない。まとめて再判定は 1 つの定義フォルダの実行だけ（実行ごとに違う定義のフォルダを指す記録は、単体テストの経路だけ）。
- 1.45A: スクリーンセーバーを閉じるのは、エージェントの起動のときに動いていた Mystify（D3D、`WM_CLOSE` で窓だけ消えるのでプロセスを終わらせた）で確かめただけ。実行の途中で動き出したものを 0.5 秒ごとに閉じる道は通っていない（`--keep-awake` のエージェントを動かした約 60 分のあいだ、スクリーンセーバーは動き出さなかった。電源の要求で止まったのか、利用者が操作していたのかは分からない）。GDI のスクリーンセーバー（`WindowsScreenSaverClass`）、写真のスクリーンセーバー、ポリシー・ロックつきで警告だけ出す道も見ていない。WinForms・Win32 のダイアログへの答え、Win32 の `button:` の要素での答え、`probe` での答え、`parallel` の中のステップの `dialogs`（`on` の端末だけ見るので効かない）、探索のシナリオでの答えは見ていない。

- 1.38A〜1.40A（S-9）: 確かめたのは 1 つの試験用の WPF アプリ（.NET 10）だけ。WinForms・Win32・サードパーティ（DevExpress・Telerik など）のコントロール、高 DPI、英語以外の書式（カレンダーの日の名前）は未確認。ポップアップの見分け（仮案-68）は WPF の Popup だけで測った。
- 観察（1.39A・1.40A の S-9）: 起動直後の最初の操作が、ときどき（14 回中 2 回）UIA の呼び出しで約 2 秒待って `pending` になり、2 秒の到達の待ちを越えた。どちらも「returned after 2.0s」。試験用アプリは参照要素が約 150 と多く、起動直後の探し直しと重なった可能性がある（未調査）。

- S3（2 台構成）: 本物の 2 台（PC＋VirtualBox の VM、ホストオンリー）で、すべての口での待ち受け・ファイアウォールの規則・遅延・時計のずれは見た（2026-12-08）。VM を起動し直した後のエージェントの自動起動、VM の自動サインインとロック、実際の有線・無線の LAN、`nightly.ps1` のタスク スケジューラーからの起動、`-WakeToRun`、ロックされた PC での実行、LogonUI でのロックの見分けは未確認。

- 1.37A: ふさがない操作・ふさがり・Win32 のボタンは、S-8 の試験用アプリ（WPF・WinForms の `MessageBox`）とサンプルの `name-check-modal` だけで確かめた。Qt・Electron などの対象のモーダル、`MessageBox` 以外の `#32770`（ファイルを開くダイアログなど、ボタンの ID が違う）、1 秒を超えて戻る普通の操作が `pending` と記録されること（[仮案-64]）、5 秒の UIA の時間切れにかかる大きな画面（[仮案-65]）、2 台の PC にまたがる形は見ていない。ふさがりの間の `check`（要素を探さず窓だけ返す）と `tree` の証拠（誤りを返す）は、コードだけで実機の場面を流していない。WPF・WinForms の部品で作ったモーダルを、ふさがりの間に答える方法は無い（プローブの命令で答える）。

- 1.36A: 局面と故障の後の到達は、単体テスト・試用 E の記録の `rejudge`（11 件）・試用 E の環境での `server-restart` の旧い形（自動の再接続あり / なし）で確かめた。起動中の上限（10s）を超えて起動する対象、起動の途中に題名の無い窓（スプラッシュ）を出す対象での主ウィンドウの乗り換え、持ち主の無いダイアログ、`main` の規則を実際の対象で書いた形（単体テストだけ）は未確認。押せるまで待つのは S-8（WPF、0.9 秒待った）とサンプルだけで、Web は上限を設定値にしただけ。
- 1.35A: `giveUpAfter` の実行時の扱い（Runner）はゲームの `practice` で測っただけで、関門（単体テスト・自己試験・サンプル）には無い（回帰 M7 をどれも捕まえない）。借りた端末の案内（`no probe connected …`）は単体テストの規則だけで、実際のエージェントのログでは見ていない（M8）。C# のプローブの `Flush` と終了時の自動 flush は動かして確かめていない（Python だけ測った）。Node の `flush` は模擬の受け側での往復だけ。`stopOnFailure` は Web の端末・探索のシナリオで止める場面を流していない。

- 1.31A: 命令は、サンプルの受付端末（C# の SDK、`name-symbol`）と Python のプローブの往復のテスト（エージェントの代わりのパイプ）で確かめた。Node の `onCommand` は試作 S-7 の受け手で線の形を確かめただけで、`probes/node` の部品そのものを実際のエージェントにつないでは見ていない。Python のプローブを実際のエージェントにつないだのも試作だけ（`statescope_probe.py` を対象に入れて流してはいない）。`log` の端末（サーバー）への命令、借りたプロセス（`--attach`、環境変数を受け取らないので既定のパイプ名）への命令、1 つの端末に命令の接続が複数あるとき（全部に送る）は実機で見ていない。運用試行の対象（Pygame）での置き換えは利用者の手で。
- 1.30A: `launchWith` は、サンプルの写し（受付に `flash-dialog`、サーバーに `double-register`＋`restart`）とサンプルの `register`（表示端末の `args`）で確かめた。エージェントが Web の端末への上書きを断る処理はコードだけ（ホストの検証で先に止まるので、実機では通らない）。探索の再現・縮めのシナリオでの上書き（`setup` を写すのでコードの経路は同じ）、別の PC のエージェントでの `${defs}`（ホストのパスに置き換わる）は見ていない。運用試行の対象（Pygame、`--autopilot` の台本の差し替え）での使い心地は利用者の手で。
- 1.29A: 時間切れの理由は、サンプルの記録の再判定と単体テストで見た。運用試行の対象（Pygame、`log.saves` が 3 だった例）での文は利用者の手で。デスクトップ画面の見直しの画面・report.html で長くなった文の見え方（折り返し）は見ていない。AI の仕分け（`triage`）の対象は要確認だけなので、この文は入らない。
- 1.28B: 補助ウィンドウの除外は、この PC の既定の端末（Windows 11、設定を変えていない）での `PseudoConsoleWindow` だけで確かめた。従来のコンソール（`ConsoleWindowClass`）や Windows Terminal を既定にした PC、`node.exe` の対象では見ていない。試用の対象（Pygame）での試し直しは利用者の手で。
- 1.28A: `--keep-awake` は電源の要求が出て消えることまで（システムの実行状態 0x0 → 0x3 → 0x0）。実際に無操作で置いて、ディスプレイの電源オフ・ロックが起きないこと、スクリーンセーバーが止まるか、組織のポリシーのロックが止まらないことは未確認。トレイ常駐の形での動きも未確認。
- 1.27A: 配布物は、作った PC と、利用者の別の PC 1 台で確かめた（2026-12-06: ハッシュの照合、展開、サンプル 7/7 合格、デスクトップ画面の起動、1.27B で `-Bugs flash-dialog` の検出）。ランタイムの入っていない PC での表示（利用者は「問題なし」とだけ報告。メッセージの文言は未確認）、winget のパッケージ ID、ファイアウォール・SmartScreen のダイアログの有無は記録していない。`tools/install-firefox.cmd` は同じ CLI の `--dry-run` まで（実際のダウンロードはしていない）。winget のパッケージ ID（`Microsoft.DotNet.DesktopRuntime.10`、`Microsoft.DotNet.AspNetCore.10`）は確かめていない。マニュアルの手順のうち、ログオン時の起動（スタートアップのショートカット）、ファイアウォールの規則、タスク スケジューラーの登録、`claude mcp add` は書いただけで試していない（マニュアルに未確認と書いた）。AI の要領書を、作った本人以外の AI が使って新しい対象をセットアップすることは未確認。
- 1.26A: UIA の `all: true` は、デスクトップ画面の実行の一覧（1〜数行）だけで確かめた。数百行の一覧での探索の重さ（対象アプリの CPU、ポーリングの遅れ）は測っていない（[仮案-52]）。WinForms の対象（行の中の子要素が UIA に出にくい）、`name` で当てる形は実機で使っていない。自己試験の `desktop-run` に入れた（テスター版 1.27A、行の ID と状態。実行中の WAITING / RUNNING は短く揺れるので確かめには使わず、記録で値を見ただけ）。
- 1.12A: 自己試験はこの PC の 1 台だけ（テスター版と試験対象が同じ PC、7710 / 7700 番）。エージェントの「画面 ID が変わったら探し直す」は 1.13A から自己試験で効いている（回避の `undefinedSettle: 2500ms` は外した）。自己試験は英語の画面だけ（日本語は lang で状態の文字を 1 つ見るだけ）。トレイ常駐の形は試していない。
- 1.23A: デスクトップの設定の画面で実際に保存して、`faults` / `like` / `log.stdout` / `locale` が残ること（単体テストの `KeepUnedited` だけ）。自己試験に保存の場面を足すかは未決。複数のオリジンをまたぐ Web の対象での `goto`（[仮案-50]）。
- 1.11A: デスクトップ画面での待ちの表示（CLI と同じ文が実行の画面の出力に出るはずだが、画面では見ていない）。`constraint-open` はデスクトップの要確認の仕分け（AI）の対象にしない（仕分けは未定義の状態だけ。件数の表示にも数えない）。Uptime Kuma の題材での実行（G-5 を見つけた「ステータスページ 15 秒」のシナリオを、最後の到達を外して流すこと）。
- 1.10A: Node 以外の言語のプローブ（線の形で書ける見込み）。Uptime Kuma のプローブの規則を使った自動の探索。プローブの申告を子孫から受けるときの ID の使い回し（祖先はつないだときに一度だけ求める）。`attach` で借りたプロセスの子孫からの申告（コードの経路は同じ、実機では未確認）。テーラリング・ガイドを、作った本人以外（別のセッションの AI、利用者）が使って新しい対象に合わせること。
- 1.9A: `then.expect` を `reaches`・`data` と一緒に書いた形は、実際の題材では使っていない（単体テストと検証だけ）。Uptime Kuma の探索は種 1〜3、1 台の PC だけ（resume-no-restart は 1/3 で検出）。
- 1.8C: `adds` / `removes` の落ち着きの判定は、記録の1件ごとの長さで見ている（ほかの要素の値が 0.3 秒より短い間隔で変わり続けると、一覧が落ち着いたと見なされない）。`changes` と同じ「値が続く間」の見方にそろえるかは未決。
- 1.8A: デスクトップの実行の画面で探索のシナリオを流すこと（進捗の行の対応はコードだけ）。Web の端末への `kill`（閉じるだけ）。複数 PC での故障の注入。長い探索（数百手、`--episodes` 多数）での時間と網羅の伸び。縮める処理で最短まで縮むか（12 回の上限で止まった）。
- 1.7A: 実際のコンソールで印を打つこと（入力を別のところから送ると読まない作りのため、自動では確かめられない。印を付けた指摘の判定・レポートは架空の記録のテストで確かめた）。観測の開始の音。長い実行（数十分、記録が数万行）での途中の判定の時間（毎回先頭から判定するので延びる。記録の `interim.maxMs` で見る）。デスクトップ画面の「借りる端末」で実際に借りて流すこと（Web の端末を書いたときの誤りが画面に出ることだけ確かめた）。
- 1.6A: 認証の付いた API（トークン・クッキー）は読めない（第一版の範囲外）。データ源の周期（300ms）より短い途中の状態（20ms 差の続けての呼出）は読み落とす（一致の規則は伝わるまでの食い違いを許すので判定は変わらない）。大きな応答（数千件）での負荷。Web の端末の一覧の作り直しで一瞬空になるか（UIA の WinForms で確認しただけ）。
- 1.5A: JS 版のプローブの出来事（`window.StateProbe.event`）はサンプルで呼んでいない（C# 版だけ実機で確かめた。JS 版はコードの経路が値の申告と同じ）。テキスト形式のログ（`format: text`）の出来事。大量の出来事（毎秒数百件）での判定の時間。
- 1.4A: 人が実際に画面を操作する観測（UIA のパターンで代用した）。IDE のデバッガで止めた状態での `--attach`（操作の時間切れ）。複数 PC での `check` / `--attach`。デスクトップ画面の `--watch`（未搭載）。
- トレイに常駐する形のエージェント（確かめたのは `--no-tray` だけ）。ログオン時の自動起動。トレイのアイコン（アイコンのリソースが埋め込まれていることだけ確かめた）。エクスプローラーでの exe の大きいアイコン表示。
- `report.html` の見た目: ブラウザーで開いて表示されることは確かめた。ただし WPF の証拠のスクリーンショットは、**ディスプレイの電源が切れている間は中身が白い**（タイトルバーだけ写る）。利用者が PC を使っている間に撮り直すと写った。夜間の無人実行で画面が消えると証拠の画像が役に立たないので、運用では画面を消さない設定にするか、WPF 側で描画を取る方法を検討する。
- `claude -p` を実際に呼ぶ分類（偽のコマンドでだけ確かめた）。MCP サーバーを Claude Code に登録しての利用。
- 複数の PC、LAN、画面ロック中の事前診断。ブラウザーは 1 台の PC で、インストール済みの Edge 158 / Chrome 158 と Playwright の Firefox 159 を確かめた（サンプルの全シナリオが合格し、cancel-no-notify を検出）。
- WinForms のボタンがモーダルのダイアログを出したときの Invoke（2 秒で戻らなければ押せたとみなす作り。サンプルでは起きない）。
- 大きな画面（数百要素以上）での、画面が変わった直後の参照要素の探し直しの時間（S-1 で懸念。サンプルは小さい）。
- デスクトップ画面: 利用者が実際に触った感触（確かめたのは UIA のパターンでの操作と画面写真だけ）。高 DPI（150% 以上）、ウィンドウの最大化・小さくしたときの崩れ、起動画面（`--no-splash` なしの起動は画面写真を撮っていない）、複数のエージェント、画面から `claude -p` を実際に呼ぶ仕分け（dry-run だけ確かめた）、設定の保存で端末を追加・削除したとき（写しの定義で、変えずに保存しただけ確かめた）、長い実行でのコンソールの重さ。

## 仮案の一覧

**仮案 = 代案のある中から推奨案で仮に実装し、検証・利用者の確認を待っている決定。** 仕様書（[spec/](spec/README.md)）の本文には今の動き（仮案の内容）を書き、`[仮案-NN]` の印を付ける。コードのコメントにも同じ印を付ける。変える前に `仮案-` を grep する。番号は使い回さない（次は 54）。★ は特に確認してほしいもの。

確定したら: 仕様書とコードの印を外し、この表の行を「確定・解消した仮案」に移す（決めた日と理由を書く）。

| ID | 仮に実装した案（仕様の場所） | 代案 | 検証の状況 → 確定の条件 |
|---|---|---|---|
| 仮案-91 | ステップの確認 `check:`: ホストで `commands` の `run` だけを実行、合否は `exit0`（既定）か最後の行の True / False、`within` の間やり直す、画面の値は環境変数だけ、記録は最後の 1 行だけ、判定は記録から（spec 04 §4.4、1.61A） | 操作として `do: { command }`（失敗が中断にしかならない）/ スクリプトのデータ源の端末（周期で実行して値にする。PowerShell の起動が重い）/ エージェントの PC で実行（安全の決め直しが要る） | Linux の単体テストで確認。Windows（PowerShell・見本の register）は gate-lan 待ち → 実際の対象で 1 回使って確定 |
| 仮案-90 | Linux（X11）の証拠の画像は基本はルートの同じ範囲から、対象でない窓が上に重なる窓だけ窓そのものから（spec 03 §3.1.5・06 §6.6、1.56A） | 常に窓そのもの / 常にルート / 外部のコマンド（`xwd`・`import`） | Xvfb（ウィンドウマネージャーなし）で Qt のサンプルを撮れた → X11 のデスクトップ・Xwayland（L-4）で、見えているとおりに写り、ほかのアプリの中身が入らないこと |
| 仮案-89 | シナリオ別の網羅は 1 回以上のものだけ、キーは索引と同じ書き方（`端末.状態`・`端末: A -> B`・制約の名前・`端末.出来事`）（spec 06 §6.1 の 6、1.55A） | 0 も全部書く / `verdicts.json` のシナリオに入れる | Linux のサンプルと連携の試作で読めた → 追跡の台帳の道具との連携（実行の記録の読み取り）を製品にするとき、この形で足りること |
| 仮案-01 | プローブ SDK（C#）を netstandard2.0 にする（02 §2.4） | .NET 8 以上だけ / 複数の版を出す | サンプル（.NET 10）で使用。.NET Framework の対象では未確認 → 利用者の対象の .NET の版を確かめた後 |
| 仮案-02 | 状態記号の JSON の項目名 kind / t / term / seq / screen / dialog / values（03 §3.1） | 長い名前（terminal / time）/ 2 進の形式 | 1.0A〜1.22A で問題なし → 利用者の確認 |
| 仮案-03 | 要素が消えたら、キーを値 null の差分で送る（03 §3.1） | 別の項目 `removed: [...]` / `exists=false` だけ | 問題なし → 利用者の確認 |
| 仮案-04 | 参照要素を保持し `GetCurrentPropertyValue` で読む。周期の既定 100ms（03 §3.1.3） | キャッシュ要求 / イベントだけで読む | S-1 で測った（小さな画面） → 利用者の確認 |
| 仮案-05 | 参照要素は画面が変わったときに探し直す。経路があれば Children、無ければ OR 条件1回。見つからない要素は 0.3〜2 秒の間隔で探し直す（03 §3.1.3） | 毎回の全探索 / 構造の変化のイベントで探し直す | サンプルと自己試験だけ（小さな画面） → 数百要素の画面で測った後 |
| ★仮案-06 | UIA は FlaUI を通さず、UIA3 の COM を直接呼ぶ（03、07。決定 2.9-3「FlaUI を薄く包む」からの変更） | FlaUI を薄く包む | S-1 で FlaUI は約 2 倍遅かった。差し替えやすさは同じ → 利用者の確認 |
| ★仮案-07 | 一瞬だけのダイアログは、25ms ごとのウィンドウの見張り（`EnumWindows`）＋UIA のウィンドウが開いたイベント＋100ms のポーリングで捕まえる。S-2 は独立のスパイクにせず実装で対処（03 §3.1.1、07） | UIA のイベントだけ（WPF で取りこぼした）/ S-2 を独立に | サンプルの 0.3 秒のダイアログを eval で毎回検出 → 利用者の確認 |
| 仮案-08 | 値の既定のマスクは datetime と guid（03 §3.1.2） | 既定は無し / 数字も | → 利用者の確認 |
| 仮案-09 | 未定義の状態は 500ms 以上続いたものだけ（`settings.undefinedSettle`、05 §5.1） | 一瞬でも数える / 1 秒 | 自己試験で一時 2500ms に広げた（エージェント側を 1.12A で直し、1.13A で既定に戻した） → 実システムで誤検出を見た後 |
| ★仮案-10 | 判定の時刻はホストの受信時刻 rt（端末の時刻 t は記録だけ）（05 §5.1） | 端末の時刻 t ＋ 時計のずれの補正 | 1 台の PC だけ → 複数 PC で測った後 |
| 仮案-11 | 起動するアプリのパスは、ホストで絶対パスにしてから送る（03 §3.2） | エージェント側で解決 / 端末ごとの基準のフォルダ | 1 台の PC だけ → 複数 PC で使う前 |
| ★仮案-12 | シナリオの結果の順位: 不合格 &gt; 中断 &gt; 要確認 &gt; 合格（到達の時間切れで中断したシナリオは不合格）（05 §5.4） | 中断を一番上にする | 1.19B で「シナリオが1つも流れない実行は中断」を足した → 利用者の確認 |
| 仮案-13 | 仕分けのトークン数は文字数 ÷ 3 で見積もる。画像は AI に渡さない（08 §8.3） | トークナイザで数える / 証拠の画像も渡す | 実際の AI ではまだ流していない（dry-run と偽のコマンドだけ） → 実際の AI で測った後 |
| ★仮案-14 | 端末間の制約は、then の端末がそのシナリオで動いていなければ当てはめない（05 §5.3） | 違反にする / 要確認にする | → 利用者の確認 |
| 仮案-15 | 接続はホストからエージェントへ（エージェントが待ち受け）。エージェント1台に同時に1接続（02、09） | エージェントからホストへつなぐ / 複数の接続を受ける | MCP の `current_state` を実行中に呼ぶと実行が切れる → 複数 PC で使う前 |
| ★仮案-16 | S-3 は実装で代替（3 つのブラウザーを 1 台で確認）、S-4 は同じ PC だけ測った、S-5 は保留（07） | 各スパイクを独立に行う | → 利用者と相談 |
| 仮案-17 | 第一版を 1.0A とした（01、Version.md） | 0.1A から数える | → 利用者の確認 |
| 仮案-19 | サンプルのデータのリセットは「サーバーの起動前に DB のファイルを消す」コマンド（06） | HTTP の reset API をシナリオで使う | → 利用者の確認 |
| 仮案-20 | サンプルの管理画面（Web）は 500ms のポーリングで一覧を更新する（sample） | SignalR で押し出す | → 利用者の確認 |
| 仮案-21 | 証拠は端末と理由ごとに1回、シナリオごとに最大 6 件（06 §6.3） | 上限なし / 設定で変える | → 利用者の確認 |
| 仮案-22 | 制約のきっかけは「状態に入った」ときだけ。ダイアログで一度別の状態になって戻ると入り直しとして数える（05 §5.3） | ダイアログを挟んだ戻りは入り直しにしない | flash-dialog の eval で連鎖の制約違反が 1 件出たり出なかったりする → 利用者の確認 |
| ★仮案-23 | 人に操作を指示するステップ（K-4 ②）は入れない。観測（K-4 ③）は `observe`（01） | 人に指示するステップを入れる | → 利用者の確認 |
| 仮案-24 | エージェントの自動起動の仕組み（インストーラー）は持たず、手順書で案内する（02、09） | インストーラー / タスク登録のコマンド | → 利用者の確認 |
| ★仮案-26 | デスクトップ画面の設定の保存は system.yaml を書き直す（コメントは残らない。元は `.bak`）（10） | コメントを残す書き換え / 画面の設定を別ファイルに | → 利用者の確認 |
| 仮案-27 | 本文の書体は Windows 標準（BIZ UDPゴシック、Segoe UI 系）。見出し Oxanium、数値 Share Tech Mono は同梱（10 §10.2） | Noto Sans JP を同梱 | → 利用者の確認 |
| 仮案-28 | 「端末の今」の起動は、エージェントに端末が無ければ先に system.yaml で設定する（10） | 設定が無ければ誤りにする | → 利用者の確認 |
| 仮案-29 | 実行時の環境変数は `desktop.json` に平文で置く（10 §10.6） | DPAPI で暗号化 | → 利用者の確認 |
| ★仮案-30 | `run --attach` は `launch.path` の一致で動いているプロセスを借りる。`--allow-attach` が要る。借りたときの初期化は `commands.*.attached`（06 §6.1.1） | PID の指定 / ウィンドウのタイトル | 1.4A でサンプルで確認 → 利用者の確認 |
| 仮案-31 | `check --launch / --attach` は、端末が設定に無ければエージェントを設定し直す（06 §6.1.2） | 設定に無ければ誤り | → 利用者の確認 |
| ★仮案-32 | 観測の開始の印より前の指摘は `at-start`（要確認）。落ち着く待ちの既定 2 秒（05、06） | 不合格にする / 数えない | 手動試験ではまだ使っていない → 手動試験で使った後 |
| 仮案-33 | `--watch` は定義ファイルの保存と Enter で流し直す（06 §6.1.1） | 対象アプリのビルドも見る | → 利用者の確認 |
| 仮案-34 | `check` で、シナリオが操作する要素の画面は「同じ端末で直前に到達を待った状態の画面」とみなす（06 §6.1.2） | シナリオを流して確かめる | → 利用者の確認 |
| ★仮案-35 | 制約の相手が出来事のときは、きっかけの前後 within の間に起きればよい（05 §5.3） | きっかけの後だけ | サンプルでプローブがログより 10ms 先に届いた → 実システムで使った後 |
| ★仮案-36 | 出来事の時刻は、端末の時刻を [届いた時刻 − `eventLag`, 届いた時刻] に収めて使う（05） | 一律に `eventLag` さかのぼる（1.5A。見逃しが出て 1.6A で置き換え） | 1 台の PC だけ → 複数 PC で測った後 |
| ★仮案-37 | 続いている禁止状態の中身が新しくなったら別の指摘にする（05 §5.1） | 続く間は1件 | → 利用者の確認 |
| ★仮案-38 | 一瞬だけの値 `transientSettle`（既定 300ms）で、一覧の増減と禁止状態の途切れを比べる（05 §5.1） | 一瞬も数える / 要素ごとに設定 | WinForms の一覧で 10〜16ms 空になるのを吸収 → 実システムで使った後 |
| ★仮案-39 | 途中の判定は方式 a: 1 秒ごとに記録の先頭から判定し直す（05 §5.3.2） | 方式 b: 前回からの差分で進める判定 | 長い実行では測っていない → 長い実行で測った後 |
| ★仮案-40 | 試験者の印は、その後の指摘に「直前の印」として付ける。判定は変えない（05 §5.3.2、06） | 印を判定に使う | → 利用者が使った後 |
| ★仮案-41 | 探索の選び方: 重み `weight / (1 + 選んだ回数)`、故障の割合 0.1、同時 0、落ち着く待ち 500ms（06 §6.1.3） | 一様に選ぶ / 網羅の少ない状態を目指す | Uptime Kuma の種 1〜3 → 実システムで使った後 |
| 仮案-42 | 縮めるのは ddmin の簡単な形、上限 12 回（06） | 完全な ddmin / 上限なし | 12 回で止まった例あり → 実システムで使った後 |
| ★仮案-43 | 故障の注入の区間は、その端末のプロセスの禁止状態だけを指摘にしない（05 §5.1） | 注入の区間も指摘にする | → 実システムで使った後 |
| 仮案-44 | 探索の再現は、種ではなく流した手順（`repro/*.yaml`）で残す（06） | 種で再現する | → 利用者が使った後 |
| ★仮案-45 | `changes` は、起動の後に最初に落ち着いた値を基準にし、落ち着いた値どうしで比べる（05 §5.3） | 起動の直後の値から比べる | Uptime Kuma の誤検出を解消 → 実システムで使った後 |
| 仮案-46 | プローブの申告は、端末のプロセスかその子孫から受ける。祖先はつないだときに一度だけ求める（最大 16 段）（02 §2.3） | 端末のプロセスだけ / トークン付きなら誰からでも | Uptime Kuma のサーバーで確認 → 利用者が使った後 |
| 仮案-47 | ログの端末は `launch.url` が応答するまで `starting`（03 §3.1） | 起動の後の決まった待ち | Uptime Kuma で確認 → 利用者の確認 |
| ★仮案-48 | 期限の前に記録が終わった制約は要確認（`constraint-open`）。終わりに `deadlineWait`（既定 30s）まで待つ（05 §5.3、06 §6.1） | 不合格にする / 待たない | Uptime Kuma で確認 → 実システムで使った後 |
| 仮案-49 | AI の仕分けに添える内部の出来事は、前 10 秒〜後 5 秒、警告以上と近いものから 12 行、各 160 文字（08 §8.3、1.22A） | タイムラインと同じ範囲だけ / シナリオのログ全部（予算の中で） | `--dry-run` で中身だけ見た → 実際の AI の答えの質を見た後 |
| ★仮案-50 | Web の `goto` の行き先は `launch.url` と同じオリジン（スキーム・ホスト・ポート）だけ。エージェント自身が断る（04 §4.4、03 §3.2、09 §9.2、1.23A） | どこへでも行ける / system.yaml の端末に許すオリジンの一覧を書く | サンプルと Uptime Kuma（1 つのオリジン）だけ → 複数のオリジンをまたぐ対象（ログインの別ドメインなど）で使った後 |
| 仮案-58 | プローブへの命令は書けたら成功とし、対象の返事（ack）を待たない。接続が無ければ 3 秒まで待つ（03 §3.2、1.31A） | 返事を待って知らない命令をすぐ失敗にする（`id` を入れてあるので後から足せる）/ 待たずにすぐ失敗 | サンプルの `name-symbol` で合格 → 運用試行の対象で、続く `reach` で確かめる書き方で足りるか |
| 仮案-57 | 到達の時間切れには、待っている間で一番近かった時点を 1 つ選び（画面が合う → 外れた条件が少ない → 遅い）、外れた条件を 3 つまで文に付ける（05 §5.2、1.29A） | 外れた条件の少なさを画面より先に / 早い時点を選ぶ / 期限の時点だけ / 画面が合った時点をすべて並べる | サンプルの再判定で原因が 1 行で分かった → 運用試行の対象と、ほかの題材の時間切れで確かめる |
| 仮案-54 | 画面の維持はエージェントの `--keep-awake`（既定は出さない）で、動いている間ずっと OS の電源の要求（ディスプレイ・システム）を出す（02 §2.3、1.28A） | 一定時間ごとの疑似の入力（採らない: 判定を乱しうる・組織のポリシーのロックを回避する）/ 既定で出す / ホストがつないでいる間だけ（夜間の合間にロックされる）/ 別のミニツール | 利用者の試験機で、ロック・画面オフの時間より長く無操作で置いてロックされないこと。スクリーンセーバーが止まるか |
| 仮案-52 | UIA の `all: true` の要素は、入れ物を保持し、読むたびに入れ物の下を探し直す。`path` は各段を子孫としてたどる（03 §3.1.2 / §3.1.3、1.26A） | 一定の間隔でだけ探し直す / 構造の変化のイベント（StructureChanged）で探し直す / `path` を必須にする | デスクトップ画面の実行の一覧（数行）だけ → 数百行の一覧で対象アプリの CPU とポーリングの遅れを測った後 |
| ★仮案-51 | Web の属性 `covered`（覆われて押せない）は要素の中心の1点で決める（`elementFromPoint`。表示域の外なら false）（03 §3.1.2、1.25A） | 四隅と中心のどれか / すべて / Playwright の試しの押し（`Trial`、読み取りのたびには重い） | Uptime Kuma の知らせ（toast）だけ → 端だけを覆うかぶせ物のある題材で使った後 |
| 仮案-59 | 操作の前に要素が押せるまで待つ上限 `actWait` の既定 3s（04 §4.4、1.36A、X-5） | 1s（遅い対象で中断が残る）/ 10s（本物の「押せない」不具合の中断が遅れる） | S-8 で起動直後のクリックが 0.9 秒待って通った → 夜間の実行で `waitedMs` の分布を見る |
| 仮案-60 | 起動中 = 画面を持つ端末が動き出してから画面かダイアログを認識するまで、上限 `startupGrace` 10s（05 §5.1.1、1.36A、X-1） | 起動の出来事（`launch`）から最初の画面まで / 上限なし | 試用 E の記録で誤った不合格 2 件が消えた → 起動に 10 秒以上かかる対象で上限を確かめる |
| 仮案-61 | 後片付けの開始より後は、新しい制約のきっかけ（出来事は受け取った時刻）・未定義の状態・一致の規則の食い違いを数えない。禁止状態は数える（05 §5.1.1、1.36A、Q-3） | 閉じる端末と、その端末をきっかけにする制約だけを外す | 試用 E の記録で後片付けの要確認 3 件が消えた → 夜間の繰り返しで要確認の残りを見る |
| 仮案-62 | 故障の後の最初の到達は、注入より後に端末の状態が変わってからの状態だけ。関係しない端末は `allowUnchanged: true`（04 §4.4、05 §5.2、1.36A、Q-1） | 注入した端末と制約でつながる端末だけに効かせる / 変化が無くても一定の時間で認める | 試用 E の旧い形で、自動の再接続を切ったときだけ不合格 → 故障に関係しない端末に `allowUnchanged` を書く手間が多くないか |
| 仮案-63 | 主ウィンドウは持ち主の無い窓のうち題名のあるもの、無ければ題名の無いもの。今の主ウィンドウは保ち、題名の無い窓からは乗り換える（03 §3.1.1、1.36A、X-2） | 起動の直後に題名のある窓を少し待つ / 常に手前の窓 | S-8 で題名の無い主ウィンドウが起動できた → スプラッシュを出す対象 |
| 仮案-64 | 操作の UIA の呼び出しは専用のスレッドで行い、戻るか、新しい窓が出て 150ms 戻らないか、1 秒で返す。戻らないものは `pending`（03 §3.1.4、1.37A、X-8） | 窓が出るまで待つ / 上限を設定（`settings.actPending`） | S-8 の h〜j・サンプルの `name-check-modal` で確かめた → 1 秒を超えて戻る普通の操作（重い保存など）を `pending` と記録してよいかを運用試行で見る |
| 仮案-65 | ふさがり（呼び出しが戻らない間と、その間に開いた窓が開いている間）は対象の UIA を呼ばず、値を最後の値で保ち `ui.blocked` を付ける。UIA の時間切れ 5 秒（03 §3.1.4、05 §5.1.1、1.37A、X-9） | ふさがりの間も上限を短くして読み続ける / 時間切れを設定にする | S-8 で確かめた → 数千の要素の画面で 5 秒の時間切れにかかる探索が無いか |
| 仮案-66 | 標準のダイアログのボタンは要素の `button: <ID>` + `in: <ダイアログ>`、端末の `win32Dialogs: true` で、`WM_COMMAND` を送り、ダイアログが閉じるまで（2 秒まで）待つ（03 §3.1.3、04 §4.2、1.37A、X-10、決定 2.7-6） | ボタンの文字で指定 / `do: { click: { dialog, button } }` の書き方 | S-8 の h〜j で確かめた → 運用試行の対象で書き方が足りるか |
| 仮案-67 | ダイアログの規則は `title` / `class` / `text` の書いたものすべてで当て、当たらない題名なしの窓は `untitled <クラス>`（04 §4.2、1.37A、X-3） | 本文の先頭を ID に / 空の ID（1.36A まで） | 単体テストと S-8 → 実際の対象の題名の無いダイアログで |
| 仮案-68 | ポップアップの窓は `WS_POPUP` + `WS_EX_TOOLWINDOW` + `WS_EX_NOACTIVATE` で見分け、ダイアログ・主ウィンドウ・操作の間に開いた窓にしない（03 §3.1.1、1.38A、W-8） | クラス名と題名なしで見分ける / 記号に `popup` の項目を出す | S-9 で WPF の Popup・コンボ・メニュー・DatePicker を確かめた → WinForms・Win32・サードパーティのドロップダウンで当たるか |
| 仮案-69 | `checked` の三状態の中間は `"indeterminate"`（03 §3.1.2、1.38A、W-1） | `null` / `false`（1.37A まで） | S-9 で確かめた → 実際の対象で書き方に困らないか |
| 仮案-70 | `select` の経路は項目の名前を ` > ` でつなぐ（04 §4.4、1.39A、W-7） | リストで書く / 区切り `/` | S-9 のツリーで確かめた → 実際の対象のツリーで書きやすいか |
| 仮案-71 | 複数選択への追加は別の操作 `addSelect`（04 §4.4、1.39A、W-7） | `select` にリスト | S-9 で確かめた → 実際の対象の複数選択で困らないか |
| 仮案-72 | 項目の名前を中の最初の文字の要素から取る `itemName: text`（04 §4.2、1.40A、W-9） | 中の文字をすべてつなぐ / Name を正規表現で置き換える | S-9 の ListBox（テンプレート）・ListView・DataGrid・コンボで確かめた（閉じたコンボの選択は ToString のまま）→ 実際の対象の DataTemplate で |
| 仮案-73 | 表のセルは要素の `cell: { row, column }`、読むたびに探し直す（04 §4.2、1.40A、W-10） | 列ごとの `all` / 表全体を 2 次元で読む属性 | S-9 の DataGrid・ListView で確かめた → 数百行の表で速さ、列の並べ替え |
| 仮案-88 | AT-SPI の端末: 照合（id は accessible id の全体か最後の区切り、path は区切りの並び、name）、主ウィンドウ（アプリの直下の最初のダイアログでない窓）、ダイアログ（役割の数か MODAL）、木の写し（表示中の枝だけ・毎回・上限 3,000）、click は操作の名前の順（spec 03 §3.1.5、1.52A） | Collection の GetMatches で探す / Cache の GetItems で一度に読む / 主ウィンドウを役割 FRAME で決める | C++ の Qt・GTK4・数百要素の画面で、照合の誤りと読み取りの時間が問題にならないこと |
| 仮案-87 | 依存のライセンスが MIT でない連携の部分（Qt など）は本体の外の別モジュール `extensions/<名前>/`: 本体から参照しない・配布物に入れない・依存のライセンスを README に・関門は任意・LGPL まで（動的リンク・同梱しない）（検討 linux-support §9） | Qt のアダプタを本体に入れる（本体の依存に LGPL が入る）/ 別のリポジトリにする | L-3 で `extensions/qt` を作り、本体の関門と配布物が別モジュールなしで通ること。CLAUDE.md・`docs/publishing.md` に書いたら確定 |
| 仮案-86 | 定義の索引の形 `statescope-index/1`（名前と参照だけ、値・引数・時刻なし）と「要素の名前は `expect` のキーの最初の区切りまで」（1.50A、spec 04 §4.5.1） | 追跡の台帳の道具が StateScope の YAML を直接読む（`like:`・既定値の解決を二重に持つ） | 追跡の台帳の道具との連携の試作（サンプルで縦に 1 本）で足りない項目が出ないこと |
| 仮案-85 | 操作してよい要素は、対象のプロセスか、その子孫のプロセスのもの（対象の窓の UIA の木から探したもの。spec 03 §3.1.4、1.49A） | 端末ごとに許す子のプロセス名を書く / 要素の窓（`GA_ROOT`）が対象の窓かだけで決める | WebView2 以外（Electron・CEF）の対象で、意図しないプロセスの要素を押さないこと |
| 仮案-84 | 下書きの形: 実行のフォルダの `draft.yaml`、`reach` は次の操作（− 300 ms）までに変わったモデルの状態、`within` は測った時間の 2 倍（最低 3 秒）、モデルに無い画面は注記だけ（spec 06 §6.8・§6.6、1.48A） | `scenarios/` に `*.draft.yaml` / `reach` に `expect` も / `within` を固定 | 下書きを見直して `scenarios/` に写したとき、直す所が少なく、そのまま流して合格するか（サンプルの 1 件は合格） |
| 仮案-83 | 操作のイベントから手順への規則（WPF の Invoked と送り主が窓のときの直前のフォーカス、WinForms の名前の変化、チェックは CHECKED の変わり目、コンボは閉じたときの値、ダイアログのボタンは PRESSED か最後のフォーカス。spec 06 §6.8・§6.6、1.48A） | 低レベルのマウスのフック + `ElementFromPoint` / 規則を定義ファイルで足せるようにする | 利用者の実際のアプリ（WPF・WinForms 以外も）の手での操作で、取りこぼしと余分な手順が少ないか |
| 仮案-82 | 履歴は同じ `runs/` のシステム名と `labels` が同じ実行と、新しい順に最大 10 件で比べる（spec 06 §6.6、1.47A） | 比べる相手を明示（`--baseline <runId>`）/ 件数でなく日数 | 夜間の実行を続けたときに、比べる相手が期待どおりか（手で流した実行が混じって分類が乱れないか） |
| 仮案-81 | 既知の不具合は `known.yaml`（定義フォルダの直下）で、指摘の文の部分一致か正規表現で当てはめる（spec 04 §4.6、1.47A） | 指摘の署名をそのまま書く / レポートから「既知にする」で書き出す（デスクトップ画面、後） | 実際の夜間の実行で、書きやすく、関係の無い指摘まで隠さないか |
| 仮案-80 | JUnit の XML で、要確認のシナリオを `<skipped>` にする（spec 06 §6.6、1.46A） | 合格（`system-out` だけ）/ `<failure>` | 実際の CI（GitHub Actions のテスト結果の表示など）で、見落とされず、うるさすぎないか |
| 仮案-79 | スクリーンセーバーは `--keep-awake` のときに、動き出したら閉じる（0.5 秒ごと。`WM_CLOSE`、閉じなければ `.scr` のプロセスを終わらせる。設定は変えない。ポリシー・ロックつきは触らない。spec 02 §2.3、1.45A） | 起動を止める `SPI_SETSCREENSAVEACTIVE`（Windows 11 で誤り 329）/ 別の選択肢 `--close-screensaver` / 疑似の入力（採らない） | 夜間の実行の途中で動き出したときに閉じて検出が乱れないか、ほかの種類のスクリーンセーバー |
| 仮案-78 | ダイアログの扱いの数: 答えてから閉じるのを待つ 2 秒、`do` の `max` の既定 5（04 §4.3、1.45A、D-1） | 答えの後の待ちを設定に / `max` の既定を無し | S-11 とサンプルの `notice-loop` で → 実際の対象のお知らせ・確認 |
| 仮案-76 | 隠れた主ウィンドウは、窓が残っていて、ほかに選べる窓が無いか、選べる窓がダイアログの規則に当たる間は保つ（03 §3.1.1、1.44A、D-3） | 窓が残る間は必ず保つ（隠して残すスプラッシュの後の本当の主ウィンドウがダイアログ扱い）/ 一定時間だけ保つ | S-11 の m3-login で確かめた → 実際の対象のログインの窓・ウィザード・トレイに入れる対象、ダイアログの規則を書かない場合 |
| 仮案-77 | 操作の前に要素の入ったトップレベルの窓が Win32 で無効なら押せないとして待つ。読み取りの `enabled` は UIA の値のまま（03 §3.1.4、1.44A、D-0） | 読み取りの `enabled` もモーダルの間は false / 待たずにすぐ中断 | S-11 の m1-busy・m2-notice で確かめた → WinForms・Win32 の窓、モーダルを出さずに窓を無効にする対象 |
| 仮案-74 | 操作する要素を先に探し、保持した要素を 1 回の `BuildUpdatedCache`（プロセス・押せるか・画面外）で確かめて操作に使う（03 §3.1.3、1.42A、N-2） | 操作のたびに探す（1.41A まで） / 読み取りの周期で毎回すべての操作する要素を探す / 確かめずに使う | この PC のサンプルで使い回しと探し直しを確かめた → VM で `concurrent-register` の find と検出の回数、自己試験・S-9 の WPF の標準の部品で隠れた要素を押さないか |

### 確定・解消した仮案

| ID | 内容 | 決めた日・理由 |
|---|---|---|
| 仮案-75 | 同じ時刻に呼ぶのは `parallel` のステップの `sync: true`（書き方は利用者が決めた）。準備がそろってから呼ぶ時刻までの間 100 ms、最後の 20 ms を回して待つ（04 §4.4、1.43A、N-3） | 2026-12-09 確定: 2 台の構成で 10 回中 8 回検出（1.42A は 5 回）。押し始めはそろった（`lateMs` は 20 件中 17 件 0、最大 25）。見逃した 2 回は VM の UIA の Invoke の呼び出しが 229・303 ms かかり、2 つの登録の間が競合の窓 300 ms を超えたため（対象の側の遅さで、ツールからは縮められない）。利用者が「揺れの扱いで確定」と決めた。`race-number` は `eval.ps1` の `$Flaky` に残す |
| 仮案-53 | 配布物はフレームワーク依存（.NET 10 Desktop Runtime と ASP.NET Core Runtime を別に入れる）。3 つの実行ファイルは別のフォルダ（02 §2.6.1、1.27A） | 2026-12-06 確定: 1.27A・1.27B の ZIP を別の PC で試して問題なし。自己完結（ZIP が 4〜5 倍）は採らない。公開前確認で利用者が決めた |
| 仮案-55 | プローブへの命令の線の形は 2 本（申告用は今のまま、命令用に `<パイプ名>.cmd`。エージェントは書くだけ）（02 §2.3、03 §3.3、1.31A） | 2026-12-06 確定: 試作 S-7 で、1 本では Python の標準の `open()` の読み込みの待ちが申告の書き込みを止めた（命令の間隔 1 秒で 946〜1000 ms）。2 本なら Python・C#・Node とも止まらず遅れは中央値 0.1 ms。利用者が「2 本で進める」 |
| 仮案-56 | シナリオごとの起動の上書きは別のキー `setup.launchWith`（端末ごとに `args` を置き換え、`env` を重ねる。実行ファイル・作業フォルダ・URL は変えない）（04 §4.4、1.30A） | 2026-12-06 確定: 利用者が「launchWith で確定」。改善案の形（`launch` の一覧に表を混ぜる）は型が 1 つに決まらずスキーマと補完が分かりにくいため採らない。サンプルの写しで効き目を確かめた後 |
| 仮案-18 | 第一版を作り切ってから、実装に合わせて仕様書を書いた | 2026-12-06 解消: 利用者の方針で、以後は仕様書を正として、仕様書を基に制作する（[spec/README.md](spec/README.md)） |
| 仮案-25 | ダイアログの中の要素は読まない → 持ち主のあるダイアログの中は主ウィンドウの下で読める（1.36A）、持ち主の無いダイアログは要素の `in: <ダイアログ>` で探す（03 §3.1.3、04 §4.2） | 2026-12-07 解消（1.37A、X-4。S-8 で持ち主の無いダイアログの中の要素が主ウィンドウの下に無いことを測り、`in` で入力と OK ができた） |

## 作業上の注意（開発環境・スクリプト）

ここには開発の手順と道具のつまずきだけを置く。**設計・仕組みの決定は仕様書に書く**（2026-12-06 に、以前ここにあった設計の事項を仕様書へ移した。移した先は下の表）。

### ビルド・環境

- 1.45A から、エージェントを `--keep-awake` で起動すれば、動いているスクリーンセーバーを閉じる（ログに `keep-awake: closed the running screen saver` / `ended the running screen saver`）。関門のエージェントは `--keep-awake` で起動する。
- 自己試験・サンプルの時間が急に約 2 倍になり、UIA の操作が毎回 2.0 秒で `pending` になったら、まずスクリーンセーバーを疑う（ホストの出力の `agent tester: warning: the screen saver is running`。`grep -E "\.\.\. "` で絞ると見落とす）。2026-12-12 に 1.44A の回帰と取り違えかけた。
- ソリューションは .NET 10 SDK の既定の `.slnx` 形式。サンプルの3つのプロジェクトもソリューションに入れた（`dotnet build StateScope.slnx` で全部できる）。
- テストのプロジェクトは Host（exe）も参照し、`Cli.Run` を直接呼んで確かめる。
- ビルドは、エージェントや実行中の `statescope` がファイルを使っている間は失敗する（または実行を壊す）。先に止める。eval の間はコードを変えない（テストのプロジェクトが Host を参照するので、版が混ざる）。
- サンプルのアプリ（Server / Reception / Display）のコードを直したら、エージェントを止めてソリューションごとビルドし直す（`dotnet run --no-build` のホストは古いサンプルをそのまま起動する。1.8A で、足したバグが効かない探索を一度流した）。
- `sample/eval.ps1` はエージェントを起動しない。先にエージェント（`--token-file sample/statescope/secrets/agent.token --no-tray`）を起動しておく。1.19A まではつながらないと全部「合格」に見えた（1.19B で中断・終了コード 3 に直した）。
- `.gitignore` に `explore/` のような一般的な名前を書かない（Windows では同じ名前のソースのフォルダまで無視される。出力の置き場の決まりは spec 06 §6.2）。
- 列挙型を JSON の文字列にするには、型に `[JsonConverter(typeof(JsonStringEnumConverter<T>))]` が要る。
- system.yaml の端末に項目を足したら、ホストがエージェントに送る写し（`TerminalConfigs.For`、Runner.cs）と、デスクトップの保存で写す項目（`TerminalDef.KeepUnedited`）にも足す（1.23A で locale が届かず、`faults` などが保存で消えていた）。
- モデルに新しい一覧やキーの参照を足したら、`DefinitionSet.Load` のまとめる処理と `DefinitionSet.WatchKeys` にも足す（spec 04 §4.3、03 §3.3）。単体テストは YAML を1つ読むだけなので気づかない（1.6A で agreements、1.8B で `data.contains` が漏れた）。
- 関門の途中でスクリーンセーバーが動くと、UI の操作が各 2 秒かかり、時間に敏感な検出が弱くなる（spec 09 §9.3）。関門の結果の表に書く。

### シェル・スクリプト

- `localhost` は Windows ではまず `::1`（IPv6）で試し、断られると約 2 秒後に IPv4 に移る。サーバーを IPv4 だけ（`127.0.0.1` / `0.0.0.0`）で待ち受けさせると、`localhost` で接続する端末と起動の確認が毎回 2 秒遅れ、時間の制約・一致の規則が崩れる（S3 の準備の模擬で、サーバーの起動 0.5 秒 → 2.2 秒、登録 0.1 秒 → 2.2 秒、`server-restart` がバグ無しで不合格、`slow-display`・`stale-notify` を `register` で見逃し）。すべての口で待ち受けるときは `http://*:<port>`（IPv6 と IPv4）にする（`sample/lan/make-defs.ps1`）。
- `powershell -File sample/eval.ps1` は実行ポリシーで止まることがある。`powershell -ExecutionPolicy Bypass -File …`（そのプロセスだけ）で流す。
- PowerShell 5.1 で `-File` に配列を渡すと1つの文字列になる（bash から呼んでも同じ）。`eval.ps1` に複数のバグを渡すときは `-Command "& './sample/eval.ps1' -Bugs @('a','b')"`。
- Windows PowerShell 5.1 は CLI の出力の UTF-8 を化けさせるので、スクリプトが読む行（`run <id>: … -> <path>`）は ASCII にしてある。
- Windows PowerShell 5.1 は BOM の無い UTF-8 のスクリプトを cp932 で読む。日本語を含む .ps1 は BOM 付きで保存する（`oss-samples/gitea/init.ps1` で起きた）。
- PowerShell の配列の中では `,` が `+` より先に結びつく。`@("a", "b" + $x)` は思った形にならないので、各要素を括弧で囲む。
- シェルのヒアドキュメントで Python に Windows のパスや C# の `'\n'` を渡すと、`\a` がベル文字、`'\n'` が本当の改行に化ける（csproj と C# のテストが壊れた）。C# のコードの置き換えは Edit で行い、パスは `/` で書く。
- Git Bash から `statescope check … --goto /dashboard/1` のように `/` で始まる引数を渡すと、Git Bash が Windows のパス（`<Git のインストール先>/dashboard/1`）に書き換える。`MSYS_NO_PATHCONV=1` を付けるか PowerShell から流す（定義ファイルの中の `goto` は影響を受けない）。
- Git Bash の curl で日本語を含む JSON を送ると文字コードが化けて 400 になる。試験用の API 呼び出しの名前は ASCII にし、応答コードを残して確かめる。

### 仕様書へ移した事項（2026-12-06）

| 以前ここにあった事項 | 移した先 |
|---|---|
| UIA の探索の負荷、FlaUI の速さ | spec 07 §7.2（S-1）、[仮案-04]〜[仮案-06] |
| `WindowOpened` の受け手は ComVisible、画面が変わったら参照要素を捨てる、WinForms の一覧が一瞬空になる | spec 03 §3.1.3 |
| 持ち主のあるダイアログ、ダイアログの ID はウィンドウのタイトル | spec 03 §3.1.1 |
| 借りたプロセスの終了は `exited`、`full` で連番の基準を作り直す | spec 03 §3.1 |
| Web の `items` / `count` と `all: true`、Playwright の `$id`、CSS の誤りの扱い | spec 03 §3.1.2 |
| Web のページ遷移の間の null（P-14、未決） | spec 03 §3.4 |
| プローブのパイプ（名前、片方向、Node の `allowHalfOpen`） | spec 03 §3.3 |
| プローブの申告が届かないときに見るログ | spec 09 §9.1 |
| モデルの読み込み（複数ファイルのまとめ方） | spec 04 §4.3 |
| YAML の二重引用符の中の `\`、`${env:}` の置き換えの順 | spec 04 §4.1（既にあった） |
| 再判定で使えるのは記録にある値だけ | spec 06 §6.4、03 §3.3 |
| 出力はすべて `runs/` の下 | spec 06 §6.2 |
| `check` の INVALID（CSS の閉じ括弧） | spec 06 §6.1.2 |
| `statescope explore` と シナリオの `explore:` は別のもの | spec 06 §6.1.3 |
| 探索の `quiet` と対象の検知の間隔（1.20A からは `hold`） | spec 06 §6.1.3、04 §4.3 / §4.4 |
| 縮める処理と `onlyIn` | spec 06 §6.1.3（[仮案-44]） |
| `starting` は未定義にしない、起動直後の仮の値（[仮案-45]）、ログの出来事のパターン、`then.expect` | spec 03 §3.1、05 §5.1 / §5.3、04 §4.3（既にあった） |
| 観測はデータを初期化しない（`observe:` で初期化） | spec 06 §6.1（既にあった） |
| スクリーンセーバー | spec 09 §9.3（既にあった） |
| デスクトップ画面の作り（`IsHitTestVisible`、`CheckBox` の折り返し、仮想化しない一覧、`x:Name`） | spec 10 §10.2 |
| 標準出力のログを `cmd /c … >> ファイル` で包む | 古い（1.13A の `log: { stdout: true }` で不要。spec 04 §4.1） |
| Uptime Kuma の知らせ（toast）が積み重なる | 題材の事情。1.25A の `covered` で状態を分ける（spec 03 §3.1.2、[tailoring.md](tailoring.md) §6.2） |

## 実施済みの履歴

### チェックリスト

- [x] 要件の明確化（K-1〜K-7、2.1〜2.10）と構想検討書、未決事項 U-1〜U-9（0.1A, 0.2A）
- [x] プロジェクトの骨格（0.3A）
- [x] P-0 スパイク — S-1 済（0.4A）。S-2 / S-3 は実装で代替、S-4 は同じ PC だけ、S-5 は未実施（[仮案-07], [仮案-16]）
- [x] 仕様書の章立て（`docs/spec/`、1.0A。実装の後に書いた [仮案-18]）
- [x] P-1 サンプルシステム（1.0A）
- [x] P-2 エージェント（UIA）（1.0A）
- [x] P-3 ホスト（判定と記録）（1.0A）
- [x] P-4 Web アダプタ（1.0A。Edge / Chrome / Playwright の Firefox で確認）
- [x] P-5 AI の連携（1.0A。`claude -p` の実呼び出しは未確認）
- [x] P-6 レポートと夜間実行（1.0A。自動復旧はつなぎ直しとアプリの起動し直しまで）
- [ ] P-7 評価 — 検出率と誤検出はサンプル（1回 ＋ 5回の繰り返し）と OSS の題材 2 つ（Gitea、Uptime Kuma）で測った。トークン量と時間の比較（§10）は S-5 の後
- [x] デスクトップ画面（1.1A、spec 10。利用者による操作の確認は未）
- [x] アプリのアイコン（1.2A）
- [x] サンプルの拡充と機能案（1.3A）
- [x] 機能案 P-4 / P-5 / P-2（1.4A）
- [x] ロードマップ 1.5A 内部の出来事（P-1、`changes`、`contains`）
- [x] ロードマップ 1.6A 全体の整合（データ源 http、agreements、adds / removes、禁止状態の新しい発生）
- [x] ロードマップ 1.7A その場で知らせる（途中の判定、試験者の印、デスクトップの借りる端末・確かめる）
- [x] ロードマップ 1.8A 自動の探索（探索・再現・縮める、網羅、故障の注入、同時の操作）
- [x] 2 つ目の OSS の題材（Uptime Kuma）の評価（1.8B）、案 G-4・G-6 の修正（1.8C）、案 G-3 `then.expect`（1.9A）
- [x] テーラリング・ガイドと Node.js のプローブ（1.10A）
- [x] 案 G-5 期限の残る制約の待ちと要確認（1.11A）
- [x] 自己試験と版ごとの関門（1.12A）
- [x] ロードマップ 全体を見せる（1.21A〜1.22A）
- [x] 公開の準備: 配布物・マニュアル（日/英）・AI 向けの要領書・文書の整理（1.27A）
- [x] 画面の維持 `--keep-awake`（1.28A）
- [x] 別の PC での試しで見つけた `run-sample.ps1` の引数の不具合の直しと、マニュアルの設定の全体像・サンプルの解説・AI で作る事例（1.27B）
- [ ] 公開（[publishing.md](publishing.md) §2 の点検 → §3 の手順）

### 版ごと（新しい順）

詳しい結果は各版の結果の文書にある。ここは要点だけ。

**1.38A〜1.40A — WPF の標準コントロール（S-9 の W-1〜W-11）**。スパイク S-9 で、今の版がどこまで読み・操作できるかを確かめた（標準コントロールを並べた WPF の対象、UIA のパターンの書き出し、`check` と 22 本のシナリオ）。その拡張の案を、利用者の「全部を順に」で 3 版に分けて入れた。1.38A は読み取りの誤り（ラジオ・タブの `checked`、`selected` / `selectedItems`、パスワード）と WPF の Popup の窓、1.39A は `value` / `expanded` と `expand` / `collapse` / `addSelect` / Slider の `type` / `select` の広げ、1.40A は `itemName` と `cell`、`FindAll` の null の不具合。仮案-68〜73。spec 03 / 04、マニュアル（日英）、AI の要領書、テーラリング・ガイド、README の既知の制限。

**S3 の準備（1.37A のまま） — 2 台構成と夜間の 1 晩分**。2 台目は Windows の VirtualBox の VM（利用者の決定）。`sample/lan/`（`make-defs.ps1`・`vm-setup.ps1`・`latency.ps1`・手順書）、`sample/nightly.ps1`、`eval.ps1 -Defs`、配布物に `sample/lan/`。1 台の上の模擬で `check: 12 ok`。模擬の途中で、サーバーを IPv4 だけで待ち受けると `localhost` の端末が毎回 2 秒待つことを見つけ、2 台構成の待ち受けを `http://*:5080` にした。

**1.37A — モーダルとダイアログ（改善のステップの S2、検討 X-8・X-9・X-10・X-3・X-4）**。利用者が X-10 を案 B に決めた（決定 2.7-6。CLAUDE.md の取り決め・SECURITY.md・spec 09 を同時に直した）。先に S-8 に `Probe`（エージェントと同じ UIA3 の COM で測る）と持ち主の無いダイアログを足して測った: 持ち主の無いダイアログの中の要素は主ウィンドウの下に無い、`IUIAutomation2.TransactionTimeout` はプロセス全体に効き止まった呼び出しも時間切れで戻る、C# から `#32770` の本文とボタンの ID を読み `PostMessage(WM_COMMAND)` で閉じられる。Agent: `CallAsync`（呼び出しを専用のスレッドで、戻る・新しい窓が出て 150ms・1 秒で返す、後の戻りは `action` のメッセージ）、ふさがり（`_inFlight` の間は UIA を呼ばず値を保つ、`pending` を返した後と開いた窓がある間は `ui.blocked`。普通の操作の数 ms で印を付けると記号が増え giveUpAfter も乱すので分けた）、`Win32Dialogs`（読む・押す・記述）、要素の `in`・`button`、ダイアログの `class` / `text`、`tree` と `check` はふさがりの間 UIA を呼ばない。Host: 応答の `pending` / `window` / `method` を記録、`action` のメッセージを `action.done`。Core: 定義と検証、`ScreenResolver.DialogFor`（当たらない題名なしの窓は `untitled <クラス>`）、判定はふさがりの端末を一致の規則の相手にしない。サンプルの定義は変えていない（`win32Dialogs` を使う形は S-8 の定義にある）。

**S1 — 関門の穴埋め（2026-12-07、1.36A のまま）**。[改善のステップ](proposals/improvement-steps-2026-12-07.md)を書き（利用者の依頼「さらに効果的なソフトにするための改善のステップ」）、利用者が S1 から始めると決めた。検討の案の `late-ready`（バグ）は、受付端末の常の振る舞い（起動の準備 0.8 秒）にした（押せるまで待つのは、バグ無しの実行で毎回通るほうが回帰を捕まえられる）。`reception-error-modal` は `name-check-modal`（入力の変更の処理の中でモーダル）にした（値の設定の呼び出しが戻らない形を作るため。送信の失敗のモーダルは WPF のボタンの非同期の Invoke の後なので、問題にならない）。自己試験に足す案（`giveUpAfter` の実行時、起動中の猶予切れ）は、前者をサンプルの eval の照合（`gave up on Listing`）で捕まえ、後者は判定の純粋な規則で単体テストにあるので、自己試験は変えなかった。README の既知の制限（英・日）に、UIA の呼び出しの中で開くモーダルを足した。

**1.36A — 端末の局面・題名を問わない主ウィンドウ・押せるまで待つ（検討 X-1 / X-2 / X-5）**。spec 03・04・05・06 を書いた（[仮案-59]〜[仮案-63]、[仮案-25] を実際に合わせて書き直した）。Core: `ModelSettings.ActWait` / `StartupGrace`、`ReachDef.AllowUnchanged`、`ScreensDef.Main`（`MainWindowRule`）、`ScreenResolver.MainWindow`（`WindowInfo`、純粋関数）、検証。判定: 起動中の区間 `StartingWindows`（未定義・一致の規則・制約の相手から外す、上限で終わった時点から未定義を数える）、後片付けの開始より後のきっかけ（受け取った時刻）・未定義・食い違いを数えない、故障の後の最初の到達は注入の後の最初の変化から（`FirstChangeAfter`、文と一番近かった時点も）、制約のきっかけに受け取った時刻。ホスト: 故障の時刻を覚えて次の到達の待ちに使う、操作の要求に `waitMs`（待ちの上限 15s + actWait）、記録の `waitedMs`。エージェント: `IAdapter.ActAsync(…, wait)` が待った時間を返す、UIA は 100ms ごとに探し直して押せるまで待つ、Web は Playwright の上限、主ウィンドウの選び方（起動・借りる・読み取り・inspect で同じ関数、乗り換えで参照要素を捨てる、`main` に当たらない窓だけなら `dialog` に入れる、起動の時間切れに窓の一覧）。テスト 14 件追加（`PhaseTests`）。

**1.32A — `check` でプローブの値を MISSING にしない（運用試行の改善案 T-6）**。spec 03・06 を先に書いた。Core: `InspectResult.ProbeElements`、`LiveCheck` はそれらを `probe value`（`reported by the probe`）として問題に数えず、プローブがつながっているのに見つからない要素に `(not found on screen, not reported by the probe yet)` を付ける（`CheckReport.ProbeConnected`、`ElementCheck.ByProbe`）。エージェント: UIA と Web の `inspect` は、プローブが値を申告している要素を探さない（`ProbeState.Elements`。実行の読み方と同じ）。テスト 2 件。マニュアル（日英）のトラブルシューティング、AI の要領書、テーラリング・ガイド。
- 注意（並行の作業）: 自己試験のテスター版のエージェントはポート 7710、サンプルと自己試験の試験対象は 7700 を使う。同じ PC で別の試用のエージェントを動かすときは、別のポートと `--probe-pipe` にする。エージェントを止めるときは、自分が起動したもの（実行ファイルのパスか PID）だけを止める（名前で全部を止めると、ほかの作業のエージェントまで止まる）。

**1.31A — 対象のプローブへの命令（運用試行の改善案 T-2＋T-7）**。spec 02・03・04・09、テーラリング・ガイド、SECURITY.md を先に書いた（[仮案-58]、線の形は利用者が確定）。Core: `ActionDef.Probe`、検証（単独、空でない、uia / log、秘密のファイル）、ステップの表示名。ホスト: `act` の `probe`。エージェント: `ProbeServer` の命令用のパイプ（`CommandAcceptLoop`、`SendCommandAsync`。端末は送るときに申告と同じ規則で決める。書けなかった接続と終わったプロセスの接続は捨てる）、`TerminalRuntime` の `probe` の操作（3 秒待ち）。プローブ: C# の `OnCommand`（命令の行を読む小さな読み取り `CommandText`、単体テスト）、Node の `onCommand`、Python 版（往復のテスト）。サンプルの受付端末の命令 `new`、`name-symbol` で使う。配布物に Python のプローブ。テスト 8 件追加。
- 注意（Python のプローブ）: つないだときにキューを全部捨てると、つなぐ前に積んだ出来事まで消えた（往復のテストで発見）。Node 版と同じく、捨てるのは切れたときの出来事だけにした。

**S-7（試作、版は上げない）— プローブへの命令のパイプの形**（運用試行の改善案 T-2 の前）。`prototype/S7-CommandPipe/`（C# のサーバーと Python・C#・Node の受け手）。1 本のパイプを Python の標準の `open()` で読み書きすると、読み込みの待ちが書き込みを止めた（命令の間隔 1 秒で書き込み 946〜1000 ms）。申告用と命令用の 2 本なら 3 言語とも止まらず、命令が対象の列に積まれるまで中央値 0.1 ms。結果は [spike-S-7](../prototype/review/spike-S-7-2026-12-06.md)。
- 注意（作業）: 「作業上の注意」のシェルの項と同じく、ヒアドキュメントで書いたファイルのバックスラッシュが 2 つから 1 つに減ることがあった（Python のパイプ名が壊れて `FileNotFoundError`、Node の `"\n"` が本当の改行になった）。バックスラッシュを含むファイルは Write / Edit のツールで書く。.NET 10 のファイル単体のプログラムは JSON の反射が既定で無効（`#:property JsonSerializerIsReflectionEnabledByDefault=true`）。

**1.30A — シナリオごとの起動の設定（運用試行の改善案 T-3）**。spec 03・04・06・09 と SECURITY.md を先に書いた（[仮案-56]）。Core: `SetupDef.LaunchWith` / `LaunchOverrideDef`、`LaunchOverrides`（重ね合わせ・記録の形）、`LaunchDef.With`（まるごと写して args / env だけ変える。1.23A の写し忘れを繰り返さないため）、`DefinitionSet.Env` / `ExpandPlaceholders`（読み込みと同じ環境の引き方で、起動するときに置き換える）、検証。ホスト: 起動の要求に args / env、故障の注入の起動し直しにも、借りた端末には警告、記録の `launch.launchWith`、`command` の出力。エージェント: 起動の要求の args / env をこの起動だけ使う（`IAdapter.LaunchAsync(LaunchDef?)`）、uia / log 以外は断る、ログに `launching with the scenario's args / env`。テスト 6 件追加。サンプルの `register` に例。
- 注意（設計）: `${env:…}` を読み込みのときに置き換えると、記録の `scenario.start` の定義（シナリオをそのまま残す）にホストの環境変数の値が入る。だから起動するときに置き換える。

**1.29A — 到達の時間切れの理由（運用試行の改善案 T-1）**。spec 05 §5.2 を先に書いた（[仮案-57]）。`Evaluator.Mismatches` と `Mismatch`（`Present()` = `check` の文、`Past()` = 判定の文）、`LiveCheck` の状態ごとの理由をこれに置き換え（文は同じ、既存のテストで確認）。`Judge.Unreached` で一番近い時点を選び、`detail.closest` / `detail.screensSeen` を足した。`FindingSignature` は `unreached` の `; ` より後を比べない。テスト 6 件追加。マニュアル（日本語・英語）の発見事項の表に例を足した。
- 注意（確かめ方）: 判定の文だけを変える版は、eval を流し直すより、直近の eval の記録を `rejudge`（`--write` なし。`verdicts.rejudged-*.json` が記録のフォルダにできる）して新旧を比べるほうが、結果が変わらないことを直接確かめられる。

**1.27A — 公開の準備（配布物・マニュアル・AI の要領書・文書の整理）**（利用者の指示「Git で公開を検討したい。Deploy 用のフォルダにまとめ、資料を整理し、利用者向けマニュアル（日/英）と AI 向けの要領書（英語）を作る」）。仕様を先に書いた（spec 02 §2.6.1、[仮案-53]）。`deploy/build.ps1`（Release・フレームワーク依存の発行、サンプルの定義の起動のパスの書き換えと `validate`、ライセンスの全文、ZIP と SHA-256、検査）、`deploy/scan.py`、`deploy/package/`（README、`tools/run-sample.ps1`、`tools/install-firefox.cmd`、スキル `statescope-setup`、MIT の全文）。マニュアル `docs/guide/ja.html`・`en.html`（以前の `index.html` の内容を引き継ぎ、導入・運用の設定・夜間の無人実行・困ったときを足した。`index.html` は言語の選択）、`docs/ai/setup-guide.md`、`docs/README.md`。README を公開向けに書き直し、SECURITY.md に配布物の節、作業 PC の固有の情報を文書から外した。コードの変更は版の番号だけ。
- 注意（進め方）: 1.26A のコミットは自動の判定で止められたため、1.26A と 1.27A は利用者の指示で 1 つのコミット（f6cab62）にまとめた。
- 注意（進め方）: 配布物の検査は、同梱の第三者のバイナリ（node.exe など）で誤検出しやすい。誤検出を消すときは、仕込んだ値で検出が残ることを必ず確かめる（scratchpad の試験用ファイルで確かめた）。

**1.26A — UIA の要素の `all: true`（G-1 の残り）**。仕様を先に書き（spec 03 / 04 / 06、[仮案-52]）、`UiaAdapter` に入れ物（`Container`）と、読むたびの探索（`FindAllUnder`、Name と画面外かどうかを1回で取る）、`ReadAll`。`check` の経路（InspectAsync）と操作（最初の1つ）にも足した。検証は web なら css が要る、web / uia 以外は誤り。`check` の分析（`LiveCheck`）で `all` の要素を MISSING / MULTIPLE にしない（1.19A の Web の `all` からの見落とし。実地の `check` で気づいた）。デスクトップ画面の実行の一覧の行の文字に `x:Name`（`ProgressRowId`、`ProgressRowStatus`）を付けた（自己試験で使えるように）。単体テスト 3 件。
- 注意（進め方）: 確かめのためにこの版のエージェント（7710）を動かしたままビルドするとロックで失敗する。確かめが終わったら止めてからビルドする。

**1.25A — 画面を覆う知らせ（G-13）**。覆うものを自動で閉じるのはやめた（人も押せない状態なので判定は正しい）。代わりに見分ける手段を足した: 仕様を先に書き（spec 03 / 04 / 09、[仮案-51]）、Web の属性 `covered`（中心の点の `elementFromPoint`）、操作の失敗の理由（覆うもののタグ・id・クラスと、マスクをかけた文字 60 字まで）、UIA の端末の `covered` を検証で誤りに。単体テスト 1 件（ブラウザーの読み取りは単体テストに無く、Uptime Kuma で確かめた）。Uptime Kuma（Git の対象外）: モデルの覆われた確認を `btnYes.covered` に、シナリオ `covered`（異常と復帰を 4 回で知らせを積む。1 回では右下に 2 つ出るだけで覆わず、`covered: false` で正しかった）と `covered-click`（skip。覆われたまま押す → 理由付きで中断）を足した。

**1.24A — 探索の goto / reload と check --goto（P-6 の残り）**。仕様を先に書き（spec 04 / 06）、検証を共通の `Navigation` にまとめ、`Explorer` と `Check` に足した。単体テスト 4 件。Uptime Kuma（Git の対象外）の ops1 のモデルに `billing-url`（goto）と `reload` の操作を足し、探索で 5 回・2 回選ばれて合格。`check --goto` は、初めは Web でない端末を誤りにしていたが、サーバーと一緒に起動する使い方で邪魔になったので、Web の端末だけを動かすように変えた（仕様も同じ変更で直した）。

**1.23A — Web の goto / reload / locale（P-6）**。仕様を先に書き（spec 03 / 04 / 06 / 09）、Core の `WebNavigation`（行き先の解決と同じオリジンの確かめ、[仮案-50]）、検証、Runner、WebAdapter。単体テスト 13 件。Uptime Kuma（Git の対象外）に `navigate`（locale en-US、goto、reload）と `navigate-refused`（ほかのオリジン → 中断）を足した。実地で2つの不具合を見つけて直した: ホストの起動の設定の写し（`TerminalConfigs.For`）に新しい項目が無く locale が届かなかった。デスクトップの設定の保存で `faults` / `log.stdout` / `like` が消えていた（`TerminalDef.KeepUnedited`、単体テスト 1 件）。

**1.22A — 仕分けへの内部の文脈（E-3）**。`Timeline.StatesAt`、`Triage.BuildPrompt` に文脈の節。単体テスト 1 件。過去の実行（サンプル 2、自己試験 1）で `triage --dry-run` を流し、ほかの端末の状態とサーバーのログが入ることを見た（1 回 1,700〜2,500 トークン）。AI は呼んでいない。

**1.21A — 時系列の図と網羅の地図（E-1 / E-2）**。Core の `Timeline`（端末ごとの状態の区間、出来事の点、指摘とそのときの状態、制約・一致の矢印）、Host の `ReportDiagrams`（SVG）。単体テスト 2 件。eval の記録（stale-notify）で描いて、内蔵のブラウザーで見た（データ源・ログの端末は画面が無いので `(running)` の帯にした。`:target` の強調が図全体を塗ったので指摘の行だけに、近いステップの番号が重なったので省くようにした）。ガイドに画像 2 枚。

**1.20A — 操作の後の保持（G-12）**。ステップと探索の操作の `hold`。単体テスト 2 件。Uptime Kuma の探索（seed 1、`quiet: 1s`）: `hold` 無しでも今回は合格した（止めて 1.1 秒で戻したが、監視の確かめがその間に入らなかった。誤検出は時間の運しだい）。`hold: 3s` で間が 4.1 秒以上になり合格。ただし探索の通り道が変わり、知らせ（toast）が積み重なって 25 手のうち 9 手が「知らせを閉じる」になった（網羅の操作 12/28 → 6/28。G-13 の形。`hold` の不具合ではない）。

**1.19B — シナリオ 0 件の実行を合格にしない（不具合）**。`RunJudgement.Note`、Runner / Reporter が出す。単体テスト 1 件、CLI のテスト 1 件（誰も待っていない口に向けた sample の写し）。

**1.19A — Web の条件で絞った一覧（G-1）**。要素の `all: true`（当たったすべての要素の `items` / `count` / `exists`。Web の `css` だけ、検証あり）。Uptime Kuma のサンプル（Git の対象外）の ops1 / ops2 に `downNames` を足し、outage で `[web-shop]` → `[]` を確かめた。単体テスト 2 件。

**1.18A — データ源の最後の項目（G-8）**。`last: true`、負の添字。Uptime Kuma のサンプル（Git の対象外）にデータ源 `pubapi` を足した。単体テスト 2 件。

**1.17A — 状態ごとの禁止（G-10）**。禁止状態の `in: [状態]`（ダイアログが出ている間は直前の状態）。単体テスト 2 件。実際の題材ではまだ使っていない（Uptime Kuma のエラーの知らせは、サーバーのログで代えたまま）。

**1.16A — 入力の秘密（G-11）**。`${secret:名前}`、Core の `Secrets`、SECURITY.md。Uptime Kuma のシナリオ（Git の対象外）のパスワードを `secrets/kuma-admin` に移した。単体テスト 2 件。
- 注意（進め方）: シェルの heredoc と Python の文字列で `\` や改行を含む C# を書くと、エスケープが崩れてビルドが壊れることが 3 回あった（`'\n'`、`'\\'`）。バックスラッシュを含む行は Edit で書く。

**1.15A — 期待値のリスト（G-9）**。`key: [a, b]`、対応の `list:`。単体テスト 2 件。

**1.14A — 同じ種類の端末の共有（G-2）**。system.yaml の `like:`。サンプルの reception2 の写しのファイル 2 つを消した。写しは YAML に書いて読み直して作る（期待値の当てはめが同じことをテストで確かめた）。単体テスト 4 件。
- 注意（進め方）: eval を待つ間に次の版のコードを書き始めると、テストのプロジェクトがホストを参照しているのでビルドできず（eval の実行中はロック）、コミットの前に次の版の分を退避する手間が要った。待つ間は文書だけにする。

**1.13A — 標準出力のログ（G-7）**。`log: { stdout: true }`、ログの定義の検証。Uptime Kuma の system.yaml（Git の対象外）を `cmd /c … >> file` から書き換えて 4 シナリオ合格。単体テスト 4 件。

**1.12A — 自己試験**（利用者の指示「このツール自体を開発デバッグに使う。単体テストで足りないところをテーラリングして組み込む。見直しのルールを決める」）。[selftest/README.md](../selftest/README.md)、CLAUDE.md「Self-test」。
- テスター版（直前のコミット）が、開発版のデスクトップ画面（UIA）と試験対象のエージェント（ログ）を動かす。シナリオ 6。最初の実行で 5 件のうち 4 件が不合格・要確認 → 製品の不具合 1 件（端末の今の状態表示）、エージェントの弱点 2 件（プローブのパイプの取り合い、同じタイトルのページの切り替え）、画面の作り 2 件（一覧の仮想化、ページをまたいだ同じ要素名）を直して全部合格。

**1.11A — 案 G-5 期限の残る制約**（利用者の選択「G-5 制約の期限待ち」）。spec 04 §4.3、05 §5.2 / §5.3 / §5.3.2、06 §6.1 / §6.2、ガイド §6.3。
- 実行: 最後のステップの後、途中の判定の `Open`（きっかけが起きてまだ満たされず期限も来ていない制約）が無くなるまで、上限 `settings.deadlineWait`（既定 30s）まで待つ（`Runner.WaitForDeadlinesAsync`、記録 `deadlines.wait`）。判定: 期限の前に記録が終わった制約は `constraint-open`（要確認）。途中の判定は、相手が出来事の制約を期限 + `eventLag` まで保留（途中の指摘が終わってからの判定と食い違わないように）。[仮案-48]
- 確かめたこと: サンプルの写しで「受付の直後に終わるシナリオ」＋ `slow-display`（4 秒遅れ）。within 6s → 待って満たされた。最初の版は、待ちを抜ける瞬間に落ち着き中（`transientSettle`）の一覧の増減のきっかけを取りこぼして `constraint-open` になったので、空になってからも `transientSettle` + 100ms 見続けるようにした（その後は期限まで待って違反を確定）。`deadlineWait: 1s` → 打ち切って要確認。サンプル全シナリオ合格。`eval.ps1` の検出は 1.10A と同じ（slow-display の call-twice に中断による `constraint-open` が 1 件増えただけ）。
- 過去の記録 300 件を 1.10A と 1.11A の判定で判定し直し（各記録の `defs/` で）、違いは 6 件で、すべて「the scenario ended before the deadline」の違反が `constraint-open` に変わったもの。Uptime Kuma の 2 件（outage、pause-resume。G-5 を見つけた記録）は不合格 → 要確認、ほかはほかの指摘で不合格のまま。テスト 110 件。

**1.10A — テーラリング・ガイドと Node.js のプローブ**（利用者の指示「プローブや対象に応じた設定・アレンジを AI でうまく作れるように、テーラリングルール・ガイドをまとめ、実際の対象で試す」）。[proposals/rev-1.10A-results.md](proposals/rev-1.10A-results.md)。spec 02 §2.3 / §2.4、03 §3.1 / §3.3、09 §9.2、SECURITY.md。
- [tailoring.md](tailoring.md)（段 T-1〜T-7、アダプタの決定表、プローブを入れる判断と書き方のルール P-1〜P-8、線の形、アレンジ集、確かめ方）、スキル `statescope-tailor`。`probes/node/statescope-probe.js`。
- Uptime Kuma のサーバーにガイドどおりプローブを入れて試し、エージェントの不具合 3 つ（`cmd /c` で包んだサーバーの申告を黙って捨てる、ログの端末がプローブの値を載せない、ログの端末が起動の完了前から `running`）と Node の部品の不具合（つないだ直後に閉じる）を見つけて直した。バグ 7 種すべて検出、5 種で指摘が不具合の側（サーバー / 画面への配り方）を示すようになった。基準 2 回合格。サンプルは全シナリオ合格、ログの出来事を使うバグ 2 種の検出も変わらず。

**1.9A — 制約の相手の値の条件 `then.expect`**（利用者の指示「G-3 に進む」）。[oss-eval](proposals/oss-eval-uptime-kuma-2026-12-05.md) §7。spec 04 §4.3、05 §5.3、ガイド §5.4。
- then の端末の値の条件（状態・画面に依らない）。`reaches`・`data` と一緒なら同時にすべて、`event` とは一緒に書けない。キーは `WatchKeys` に入る。違反の文は `did not reach <キー> <条件> within …`。
- Uptime Kuma のサンプルの制約を書き換え、自動の探索（`actions`、`scenarios/explore.yaml`）を足した。シナリオの評価で 7 種すべて検出・基準合格。探索の記録は前の書き方で違反 3 件 → 新しい書き方で 0 件。探索だけ（種 1〜3）で基準 3/3 合格、バグ 5 種のうち 4 種は 3/3、resume-no-restart は 1/3。探索で G-12・G-13 を見つけ、モデルで避けた。テスト 106 件。

**1.8C — 案 G-4・G-6 の修正**（利用者の指示「G-4 と G-6 を直す」）。spec 04 §4.1 / §4.3、05 §5.3。
- G-4: `changes` を落ち着いた空でない値どうしの比較にした（[仮案-45] を広げた）。G-6: `${env:…}` / `${defs}` を YAML を読んだ後に置き換える（`DefinitionSet.ExpandPlaceholders`、辞書のキーは置き換えない）。
- 修正前後の判定で記録 198 件を判定し直し、違いは 1 件（1.0A のころの基準の誤検出が消えた）。途中の案で出た誤検出 1 件・検出の減り 1 件は直した。テスト 104 件。

**1.8B — 2 つ目の OSS の題材での評価**（利用者の指示。題材は利用者が Uptime Kuma を選んだ）。[oss-eval](proposals/oss-eval-uptime-kuma-2026-12-05.md)。
- Uptime Kuma 2.5.13（MIT）。`oss-samples/uptime-kuma/`（Git に入れない）。端末 6 つ、`KUMA_BUGS` で切り替えるバグ 7 種。7 種すべて検出、基準 16 件で誤検出 0。
- 不具合修正: 制約の `data.contains` の参照先をエージェントに読ませていなかった（1.5A から）。設定の機能の不足を案 G-1〜G-11 にまとめた。テスト 102 件。

**1.8A — 自動の探索**（ロードマップの4つ目）。[proposals/rev-1.8A-results.md](proposals/rev-1.8A-results.md)。spec 03、04、05、06 §6.1.3、09、10 §10.5.2。
- 探索（`actions`、`explore:`、`--seed` / `--episodes`、`repro/*.yaml`、`--shrink`、`onlyIn`）、網羅（`coverage.json`）、故障の注入（`restart` / `kill`、`faults`）、同時の操作（`parallel:`）、`quiet`。仮案-41〜45。
- 探索だけの評価（種 3 つ）でサンプルの 9 種のうち 7 種を検出、誤検出 0（race-number、recall-no-notify、cancel-reuse は見つけられず。cancel-reuse は種 6 だけ）。再起動の直後の値を `changes` と数えた誤検出、縮める処理の中断を直した。テスト 101 件。

**1.7A — その場で知らせる**（ロードマップの3つ目）。[proposals/rev-1.7A-results.md](proposals/rev-1.7A-results.md)。spec 05 §5.3.2、06、10 §10.5.2 / §10.5.3。
- 途中の判定（`Judge.Interim`、1 秒ごと、`! +Ns …`、`--no-interim`）、試験者の印（`mark`、`(after mark "…")`）、デスクトップの「借りる端末」「確かめる」。仮案-39、40。
- 評価は 1.6A と同じ結果で、途中で出た指摘はすべて終わってからの判定にもあった。途中の判定の最長 54ms。印が AI の仕分けのまとまりを分ける問題を直した。テスト 91 件。

**1.6A — 全体の整合**（ロードマップの2つ目）。[proposals/rev-1.6A-results.md](proposals/rev-1.6A-results.md)。spec 02 §2.3、04、05、09 §9.2。
- データ源の端末 `adapter: http`、一致の規則 `agreements`、きっかけ `adds` / `removes`、禁止状態の中身が新しくなったら別の指摘（[仮案-37]）、`transientSettle`（[仮案-38]）。サンプルに `db` 端末とバグ `stale-notify`。
- バグ 9 種 × 7 シナリオで基準は全合格、9 種すべて検出。直した不具合: 複数ファイルのモデルで `agreements` をまとめていなかった、出来事の時刻のさかのぼり方（[仮案-36] を置き換え）、起動し直しの瞬間の crash の見え方。テスト 84 件。

**1.5A — 内部の出来事**（利用者の方針から作った [ロードマップ](proposals/roadmap-2026-12-05.md) の最初の版）。[proposals/rev-1.5A-results.md](proposals/rev-1.5A-results.md)。spec 03 §3.3、04、05、06 §6.2、09 §9.2。
- モデルの `events`（ログの行のパターン、プローブの `StateProbe.Event`）、制約のきっかけ `enters` / `changes` / `event`、相手 `reaches` / `event`（前後 within、[仮案-35]）、比べ方 `contains`、出来事の禁止状態。サンプルにバグ `recall-no-notify` とシナリオ `call-twice`。
- 見張りで API から操作したとき、1.4A のモデルが見逃した cancel-no-notify・recall-no-notify を検出。バグ 8 種すべて検出、基準の誤検出なし。テスト 69 件。

**1.4A — 機能案 P-4 / P-5 / P-2**。[proposals/rev-1.4A-results.md](proposals/rev-1.4A-results.md)。spec 03、04、05、06 §6.1、09。
- P-4: 閉じ方の修正（サンプル 51.1 → 34.3 秒）、`run --attach`、`run --watch`。P-5: `statescope check`、MCP の `check_screen`。P-2: 観測の始め方（`observe.start`、`at-start`、system.yaml の `observe:`）。仮案-30〜34。
- スクリーンセーバーで UIA の操作が遅くなることを見つけ、`status.screensaver` で警告する。`check` の起動の失敗で落ちる不具合を直した。テスト 58 件。

**1.3A — サンプルの拡充と機能案**。
- 受付端末の2台目、シナリオ `concurrent-register`、バグ `race-number`。OSS の題材 Gitea 28.4（MIT、`oss-samples/gitea/`、Git に入れない）。シナリオの `type` / `select` の複数の欄を全部操作するよう直した。
- 機能案 [proposals/feature-proposals-2026-12-05.md](proposals/feature-proposals-2026-12-05.md)（P-1〜P-15）。

**1.2A — アプリのアイコン**。利用者のアイコンシートの左の大きな原画（602×618）を切り抜いて透明の正方形にし、各サイズを作った（`scripts/make_icons.py`、`assets/icon/`。シートの小さい見本は表示どおりの画素数ではない）。3つの exe、画面、トレイに使う。

**1.1A — デスクトップ画面**。[spec/10-desktop-ui.md](spec/10-desktop-ui.md)。
- `src/StateScope.Desktop`（WPF）: 設定、実行、端末の今、要確認の仕分け、日本語と英語。CLI と同じ処理を呼ぶ（Host に `LiveSession`、`Runner.EventWritten`、Core に `Yaml.Serialize`）。自分で起動したウィンドウだけを UIA のパターンで操作して確かめた。テスト 43 件。ガイドに節と画面写真（`scripts/guide_capture.cs -- desktop`）。

**1.0A — 第一版を作り切った**（利用者の指示「推奨案で進め、記録を残して後で確認する」）。
- P-1〜P-6 を一通り作り、サンプルシステムで端から端まで動かした: コア（定義の型と検証、判定エンジン、記録、通信の形式）、エージェント（Kestrel の WebSocket、生の UIA3 COM、Playwright、ログ転送、プローブの受け口）、ホスト CLI（validate / run / observe / rejudge / report / triage / explore / lint-ids / schema / token / mcp）、サンプル（サーバー＋WPF＋WinForms＋Web、バグ6種、`eval.ps1`）、AI（MCP サーバー 9 ツール、スキル2つ、`claude -p` の分類）、spec 01〜09、使い方ガイド [guide/index.html](guide/index.html)。テスト 40 件。
- 評価: バグ 6 種すべて検出、基準の誤検出 0、`eval.ps1 -Repeat 5` で同じ結果（表と詳細は [spec 07 §7.3](spec/07-tech-and-phases.md)）。
- 公開への備え: private のリポジトリに置き、`LICENSE`（MIT）、`SECURITY.md`、`THIRD-PARTY-NOTICES.md`、README の英日併記と Known limitations、[publishing.md](publishing.md)、CLAUDE.md の「Publication readiness」。
