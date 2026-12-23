# 1.63E の手元の再確認と 1.63F の Windows の確認（2026-12-23）

PC: Windows 11（ビルドは 1.63F。1.63E との違いは `YamlDotNet` の版だけ）。エミュレータ API 35・API 33（窓なし、読み取り専用で起動）。

## Android（name 版 `greet`・id 版 `greet_id`、各 20 回）

| 条件 | API 35 greet | API 35 greet_id | API 33 greet | API 33 greet_id |
|---|---|---|---|---|
| 1.63F、起動直後 | 7/20 | 16/20 | 18/20 | 19/20 |
| 1.63F、温まった状態 | 20/20 | 20/20 | 20/20 | 20/20 |
| 1.63D、温まった状態（比較） | 19/20 | 20/20 | — | — |

- 外れはすべて `needsreview` の `undefined state for 0.5〜0.8s (screen=Form, dialog=-)`。
- エージェントのログの `holding the last screen` は、起動直後の 80 回で 1 回、温まった状態の回で 0 回。`reading it as the same screen` は 0 回。
- 同じ条件の比較で 1.63F が 1.63D より悪くはなっていない。起動直後の差は、エミュレータの遅さが主な原因と見られる（推定）。

## Windows（2 台構成のサンプル、VM のエージェント 1.63F）

画面を出す端末（受付 2・呼出表示・切り出し）をすべて VM に置き、PC はサーバー・データ読み取り・ヘッドレスの管理画面だけ（`make-defs.ps1 -VmTerminals display,reception2,cropper,reception`）。11 シナリオすべて pass。状態 28/30、制約 13/13。

## 確かめていないこと

- 1.63E の保持の処理が効く場面（条件がほとんど起きなかった）。
- `sample/eval.ps1`（仕込みバグ）、自己試験（デスクトップ画面）、配布物の ZIP。
