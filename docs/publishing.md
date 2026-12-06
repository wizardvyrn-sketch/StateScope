# 公開に向けた方針と点検項目

StateScope は当面 GitHub の **private** リポジトリ（`wizardvyrn-sketch/StateScope`）で運用を試し、使い勝手と一定の効果が確かめられたら、ブラッシュアップして公開ツールにする。
このファイルは、その公開の判断と作業のための正。日々の製作ルールは [../CLAUDE.md](../CLAUDE.md) の「Publication readiness」。

## 1. 決めたこと（2026-12-05）

| 項目 | 決定 |
|---|---|
| 置き場所 | GitHub `wizardvyrn-sketch/StateScope`、private。既定のブランチは `main` |
| 履歴 | private の間は、手元の履歴をそのまま送る（作成者に個人のメールアドレスが入っている）。**公開するときは、履歴を 1 コミットにまとめた新しいリポジトリを公開名義で作る**（§3）。private のリポジトリを public に切り替えない |
| ライセンス | MIT（`LICENSE`、著作権者の表記は GitHub のアカウント名）。依存パッケージの表記は `THIRD-PARTY-NOTICES.md`（`scripts/third_party_notices.py` で生成） |
| 言語 | README・SECURITY・ライセンスの表記は英語＋日本語。仕様書などの `docs/` は日本語（英語化は公開の判断の後） |
| AI の利用 | コードと文書の多くを AI（Claude Code）で作ったことを README に書く。コミットには Co-Authored-By の行を付ける |
| 公開の判断（2026-12-06） | 1.31A で公開を進める。§2 の未確認の項目は README の状態の行と Known limitations に正直に書き、試行は公開後も続ける |
| 公開用のリポジトリ（2026-12-06） | 旧 private のリポジトリを `StateScope-dev` に改名し（非公開のまま。公開後にアーカイブ）、公開用を `wizardvyrn-sketch/StateScope` として新しく作る |
| 公開名義（2026-12-06） | 作成者・記録者ともに GitHub のアカウント名と、その `…@users.noreply.github.com` のアドレス |
| 版と配布（2026-12-06） | 版は今の形のまま（1.31A、タグ `v1.31A`）。GitHub の Release に ZIP と `.sha256` を添付する。ZIP はフレームワーク依存（仮案-53 を確定） |

## 2. 公開を判断する前に確かめること（運用試行）

2026-12-06: 下の未確認の項目は残したまま 1.31A で公開を進めると決めた（§1）。未確認のことは README の Known limitations に書く。

- [ ] 実際の案件（または実案件に近いシステム）で、定義ファイルを作り、夜間の無人実行を何度か回した
- [ ] 誤検出が実用に耐える範囲（`eval.ps1 -Repeat 5` と実案件の両方）
- [ ] 複数の PC（LAN）での動作と遅延（S-4 の残り）
- [x] Chrome / Firefox（1台の PC、2026-12-05）
- [x] サンプルでの評価の繰り返し（`eval.ps1 -Repeat 5`、誤検出 0、2026-12-05）
- [ ] トレイ常駐のエージェント、ログオン時の自動起動
- [ ] `claude -p` による分類と MCP サーバーを、実際の Claude Code で使った
- [ ] `docs/plan.md` の仮案（特に ★）を確定した
- [ ] WPF の証拠画像の中身が白くなる問題の原因が分かった（または制限として明記した）

## 3. 公開の作業（そのときの手順）

手順の詳細は、利用者のスキル「git-publish-check-n-execute」に従う（確認してから実行、1 操作ずつ、非公開で全部そろえてから最後に公開）。StateScope に固有の点:

1. **新しいリポジトリを作る。** 履歴のない公開用ブランチ（`git checkout --orphan`）を、公開名義（`…@users.noreply.github.com`）で 1 コミットにする。private のリポジトリはアーカイブする。
2. **中身を検査する**（送る前のコミットと、GitHub から取り直したミラーの両方）:
   - 本名、Windows のユーザー名、`C:\Users\<名前>`、マシン名、メールアドレス、トークン（`ghp_`, `github_pat_`, `sk-`, `-----BEGIN … PRIVATE KEY` など）
   - `runs/`、`secrets/`、`*.token`、`*.jsonl`、`*.db`、証拠画像、要素ツリーが入っていないこと
   - `prototype/review/` などの計測結果に書いた環境の情報（CPU のコア数、OS のビルド番号、Insider 版など）を残すか
   - 文書の中の、利用者個人の使い方・他のプロジェクトへの言及
   - 画像は目で見る（サンプルの架空のデータ以外が写っていないこと）
3. **`THIRD-PARTY-NOTICES.md` を作り直す**（`dotnet restore` → `python -X utf8 scripts/third_party_notices.py`）。版を上げた依存が反映されていること。
4. **配布物（バイナリ）を出す場合**: 公開用コミットのきれいな作業ツリーで `deploy/build.ps1` を流して作り直す（1.27A。Release 構成で、`Directory.Build.props` の `PathMap` と Release の `DebugType=none` により PDB のパスとユーザー名が入らない。構成は spec 02 §2.6.1）。スクリプトが配布する ZIP そのものを `deploy/scan.py` で検査し（作業 PC のユーザー名・マシン名・ホームのパス・Git の名前とメール・トークンの形・PDB のパス）、SHA-256 の `.sha256` を作る。ZIP には `LICENSE`、`THIRD-PARTY-NOTICES.md`、`licenses/`（MIT・Apache-2.0 の全文）、`SECURITY.md` が入る。メールアドレスの一覧（同梱の第三者のもの）は目で確かめる。未署名の exe は SmartScreen の警告が出ることを README とマニュアルに書いてある。
5. **公開に切り替えた直後に**、非公開の脆弱性報告を有効にし（`SECURITY.md` の記載どおりにする）、ログインしていない状態で README・LICENSE・SECURITY が見えることを確かめる。

## 4. 公開前に直したいこと（候補）

- 主な文書の英語版: README、マニュアル（`docs/guide/en.html`）、AI 向けの要領書（`docs/ai/setup-guide.md`）は 1.27A で英語版あり。残りは sample/README、selftest/README、仕様書の概要
- 公開前の追跡ファイルの点検は `python -X utf8 deploy/scan.py --tracked .` でもできる（1.27A。ミラーの全履歴の点検は §3 のスキルの手順で行う）
- CI（GitHub Actions の Windows ランナーで `dotnet build` / `dotnet test`。UIA を使う端から端までの試験は CI では動かさない）
- 版の付け方（1.0A 形式のままか、SemVer にするか）と、配布の形（ソースだけか、Release に ZIP か）
- `CONTRIBUTING`（受け付けるか、受け付けないなら README に書く）
