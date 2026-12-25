# S-19: 折りたたみ・HTML の id・開閉（Web、1.69A）

窓（UIA）と同じ書き方の `id:` だけの画面の定義で、閉じた `<details>` の中を「無い」と読むこと、`expand` / `collapse` が必要なときだけ押すことを、本物のブラウザーで確かめる小さなページ。画面なしの Linux でも流せる。

```bash
(cd prototype/S19-WebFold/www && python3 -m http.server 5119 &)
dotnet run --project src/StateScope.Host -- token new prototype/S19-WebFold/secrets/agent.token
export STATESCOPE_CHROMIUM=/path/to/chrome
src/StateScope.Agent/bin/Debug/net10.0/StateScope.Agent --token-file prototype/S19-WebFold/secrets/agent.token --no-tray &
dotnet run --project src/StateScope.Host -- run prototype/S19-WebFold
```

- `ok`: 合格になること。入れ子の折りたたみ（外が閉じていれば、内が開いていても無い）、見出しの中は読めること、もう開いて（閉じて）いれば押さないこと（押した回数で確かめる）。
- `refused-plain`: 開閉の状態が分からない要素への `expand` は中断（`use click`）。
- `refused-folded`: 閉じた中の要素は押せず、理由に `inside a closed <details>` と出る。

結果（2026-12-24、Chromium、Linux）: 3 本とも期待どおり。
