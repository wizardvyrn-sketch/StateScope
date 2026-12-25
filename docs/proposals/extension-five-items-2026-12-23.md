# 拡張 5 項目の影響範囲と段階の計画（2026-12-23、クラウド）

利用者の依頼（2026-12-23）: 次の 5 つを、SprintEye で影響範囲を分析し、似たカテゴリの改造から段階を踏んで製作する。

1. 外部スクリプトやネットワーク応答の結果を合否判定に利用できる
2. 起きてはいけない事項の制約を判定に組み込める
3. シナリオ上で発生しうる既知の異常動作は不合格判定にしない
4. ログ取り込み: 多言語（まず日本語の文字コード）、日をまたぐ動作ログ
5. UI 要素: 表・コンボボックスなどで、入っている文字列から選択・操作する

分析の道具: SprintEye 0.87D の `trace impact`（台帳 = StateScope 1.63F の開発の木、`prototype/**`・`probes/**` は除外）。下の表は、洗い出しの上位に、関数名と仕様書を読んで補ったもの。**訂正（同じ日）**: 最初の版で「Agent の呼び出しが解決できないので順位に出にくい」と書いたのは誤り。SprintEye 0.88A で解析の入力を直した（未解決 1958 → 2）が、順位はほとんど変わらない。上位を占めるのはファイル単位の共変更とテストの関数（実測は SprintEye の `docs/review/analyzer-coverage-study-2026-12-23.md`）。したがって Agent の部品（段 2・3）は、語の洗い出しだけに頼らず `--fn`・`--file` で直接指す。

## 1. 今あるもの（仕様書・コードから）

| 項目 | 今あるもの | 足りないもの |
|---|---|---|
| 1 スクリプト・ネットワーク | ステップの `check: { command, pass: exit0/true, within, every, env }`（1.61A）。`adapter: http`（1.6A）は JSON の応答を周期的に読んで値にする（モデル・制約・一致で使える） | ステップで **HTTP の応答（状態コード・本文の JSON の値）を 1 回確かめる**書き方。スクリプトの**出力の値**を後のステップ・制約で使うこと（今は合否だけ） |
| 2 起きてはいけない事項 | 端末ごとの `forbidden`（`dialog` / `screen` / `expect` / `process` / `log`、状態ごとの `in:`）。違反は不合格（`forbidden`） | **端末をまたぐ**・ログや HTTP の値と画面の値を組み合わせた「起きてはいけない」（例: 受付が「受付済み」なのにサーバーのログに `rollback`）。シナリオの区間だけで効く禁止 |
| 3 既知の異常を不合格にしない | `known.yaml`（1.47A）: 判定は変えず「既知」の印（夜間の要約・終了コード・JUnit で別扱い）。ダイアログの `allow`（1.45A） | シナリオ・ステップで**起きてよい異常**を書き、当てはまる指摘を不合格に数えない（判定を変える）。`known.yaml` は「判定を変えない」と決めてあるので別の書き方が要る |
| 4 ログ | `adapter: log`（json / text の pattern、時刻は `DateTimeOffset.TryParse`、読み取りは UTF-8 決め打ち） | 文字コードの指定（Shift_JIS / EUC-JP / UTF-16）。時刻だけの行（`23:59:58` → `00:00:01`）の日付の繰り上げ、書式の指定 |
| 5 表・コンボ | `select` / `addSelect`（項目の名前の完全一致）、`itemName: text`、表のセル `cell: { row, column }`（行は番号か行の名前）（1.40A） | 文字列の**部分一致・正規表現**での選択。表の**行を、ある列のセルの文字で探して**、その行の別の列を読む・操作する |

## 2. 影響範囲（SprintEye の洗い出しの上位から、製品の部品だけ）

| 項目 | 主な部品 |
|---|---|
| 1 | `Check.RunAsync`・`Runner.RunCheckAsync`・`Runner.RunCommandAsync`（Host）、`ScenarioDef`（`check` の定義）、`HttpAdapter.Loop`（Agent）、`DefinitionSet.Validate`、`DefinitionIndex`（索引に `check` を出す） |
| 2 | `Evaluator.Forbidden`・`Judge.Evaluate`（Core/Judging）、`ModelDef`、`DefinitionSet.Validate`・`WatchKeys`、`DefinitionIndex.Constraint`、`Cli.Rejudge` |
| 3 | `KnownIssues.Apply`・`Matches`（Core/Judging/Nightly）、`Judge.Evaluate`、`Reporter.Html`・`Markdown`、`JUnit.Build`、`Timeline.One`、`Cli.RunScenarios` |
| 4 | `LogAdapter.Parse`・`DrainLogs`・`Observe`・`LaunchAsync`・`OnOutput`（Agent）、`LogDef`（`SystemDef`）、`DefinitionSet.Validate` |
| 5 | `UiaAdapter`（選択・セル）・`WebAdapter`・`AtspiAdapter`（Agent）、`ScreensDef`（要素の定義）、`ScenarioDef`（`do`）、`OperationRules`（下書き）、`Judge`（操作の記録） |

## 3. 似たカテゴリと段階（おすすめの順）

| 段 | カテゴリ | 項目 | 層 | 確かめ方 |
|---|---|---|---|---|
| 0 | 道具の準備 | SprintEye の解析の入力を直す（複数の TFM・`FrameworkReference`・TFM の条件・netstandard） | SprintEye | **済み（SprintEye 0.88A）**。テストの関数を予算の外に分けるのも済み（0.89A） |
| 1 | 判定の拡張 | **1a** スクリプト・HTTP の結果を合否に → **1b** 起きてはいけない事項（端末をまたぐ禁止）→ **1c** 起きてよい異常（不合格に数えない） | Core（定義・判定）＋ Host | Linux の単体テストと `rejudge`。1c は 1a・1b で増える指摘にも効くので最後 |
| 2 | 取り込み | **4** ログの文字コード・日またぎ | Agent（LogAdapter）＋ 定義 | Linux の単体テスト（ファイルを書いて読む）。Windows の Shift_JIS のログは手元で 1 回 |
| 3 | 操作 | **5** 表・コンボの文字列から選ぶ | Agent（UIA・Web・AT-SPI）＋ 定義 | Web は Linux の Playwright で。UIA は手元の Windows（サンプルの表・コンボ） |

理由: 判定の 3 つは同じ部品（定義の読み込み・検証・判定・報告）を通り、1a の値を 1b が使い、1c が全部の指摘に効く。ログと操作はエージェントの別々の部品で、Windows・エミュレータの確認が要る分を後ろに寄せる。段 0 は道具の準備で、段 1 と並べて進めてよい（段 1 を止める理由は無い）。

**結果（2026-12-23）: 段 0〜3 を実施した**（SprintEye 0.88A・0.89A、StateScope 1.64A〜1.68B）。利用者は次の 5 点をすべておすすめで決めた。違えた点は 1 つ: 4 の日付の決め方は「読んだ時刻に一番近い日」にした（[仮案-100]。ふつうの日またぎでは同じ結果で、0 時の直後に読み始めた場合も正しい）。足した点は 2 つ: 日付ごとに替わるログのファイル（4）、実行中の値で表の行を指す `do` の `row`（5）。

## 4. 利用者が決めること（おすすめ）

1. **ネットワーク応答の意味**（項目 1）: おすすめ = ステップの `check` に `http: { url, method, status, expect: { path: 条件 } }` を足す（1 回の確かめ）。周期的に読む値は今の `adapter: http` を使う。スクリプトの出力の値（`capture`）は後回し。
2. **起きてはいけない事項の書き場所**（項目 2）: おすすめ = モデルに端末をまたぐ `never:`（条件は今の `expect` と同じ書き方で、端末名つきの値・ログの出来事を組み合わせる。当てはまれば不合格 `forbidden`）。シナリオの `setup` で区間を絞れる形に。
3. **起きてよい異常の扱い**（項目 3）: おすすめ = シナリオ・ステップに `tolerate:`（指摘の種類・端末・文の部分一致・区間）。当てはまった指摘は記録と報告に「許容」と残し、判定・終了コードには数えない。`known.yaml`（判定を変えない）はそのまま。
4. **日またぎの日付の決め方**（項目 4）: おすすめ = 時刻だけの行は、読み始めた日の日付を付け、前の行より 12 時間以上戻ったら 1 日進める。書式の明示 `timeFormat` も足す。
5. **文字列からの選び方**（項目 5）: おすすめ = `select` の値に `{ contains: … }` / `{ pattern: … }` を書けるようにし、表の行は `cell: { row: { column: 名前, contains: … }, column: 状態 }`。複数当たれば誤り（黙って最初を選ばない）。

## 5. 手元でしか確かめられないこと（段ごとに plan.md へ手順を書く）

- 段 2: Windows で Shift_JIS のログを出すアプリ（サンプルのサーバーの出力を Shift_JIS で書く設定）を読む。
- 段 3: Windows の UIA（サンプルの WPF の表・コンボ）、Linux の AT-SPI（VM）。
