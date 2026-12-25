# S-18: 入っている文字列から選ぶ・表の行を探す（Web、1.68A）

`select` の条件（`contains` / `pattern`）、表のセル（`cell` の行を列の値で探す）、ステップの `row` を、本物のブラウザーで確かめる小さなページ。画面なしの Linux でも流せる。

```bash
(cd prototype/S18-WebPicks/www && python3 -m http.server 5099 &)
dotnet run --project src/StateScope.Host -- token new prototype/S18-WebPicks/secrets/agent.token
export STATESCOPE_CHROMIUM=/path/to/chrome
src/StateScope.Agent/bin/Debug/net10.0/StateScope.Agent --token-file prototype/S18-WebPicks/secrets/agent.token --no-tray &
dotnet run --project src/StateScope.Host -- run prototype/S18-WebPicks
```

- `ok`: 合格になること。`<select>`、自作のコンボ（`role=combobox`、押してから 0.2 秒後に開く）、0.7 秒後に描かれ 0.3 秒ごとに描き直される表（要素が入れ替わっても押せる）、選ばれた行（`aria-selected`）。
- `ok` の最後の手順（1.68B）: `map`・`constructor` のように、ブラウザーの組み込みと同じ名前の要素も読めること。
- `refused-*`: 中断になり、理由に候補が並ぶこと（2 つ以上に当たる・当たらない・列が無い・選ばれた行が無い）。

結果（2026-12-23、Chromium、Linux）: 7 本とも期待どおり。
