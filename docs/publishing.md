# 公開の方針と手順

StateScope は 2026-12-06（1.31A）から GitHub の公開リポジトリ `wizardvyrn-sketch/StateScope` で公開している。開発の履歴は非公開のリポジトリ（`origin`）に置き、公開側には版ごとに 1 コミットを送る。
このファイルは、公開の方針と、版を公開側へ反映する手順の正。日々の製作ルールは [../CLAUDE.md](../CLAUDE.md) の「Publication」。

## 1. 決めたこと

| 項目 | 決定 |
|---|---|
| 置き場所 | 公開: `wizardvyrn-sketch/StateScope`（既定のブランチ `main`）。開発の履歴: 非公開のリポジトリ（`origin`）。非公開のリポジトリを公開に切り替えない |
| 履歴 | 公開側は 1.31A を 1 コミットで始めた独立の履歴。以後は版ごとに、開発の木をそのまま 1 コミットにして足す（開発のコミットは送らない） |
| 公開名義 | 作成者・記録者ともに GitHub のアカウント名と、その `…@users.noreply.github.com` のアドレス |
| ライセンス | MIT（`LICENSE`、著作権者の表記は GitHub のアカウント名）。依存パッケージの表記は `THIRD-PARTY-NOTICES.md`（`scripts/third_party_notices.py` で生成） |
| 言語 | README・SECURITY・ライセンスの表記は英語＋日本語。マニュアルは日英。仕様書などの `docs/` は日本語 |
| AI の利用 | コードと文書の多くを AI（Claude Code）で作ったことを README に書く。コミットには Co-Authored-By の行を付ける |
| 版と配布 | 版は `1.45A` の形。タグ `v<版>` の push で `release.yml` が Release（pre-release）に ZIP と `.sha256` を添付する。ZIP はフレームワーク依存 |
| 別モジュール | `extensions/<名前>/`（1.52A、[仮案-87]。今は `extensions/qt`）: 公開のリポジトリには入れる（コードは MIT）が、**配布物の ZIP には入れない**。依存（PySide6 = LGPL-3.0）は同梱せず、README の先頭にライセンスを書く。`THIRD-PARTY-NOTICES.md` は本体の配布物の分だけ |
| CI | `ci.yml`（`main` への push で build・test・Python のプローブ・追跡ファイルの検査）。UIA を使う端から端までの試験は CI では動かさない |

## 2. 版を公開側へ反映する手順

1. **開発側で版をコミットする**（関門は CLAUDE.md の Self-test）。README の状態の行と Known limitations（英日）を今の版に合わせる。
2. **送る中身を検査する**（前回の反映の基点からの差分 `git diff <基点> HEAD` と、追跡ファイルの全体）:
   - `python -X utf8 deploy/scan.py --tracked .`（本名・ユーザー名・ホームのパス・マシン名・メール・トークンの形）。メールは同梱の第三者のものだけであること
   - 差分を目で見る: 環境の情報（OS のビルド番号、CPU、IP など）、利用者個人の使い方・他のプロジェクトへの言及、実データ（`runs/`、`secrets/`、`*.token`、`*.jsonl`、`*.db`、証拠画像、要素ツリー）が無いこと。画像は目で見る（架空のデータだけ）
   - 依存を変えたら `THIRD-PARTY-NOTICES.md` を作り直してあること（`dotnet restore` → `python -X utf8 scripts/third_party_notices.py`）
3. **公開用ブランチに 1 コミットを作る**: `public-main`（公開の `main` と同じ）に、開発の HEAD の木をそのまま載せ、公開名義で 1 コミットにする（`git -c user.name=… -c user.email=…`。リポジトリの設定は変えない）。本文は「StateScope <版>: <要約>」。
4. **公開側へ push する**: `git push public public-main:main`（通常の push。強制 push はしない）。CI（build-test）の成功を確かめる。
5. **タグと Release（利用者が求めたとき）**: 公開のコミットに軽量タグ `v<版>` を付けて push すると、`release.yml` が ZIP と `.sha256` を Release に添付する。認証なしで取り直して SHA-256 の一致と `deploy/scan.py` の ok を確かめ、Release の題と説明（前の版からの変更・ハッシュ・英日）を書き直す。ランナーでは個人名の検査が形だけになるので、ZIP は手元でも検査する。
6. **基点を記録する**: `docs/plan.md` の「公開」の行に、今回の公開のコミットと、それと同じ木の開発のコミット（次の差分の基点）を書く。

初回の公開（新しいリポジトリを非公開で作り、検査してから公開に切り替える、脆弱性報告の有効化、匿名での確認）は、利用者のスキル「git-publish-check-n-execute」の手順で行った。

## 3. 公開後も続ける確認

未確認のことは README の Known limitations と `docs/plan.md` の「確かめていないこと」に書く。

- [ ] 実際の案件（または実案件に近いシステム）で、定義ファイルを作り、夜間の無人実行を何度か回した
- [ ] 誤検出が実用に耐える範囲（`eval.ps1 -Repeat 5` と実案件の両方）
- [ ] 複数の PC（LAN）での動作と遅延（2 台の構成 `sample/lan/` は済み）
- [x] Chrome / Firefox（1 台の PC）
- [x] サンプルでの評価の繰り返し（`eval.ps1 -Repeat 5`、誤検出 0）
- [ ] トレイ常駐のエージェント、ログオン時の自動起動
- [ ] `claude -p` による分類と MCP サーバーを、実際の Claude Code で使った
- [ ] `docs/plan.md` の仮案（特に ★）を確定した

## 4. 今後の候補

- 英語版の文書: README、マニュアル、AI 向けの要領書はある。残りは sample/README、selftest/README、仕様書の概要
- 版の付け方（今の形のままか、SemVer にするか）
- `CONTRIBUTING`（受け付けるか、受け付けないなら README に書く）
