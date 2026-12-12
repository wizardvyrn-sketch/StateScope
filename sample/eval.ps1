# サンプルシステムで検出率と誤検出を測る(concept §10, P-7)。
# 前提: エージェントが同じ PC で動いていること(sample/README.md の手順)。
# 使い方: powershell -File sample/eval.ps1 [-Bugs slow-display,crash-input] [-Repeat 1] [-Explore [-Episodes 3] [-Seed 1]] [-Defs <定義>] [-Scenario a,b]
#   -Scenario: run only these scenarios (1.41A); only they are checked, $ExpectText is not. e.g. repeat the race on two PCs:
#     powershell -File sample/eval.ps1 -Defs sample/statescope-lan -Bugs race-number -Scenario concurrent-register -Repeat 10
#   -Defs: 別の定義で流す(2 台構成の sample/statescope-lan など。sample/lan/README.md)。出力もその runs/ に置く
#   -Explore: シナリオの代わりに自動の探索(scenarios/explore.yaml)を、種を 1 ずつ変えて Episodes 回流す(1.8A)
# 出力: sample/statescope/runs/eval-<日時>.md(Git の対象外)
# 見つけるはずのシナリオ($Expect)と照らして、見逃し・バグ無しでの不合格を数える(関門。見逃しがあれば終了コード 1。-Explore では照らさない)
param(
    [string[]]$Bugs = @("", "slow-display", "double-register", "cancel-no-notify", "name-exception", "flash-dialog", "crash-input", "race-number", "recall-no-notify", "stale-notify", "cancel-reuse", "display-no-reconnect", "name-check-modal", "slow-image", "crop-offset", "cancel-uploads", "notice-loop"),
    [int]$Repeat = 1,
    [switch]$Explore,
    [int]$Episodes = 3,
    [int]$Seed = 1,
    [string]$Defs = "",
    [string[]]$Scenario = @()
)
$ErrorActionPreference = "Stop"
# -File で渡すと配列にならず "a,b" の 1 つの文字列になるので、カンマで分ける(先頭が空なら「バグ無し」の行)
$Bugs = @($Bugs | ForEach-Object { $_ -split "," } | ForEach-Object { $_.Trim() })
$Scenario = @($Scenario | ForEach-Object { $_ -split "," } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$root = Split-Path -Parent $PSScriptRoot
# PowerShell の変数は大文字小文字を区別しないので、$defs は引数の $Defs と同じもの
if ($Defs) { $defs = (Resolve-Path $Defs).Path } else { $defs = Join-Path $PSScriptRoot "statescope" }
$host_ = Join-Path $root "src/StateScope.Host/bin/Debug/net10.0/statescope.exe"
if (-not (Test-Path $host_)) { throw "build first: dotnet build StateScope.slnx" }

# バグごとに、合格しないはずのシナリオ(どれか 1 つでなく、すべて)。書いていないバグ(cancel-reuse: 探索でだけ見つかる)は照らさない
$Expect = @{
    "slow-display" = @("register", "call", "cancel"); "double-register" = @("register"); "cancel-no-notify" = @("cancel")
    "name-exception" = @("name-symbol"); "flash-dialog" = @("register"); "crash-input" = @("name-hash")
    "race-number" = @("concurrent-register"); "recall-no-notify" = @("call-twice"); "stale-notify" = @("register")
    "display-no-reconnect" = @("server-restart"); "name-check-modal" = @("name-symbol")
    # お知らせは起動の 1 秒後から、閉じて 0.7 秒ごと。3 回目(max 2 を超える)で見つかる(1.5 秒ごとでは 3 回目が後片付けの後になり見逃した)
    "notice-loop" = @("register", "call", "cancel", "call-twice")
    # 画像の切り出し(2026-12-08)
    "slow-image" = @("crop-save", "crop-cancel", "crop-large"); "crop-offset" = @("crop-save", "crop-large"); "cancel-uploads" = @("crop-cancel", "crop-large")
}
# 出力に出るはずの文(実行の仕組みの回帰を捕まえる): つながらない表示端末の到達は giveUpAfter であきらめる(1.35A U-2(B)、自己試験の M7)
$ExpectText = @{ "display-no-reconnect" = "gave up on Listing"; "notice-loop" = "appeared 3 times (max 2)" }
# 判定の始まり(中断でなく不合格のはず): モーダルを開く入力は 1.37A から途中で返り(X-8)、禁止のダイアログで止まる
$ExpectVerdict = @{ "name-check-modal" = @{ "name-symbol" = "fail" } }
# 環境で見逃しうる(見逃しても終了コードに数えない): race-number は 2 台の登録の間隔に依る(スクリーンセーバーの間に見逃した、1.35A)
$Flaky = @("race-number")

$rows = @()
foreach ($bug in $Bugs) {
    for ($i = 1; $i -le $Repeat; $i++) {
        $env:SAMPLE_BUGS = $bug
        $label = if ($bug) { $bug } else { "(none)" }
        Write-Host "=== bugs: $label (#$i)"
        $runArgs = if ($Explore) { @("--scenario", "explore", "--seed", "$Seed", "--episodes", "$Episodes") } elseif ($Scenario.Count) { @("--scenario", ($Scenario -join ",")) } else { @() }
        $out = & $host_ run $defs @runArgs 2>&1 | Out-String
        Write-Host $out
        $runDir = ([regex]::Match($out, "run \S+: .* -> (.+)")).Groups[1].Value.Trim()
        $v = Get-Content (Join-Path $runDir "verdicts.json") -Raw -Encoding UTF8 | ConvertFrom-Json
        $byScenario = @{}
        foreach ($s in $v.scenarios) {
            $kinds = ($s.steps | ForEach-Object { $_.findings } | ForEach-Object { $_.kind } | Sort-Object -Unique) -join ","
            $byScenario[$s.id] = "$($s.verdict)" + $(if ($kinds) { " ($kinds)" } else { "" })
        }
        $check = ""
        if (-not $Explore) {
            if (-not $bug) {
                $bad = @($byScenario.Keys | Where-Object { -not $byScenario[$_].StartsWith("pass") })
                $check = if ($bad.Count -eq 0) { "ok" } else { "UNEXPECTED: " + ($bad -join ", ") }
            } elseif ($Expect.ContainsKey($bug)) {
                $ran = { param($sc) $Scenario.Count -eq 0 -or $Scenario -contains $sc } # -Scenario: check only the scenarios that ran
                $missed = @($Expect[$bug] | Where-Object { (& $ran $_) -and (-not $byScenario.ContainsKey($_) -or $byScenario[$_].StartsWith("pass")) })
                if ($Scenario.Count -eq 0 -and $ExpectText.ContainsKey($bug) -and -not $out.Contains($ExpectText[$bug])) { $missed += "text '$($ExpectText[$bug])'" }
                if ($ExpectVerdict.ContainsKey($bug)) {
                    foreach ($sc in @($ExpectVerdict[$bug].Keys | Where-Object { & $ran $_ })) {
                        if (-not "$($byScenario[$sc])".StartsWith($ExpectVerdict[$bug][$sc])) { $missed += "$sc should be $($ExpectVerdict[$bug][$sc]) (was $($byScenario[$sc]))" }
                    }
                }
                $check = if ($missed.Count -eq 0) { "ok" } elseif ($Flaky -contains $bug) { "missed (flaky): " + ($missed -join ", ") } else { "MISSED: " + ($missed -join ", ") }
            } else { $check = "-" }
        }
        $rows += [pscustomobject]@{ Bug = $label; Run = (Split-Path $runDir -Leaf); Overall = $v.verdict; Check = $check; Scenarios = $byScenario }
    }
}
Remove-Item Env:SAMPLE_BUGS -ErrorAction SilentlyContinue

$ids = @($rows | ForEach-Object { foreach ($k in $_.Scenarios.Keys) { [string]$k } } | Sort-Object -Unique)
# 配列の中の + は , より後に評価されるので、各行を括弧で囲む
$md = @("# StateScope sample evaluation $(Get-Date -Format 'yyyy-MM-dd HH:mm')", "",
        ("| bug | run | overall | check | " + ($ids -join " | ") + " |"),
        ("|---|---|---|---|" + (($ids | ForEach-Object { "---" }) -join "|") + "|"))
foreach ($r in $rows) {
    $md += "| $($r.Bug) | $($r.Run) | $($r.Overall) | $($r.Check) | " + (($ids | ForEach-Object { $r.Scenarios[$_] }) -join " | ") + " |"
}
$file = Join-Path $defs ("runs/eval-" + $(if ($Explore) { "explore-" } else { "" }) + (Get-Date -Format "yyyyMMdd-HHmmss") + ".md")
$md | Set-Content -Path $file -Encoding utf8
Write-Host "saved $file"
if (-not $Explore) {
    # -clike: -like ignores case, so "missed (flaky)" also matched "MISSED*" (counted twice and ended with exit code 1)
    $failed = @($rows | Where-Object { $_.Check -clike "MISSED*" -or $_.Check -clike "UNEXPECTED*" })
    $flakyMiss = @($rows | Where-Object { $_.Check -clike "missed (flaky)*" })
    foreach ($r in $failed + $flakyMiss) { Write-Host "  $($r.Bug): $($r.Check)" }
    Write-Host ("check: {0} ok, {1} missed or unexpected, {2} flaky miss" -f @($rows | Where-Object { $_.Check -eq "ok" }).Count, $failed.Count, $flakyMiss.Count)
    if ($failed.Count -gt 0) { exit 1 }
}
