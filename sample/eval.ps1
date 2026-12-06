# サンプルシステムで検出率と誤検出を測る(concept §10, P-7)。
# 前提: エージェントが同じ PC で動いていること(sample/README.md の手順)。
# 使い方: powershell -File sample/eval.ps1 [-Bugs slow-display,crash-input] [-Repeat 1] [-Explore [-Episodes 3] [-Seed 1]]
#   -Explore: シナリオの代わりに自動の探索(scenarios/explore.yaml)を、種を 1 ずつ変えて Episodes 回流す(1.8A)
# 出力: sample/statescope/runs/eval-<日時>.md(Git の対象外)
param(
    [string[]]$Bugs = @("", "slow-display", "double-register", "cancel-no-notify", "name-exception", "flash-dialog", "crash-input", "race-number", "recall-no-notify", "stale-notify", "cancel-reuse"),
    [int]$Repeat = 1,
    [switch]$Explore,
    [int]$Episodes = 3,
    [int]$Seed = 1
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$defs = Join-Path $PSScriptRoot "statescope"
$host_ = Join-Path $root "src/StateScope.Host/bin/Debug/net10.0/statescope.exe"
if (-not (Test-Path $host_)) { throw "build first: dotnet build StateScope.slnx" }

$rows = @()
foreach ($bug in $Bugs) {
    for ($i = 1; $i -le $Repeat; $i++) {
        $env:SAMPLE_BUGS = $bug
        $label = if ($bug) { $bug } else { "(none)" }
        Write-Host "=== bugs: $label (#$i)"
        $runArgs = if ($Explore) { @("--scenario", "explore", "--seed", "$Seed", "--episodes", "$Episodes") } else { @() }
        $out = & $host_ run $defs @runArgs 2>&1 | Out-String
        Write-Host $out
        $runDir = ([regex]::Match($out, "run \S+: .* -> (.+)")).Groups[1].Value.Trim()
        $v = Get-Content (Join-Path $runDir "verdicts.json") -Raw -Encoding UTF8 | ConvertFrom-Json
        $byScenario = @{}
        foreach ($s in $v.scenarios) {
            $kinds = ($s.steps | ForEach-Object { $_.findings } | ForEach-Object { $_.kind } | Sort-Object -Unique) -join ","
            $byScenario[$s.id] = "$($s.verdict)" + $(if ($kinds) { " ($kinds)" } else { "" })
        }
        $rows += [pscustomobject]@{ Bug = $label; Run = (Split-Path $runDir -Leaf); Overall = $v.verdict; Scenarios = $byScenario }
    }
}
Remove-Item Env:SAMPLE_BUGS -ErrorAction SilentlyContinue

$ids = @($rows | ForEach-Object { foreach ($k in $_.Scenarios.Keys) { [string]$k } } | Sort-Object -Unique)
# 配列の中の + は , より後に評価されるので、各行を括弧で囲む
$md = @("# StateScope sample evaluation $(Get-Date -Format 'yyyy-MM-dd HH:mm')", "",
        ("| bug | run | overall | " + ($ids -join " | ") + " |"),
        ("|---|---|---|" + (($ids | ForEach-Object { "---" }) -join "|") + "|"))
foreach ($r in $rows) {
    $md += "| $($r.Bug) | $($r.Run) | $($r.Overall) | " + (($ids | ForEach-Object { $r.Scenarios[$_] }) -join " | ") + " |"
}
$file = Join-Path $defs ("runs/eval-" + $(if ($Explore) { "explore-" } else { "" }) + (Get-Date -Format "yyyyMMdd-HHmmss") + ".md")
$md | Set-Content -Path $file -Encoding utf8
Write-Host "saved $file"
