# 1.63B の再確認（エミュレータ API 35・API 33、2026-12-20）

[1.63A の確かめ](spike-1.63A-bridge-check-2026-12-19.md)で見つかった 4 件の直し（1.63B）を、同じ 2 つのエミュレータで確かめた記録。使い捨ての確かめ（製品コードは変えていない）。数と ID だけを書く。
対象: StateScope-dev の `1e684be`（1.63C、1.63B の `ba331e9` を含む）。橋渡しの APK・ホスト・エージェントはこの版から作り直した。エミュレータは API 35（`s17`）と API 33（`s33`）、窓なし。

## 結論

| 直し（1.63B） | 確認 | 結果 |
|---|---|---|
| `windows` の `activity` が起動直後の最初の呼び出しから入る | 橋渡しの直接確認（各 10 回 × 2 通りの順、各 API） | **20/20**（両 API） |
| `clearCache()` の無い API 33 で `refresh()` を使う | `find` の応答・Compose の値 | `how: "refresh"`・`fresh: true`。押した直後 9/20、100 ms 後 20/20 |
| 橋渡しの入れ直しの後の 1 回目が中止にならない | 別の鍵・別の版の橋渡しに替えて 1 回 | **両 API とも 1 回目から合格**（ログ `reinstalling and reconnecting` 1 行） |
| シナリオの `do: { back: true }` | `statescope run` | 動く（id 版 20 回のうち 19 回が合格、下記） |
| `name:` を元の大小で書ける（[仮案-95]） | 橋渡しの直接確認は合格、**`statescope run` は 40/40 で落ちた**（各 API 20 回） | **新しい不具合を 1 件見つけた**（下記、原因は確定・直しも確かめた） |

`screen … never appeared`（前回の画面が決まらない失敗）は、id 版の 20 回では 0 回。エージェントのログの `using the launched one`（`am start -W` の Activity で補う行）は 0 行 — 橋渡しが自分で Activity を答えられたので、補う経路は使われなかった。

## 1) 橋渡しの約束（`m7_bridge_contract.py`、各 API 1 回）

| | API 35 | API 33 |
|---|---|---|
| 項目 | **38/38 合格**（前回の 35 に 3 件追加: `how`・`cache:true` の `how`・`name: "Greet"`） | **38/38 合格**（前回は 33/35。外れた 2 件が直った） |
| `windows`（30 回、ms） | 中央値 12.9・最大 336.9 | 中央値 4.4・最大 35.0 |
| `find` 3 つの探し方（ms） | 中央値 37.5・最大 185.0 | 中央値 7.4・最大 19.1 |
| `find` 1 つ・キャッシュあり（ms） | 中央値 10.7・最大 24.2 | 中央値 4.0・最大 5.4 |
| `act`（2 回、ms） | 中央値 53.8・最大 88.5 | 中央値 36.5・最大 63.1 |
| ANR 中 `windows`（8 回、ms） | 中央値 306.1・最大 310.3、`blocked: true` | 中央値 305.1・最大 306.2、`blocked: true` |
| `find` の `how` / `fresh` | `clear` / true | **`refresh` / true**（前回は fresh: false） |
| Compose、押した直後（40 回） | 37/40 が新しい値、残りは 0.4 秒以内に新しい（3/3） | 10/40 が新しい値、**残り 30 は 50 ms 後に新しい（30/30）**（前回: 0/40、0.4 秒後も 39/40 が古いまま） |

API 35 の `windows` と `find` は、前回（`windows` 中央値 4.9・最大 19.8、`find` 17.0・37.8）より遅い。2 台のエミュレータが同じ PC で動いていた影響かもしれないが、切り分けていない。`windows` の最大 336.9 ms の原因は未確認。

## 2) `refresh()` と起動直後の `activity`（`m10_refresh_activity.py`、各 API）

| | API 35 | API 33 |
|---|---|---|
| Compose 20 回、`find` の `how` / `fresh` | `clear` / true | `refresh` / true |
| 押した直後に新しい値 | 15/20 | 9/20 |
| 100 ms 後に新しい値 | 20/20 | 20/20 |
| `find` の時間（ms） | 中央値 61.9・最大 76.7 | 中央値 6.5・最大 17.4 |
| 最初の `windows` に `activity`（橋渡しが先 → アプリを起動、10 回） | 10/10（43〜199 ms） | 10/10（211〜399 ms） |
| 最初の `windows` に `activity`（アプリが先 → 橋渡しを起動、10 回。1.63A で空になった順） | 10/10（13〜22 ms） | 10/10（12〜33 ms） |

「橋渡しが先」の最初の呼び出しが 200〜400 ms かかる回がある（API 33）。`dumpsys` で求めているためと思われるが、確かめていない。

## 3) `statescope run`（`greet` 10 回 × 2 API、id 版 `greet_id` 10 回 × 2 API）

定義: `prototype/A1-Measure/statescope/`。`greet` は挨拶のボタンを `name: Greet`（レイアウトに書いた大小）で押し、最後に `do: { back: true }`（2 つ目の画面から戻る）を足したもの。`greet_id` は同じ流れでボタンを id（`btn_greet`）で押す。

| 流し方 | API 35 | API 33 |
|---|---|---|
| `greet`（`name: Greet`）、10 回ずつを 2 組 | **0/20** | **0/20** |
| `greet_id`（id、back あり） | **10/10**（6.0〜6.4 秒） | **9/10**（5.5〜6.3 秒）＋ 1 回 `needsreview` |
| 橋渡しの直しを一時的に当てた `greet` | 10/10 | 10/10 |

- `greet`（`name:`）が落ちる文: `[unreached] phone did not reach Greeted within 3s (was Start); after type fld_name="Alice" (step 2), no change seen on phone; closest at … txt_greeting.text was "Hello, nobody" (expected = Hello, Alice)`、続けて `[action-failed] action failed on phone: click btn_greet_text: element btn_greet_text not found (waited 3.0s)`。
- `greet_id` の API 33 の 1 回（1 回目）: `[undefined] +5.9s phone: undefined state for 0.7s (screen=Form, dialog=-)`。5 つの状態・5 つの遷移は全部通ったあと、`back` で Form に戻った直後に、どの状態にも当たらない 0.7 秒があった。判定は `needsreview`（落ちではない）。原因は未確認（戻った直後の読みが古い値だった可能性）。
- エージェントのログの `using the launched one`: 0 行（両 API・全実行）。

### `name:` が橋渡しに届かない不具合（新規、原因確定）

- 現象: `name:` で書いた要素は、エージェント経由だと 40/40 の実行で見つからなかった。橋渡しの直接確認（`m7`）は合格していた。
- 原因: エージェントは探し方を `{"key":…, "id": null, "name": "Greet", …}` と、`id` を **null で送る**。橋渡しの `Bridge.java` は `sp.optString("id", null)` で読むが、Android の `org.json` は JSON の null に文字列 `"null"` を返すので、`id` が「`null` という id」になり、`name` の側に進まない。`m11_null_id_spec.py` で橋渡しに直接送って確定: `id` を省くと 1 件、`"id": null` を付けると 0 件、`id` だけの探し方は 1 件。1.63A 以降の `name:` の要素はすべて影響を受ける（`id:` の要素は影響なし）。1.63B の単体テストの偽の橋渡しは null を送られても読める作りで、すり抜けた。
- 直しの案（1 行、**製品コードには当てていない**。確かめにだけ一時的に当て、元に戻した）:

```diff
-            String id = sp.optString("id", null), name = sp.optString("name", null);
+            String id = sp.isNull("id") ? null : sp.optString("id", null), name = sp.isNull("name") ? null : sp.optString("name", null);
```

  当てた橋渡しで `greet`（`name: Greet`）は API 35・API 33 とも 10/10。`Bridge.java` は `git checkout` で戻し、APK も作り直した。`optString` で読む他の場所（`op`・`token`・`pkg`・`act` の `value`）は、null が来ない・使う時だけ読むので影響しない。

## 4) 入れ直し（各 API 1 回）

橋渡しを、別の鍵で作った A-1 の橋渡し（`prototype/A1-Measure/out/bridge.apk`、`hello` の答えに `protocol` が無い）に替えてから `statescope run`（`greet_id`）。

| | API 35 | API 33 |
|---|---|---|
| 結果 | 合格（7.4 秒） | 合格（9.2 秒） |
| エージェントのログ | `bridge protocol ? != 1; reinstalling and reconnecting` → `installing the bridge` → `the installed bridge was signed with another key; reinstalling it` | 同じ |

1.63A では同じ状況で、1 回目の実行が `bridge version mismatch (reinstalled; retry)` で中止していた。

## 確かめていないこと

- 橋渡しの `protocol` だけが違う（鍵は同じ）古い版での入れ直し（この確かめの「古い版」は別の鍵の A-1 の橋渡しで代用）。
- API 30〜32、実機、複数台の同時の `statescope run`、Linux のエージェント、`goto` / `select`。
- 画面写真（ホストの窓・レポートの見た目）。

## 追加・変更したファイル（`prototype/A1-Measure/`）

`m10_refresh_activity.py`、`m11_null_id_spec.py`、`run_loop.py`（N 回流して合格数と文を数える）、`m7_bridge_contract.py`（`how`・`Greet` の項目を追加）、`statescope/`（`greet` を `name: Greet` と `back` で更新、`greet_id` を追加）。
