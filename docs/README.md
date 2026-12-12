# docs/ — document index / 文書の索引

*English first — 日本語は後半*

## For users and AI assistants

| Document | Language | What |
|---|---|---|
| [guide/en.html](guide/en.html), [guide/ja.html](guide/ja.html) | English, Japanese | **Manual**: installation, configuration, writing definitions, running and reading results, desktop app, AI integration, unattended runs, troubleshooting |
| [ai/setup-guide.md](ai/setup-guide.md) | English | **Target analysis and setup guide for AI assistants** (procedure, rules, syntax reference, probe protocol, pitfalls). Shipped with the Claude Code skill `statescope-setup` in the package |
| [tailoring.md](tailoring.md) | Japanese | Detailed tailoring rules and case studies behind the AI guide (read by the `statescope-tailor` skill in this repository) |
| [../SECURITY.md](../SECURITY.md) | English, Japanese | Security model and reporting |

## For developers (design and development records, Japanese)

| Document | What |
|---|---|
| [spec/](spec/README.md) | **Specification** — the source of truth for behaviour; code follows it. Each chapter ends with open items and tentative decisions (`[仮案-NN]`) |
| [plan.md](plan.md) | Progress, next steps, the list of tentative decisions awaiting review, what is not yet verified, development gotchas |
| [Version.md](Version.md) | Version history |
| [publishing.md](publishing.md) | Publication policy and how a version is published to the public repository |
| [requirements-decisions.md](requirements-decisions.md) | Requirement clarifications and decision log (K-n, 2.x-n, U-n) |
| [concept.md](concept.md) | Original concept study (background; the spec wins on conflict) |
| [proposals/](proposals/) | Feature proposals, roadmap, evaluation reports on open-source targets, per-version result reports (history) |
| [../prototype/](../prototype/README.md) | Throwaway spikes and their measurements |
| [../selftest/](../selftest/README.md) | Self-test definitions (StateScope tests StateScope) |
| [../sample/](../sample/README.md) | The sample system, its planted bugs and the evaluation script |
| [../deploy/](../deploy/README.md) | Building and scanning the distribution package |

---

## 日本語

### 利用者・AI 向け

| 文書 | 言語 | 内容 |
|---|---|---|
| [guide/ja.html](guide/ja.html)、[guide/en.html](guide/en.html) | 日本語、英語 | **マニュアル**: 導入、設定、定義の書き方、実行と結果の読み方、デスクトップ画面、AI との連携、夜間の無人実行、困ったとき |
| [ai/setup-guide.md](ai/setup-guide.md) | 英語 | **AI 向けのデバッグ対象の分析・セットアップ要領書**（手順、ルール、構文の早見表、プローブの線の形、落とし穴）。配布物では Claude Code のスキル `statescope-setup` と一緒に入る |
| [tailoring.md](tailoring.md) | 日本語 | 要領書の元になった詳しいテーラリングのルールと事例（このリポジトリのスキル `statescope-tailor` が読む） |
| [../SECURITY.md](../SECURITY.md) | 英語、日本語 | 安全の考え方と報告の方法 |

### 開発者向け（設計・開発の記録）

上の表のとおり。仕様書（[spec/](spec/README.md)）が振る舞いの正で、制作は仕様書を基に進める。進捗と再開の場所は [plan.md](plan.md)。`proposals/` と `prototype/` は経緯の記録。
