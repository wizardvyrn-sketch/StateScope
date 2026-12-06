# 自己試験（StateScope で StateScope を試す、1.12A）

単体テスト（`tests/`）は Core の判定・定義・CLI を見るが、**デスクトップ画面、エージェント、実行の流れのつながり**は見えない。
そこを、StateScope 自身で試す。

- **テスター版**: 直前のコミットをビルドしたもの（`.selftest/tester/`、Git の対象外）。試す側。
- **試験対象**: 今の作業ツリーの開発版（`src/*/bin/Debug/`）。試される側。

テスター版を前の版に固定するのは、試す側と試される側に同じ不具合が入って見逃すのを避けるため。

## 流し方

```
powershell -ExecutionPolicy Bypass -File scripts/selftest.ps1            # 開発版をビルドして全シナリオ
powershell -ExecutionPolicy Bypass -File scripts/selftest.ps1 -Scenario nav,lang -NoBuild
powershell -ExecutionPolicy Bypass -File scripts/selftest.ps1 -Refresh   # 版をコミットした後: テスター版を作り直す
```

スクリプトは、テスター版のエージェントを 7710 番で起動し、テスター版のホストで `selftest/statescope` を流し、終わったらエージェントを止める。
終了コードはホストと同じ（0 = 全部合格）。記録は `selftest/statescope/runs/`（Git の対象外）。
試験対象のエージェント（端末 `sut-agent`）はサンプルの接続先 7700 番で待ち受けるので、**別に 7700 番のエージェントを動かしていると失敗する**（止めてから流す）。
開発版のビルドは、試験対象のエージェントや画面が動いている間は失敗する。

## 構成

| 端末 | 何か | 読み方 |
|---|---|---|
| `desktop` | 開発版のデスクトップ画面（`--defs sample/statescope --lang en --settings runs/desktop.json --no-splash`） | UIA。ページはタイトルが同じなので、そのページにしか無いボタンで決める |
| `sut-agent` | 開発版のエージェント（サンプルのトークン、`--probe-pipe statescope-probe-sut`） | ログ（`runs/sut-agent.log`、text 形式） |

| シナリオ | 確かめること |
|---|---|
| `nav` | 版の表示、ページの行き来、設定の画面に端末が 6 つ、実行の画面にサンプルのシナリオ |
| `lang` | 言語を切り替えても、ページと状態が保たれる |
| `desktop-run` | 画面からサンプルの `name-hash` を流して合格が出る。実行の一覧の行（`all: true` の要素 `rowIds` / `rowStatus`）が、流す前は 0 行、終わると `[name-hash]` / `[PASS]`。制約: 実行が試験対象のエージェントにつながる（`host connected` のログ） |
| `desktop-stop` | 全部を流して途中で止めると、後始末して結果が出る |
| `live` | 端末の今で試験対象のエージェントにつなぎ、状態の表示が LIVE VIEW になり、切ると戻る |
| `review` | 仕分けの画面に記録が並び、判定し直しの出力が出る |

画面の文言（`STATUS // IDLE` など）は英語で起動して比べる（`Strings/en.json`）。

## 見つけたこと（1.12A）

- 端末の今につないでも状態の表示が「待機中」のまま（ライブ表示を入れたときに変化を知らせていなかった）→ 直した。
- 同じ PC の 2 つのエージェントがプローブのパイプを取り合う → `--probe-pipe` と環境変数 `STATESCOPE_PROBE_PIPE`。
- シナリオの一覧が仮想化されていて、画面の外の項目が UIA から見えない → 仮想化をやめた。
- ページをまたいで同じ要素名（`ConsoleBox`）があり、ページを変えても前のページの要素を読み続けた → 名前を分けた。エージェントは画面 ID が変わったら要素を探し直すようにした（テスター版がこの版になると効く）。

## テスター版の制約（今のテスター版に合わせた回避）

定義はテスター版が読む。**新しい書き方・機能は、その版をテスター版にしてから使う**。今の回避: なし。

- （済）1.11A のテスター版では `settings.undefinedSettle: 2500ms` が要った（タイトルが同じままページが変わると、要素を探し直すまで最大 2 秒かかった）。テスター版を 1.12A にして外し、既定（500ms）で 6/6 合格。

見直しの決まりは、リポジトリの `CLAUDE.md`「Self-test」にある。
