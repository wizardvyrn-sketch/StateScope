# S-1: UIA 読み取りの遅延と負荷（使い捨て）

結果のまとめ: [../review/spike-S-1-2026-12-05.md](../review/spike-S-1-2026-12-05.md)

| フォルダ | 内容 |
|---|---|
| `S1Target/` | 計測対象。`--ui wpf\|winforms --count N [--mutate-ms M]`。テキストボックス N 個（AutomationId `e0`..）と、QPC の時刻を書く `stamp` を持つウィンドウ。アクティブにせずに表示する |
| `S1Bench/` | 計測コンソール。S1Target を自分で起動し、読み取りだけを行う（入力はしない）。FlaUI.UIA3 5.0.0 で起動とウィンドウ取得、計測は FlaUI が包む UIA3 の COM（`Interop.UIAutomationClient`）を直接呼ぶ |

## 動かし方

```
dotnet build -c Release S1Target
dotnet build -c Release S1Bench
cd S1Bench
dotnet bin/Release/net10.0-windows/S1Bench.dll --ui wpf,winforms --counts 100,1000,5000 --iter 30 --seconds 10
dotnet bin/Release/net10.0-windows/S1Bench.dll --diag --counts 100   # 階層ごとの呼び出し時間（遅い節を探す）
```

結果の JSON は `S1Bench/runs/`（コミットしない）。

## 計測の項目

| キー | 内容 |
|---|---|
| `find_refs_ms` | 参照要素 10 個を AutomationId で1個ずつ `FindFirst(Descendants)` |
| `refs_live_ms` | 保持した参照要素 10 個の値を `GetCurrentPropertyValue` で読む（10 回のプロセス間呼び出し） |
| `refs_live_flaui_ms` | 同じことを FlaUI の API（`Patterns.Value.Pattern.Value`）で |
| `refs_cached_ms` | 参照要素 10 個を OR 条件の `FindAllBuildCache(Descendants)` で1回に |
| `refs_updatedcache_ms` | 保持した参照要素ごとに `BuildUpdatedCache` |
| `full_live_ms` | 全ツリーを `FindAll` し、要素ごとに4項目をキャッシュなしで読む |
| `full_cached_ms` | 全ツリーを `FindAllBuildCache(Descendants)` で1回に |
| `full_subtree_ms` | ルートに `TreeScope_Subtree` のキャッシュ要求を付けて `BuildUpdatedCache`（1回）、キャッシュ済みの子をたどる |
| `full_children_bfs_ms` | 階層ごとに `FindAllBuildCache(Children)` |
| `load_*` | 200ms ごとに読み続けたときの、対象アプリと計測側の CPU 使用率（1コア = 100%）。間に合わない場合は連続で読む |
| `detect_poll{100,200}_ms` | 対象が 137ms ごとに書く QPC 時刻を、保持した要素のポーリングで読んだときの、変化から検出までの遅延 |
