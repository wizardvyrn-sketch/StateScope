# StateScope 仕様書（1.0A 〜 現在の版）

構想検討書（[../concept.md](../concept.md)）と決定記録（[../requirements-decisions.md](../requirements-decisions.md)）を、第一版の実装に合わせて章に分けた仕様書。
**第一版の振る舞いの正はこの仕様書**（食い違ったら、決定記録 → 仕様書 → 構想書の順に正とする）。各章の末尾に、その章の未決事項・仮案を置く。
**設計・仕組みの決定はこの仕様書に書き、制作はこの仕様書を基に進める**（2026-12-06 の方針）。[../plan.md](../plan.md) には、進捗、検証中の仮案、確かめていないこと、作業上の注意（開発環境・スクリプト）だけを置く。

仮案（`[仮案-NN]`）は、代案のある中から推奨案で仮に実装し、検証・利用者の確認を待っている決定。仕様書の本文には今の動き（仮案の内容）を書き、印 `[仮案-NN]` を付ける。代案と確定の条件は plan.md の「仮案の一覧」。確定したら印を外し、plan.md の一覧から「確定」に移す。

| 章 | 内容 |
|---|---|
| [01-overview.md](01-overview.md) | 概要、第一版の範囲、要件との対応 |
| [02-components.md](02-components.md) | 構成要素（ホスト、エージェント、プローブ SDK、サンプルシステム）と動作環境 |
| [03-symbols-and-protocol.md](03-symbols-and-protocol.md) | 状態記号、ホストとエージェントの通信、属性の読み方 |
| [04-definitions.md](04-definitions.md) | 定義ファイル（system / screens / model / scenarios）のスキーマ |
| [05-judge.md](05-judge.md) | 判定エンジン（状態、禁止状態、未定義、制約、ステップとシナリオの結果） |
| [06-run-and-record.md](06-run-and-record.md) | シナリオ実行、記録（events.jsonl）、証拠、再判定、レポート |
| [07-tech-and-phases.md](07-tech-and-phases.md) | 技術の選定、P-0 の結果、フェーズの状況 |
| [08-ai.md](08-ai.md) | AI の連携（MCP サーバー、スキル、実行後の分類） |
| [09-debug-and-logs.md](09-debug-and-logs.md) | デバッグとログ、セキュリティ、運用の注意 |
| [10-desktop-ui.md](10-desktop-ui.md) | デスクトップ画面（設定、実行、端末の今、要確認の仕分け）、テーマ、表示言語（1.1A） |

各章の本文に、機能を足した版（1.4A、1.5A など）を括弧で書いてある。版ごとの変更は [../Version.md](../Version.md)。
