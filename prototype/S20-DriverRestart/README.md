# S-20: ブラウザーのドライバーが途中で終わったとき（1.69B）

実行の途中で Playwright のドライバー（エージェントの子の node）を止め、その後の起動が回復するかを見る。Edge は画面なしで動く。自分で起動したものだけを止める。

    python -X utf8 prototype/S20-DriverRestart/check.py <statescope.exe> <StateScope.Agent.exe>

結果（2026-12-25、Windows）: 1.68B は止めた後の起動 2 回が両方 `Process exited`。1.69B は 1 回目の起動で作り直し（記録に `driverRestarted`）、2 回とも起動した。
