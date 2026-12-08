# Nightly unattended run of the sample (S3 rehearsal; docs/proposals/improvement-steps-2026-12-07.md):
# for Task Scheduler on the host PC (registration: sample/lan/README.md). Does not start or stop agents -- they stay
# resident (tray, --keep-awake); an agent that does not answer is reported and the night ends with exit code 3.
#   1. checks that every agent in system.yaml accepts a TCP connection
#   2. runs eval.ps1 (every planted bug, -Repeat times) on the definitions
#   3. writes runs/nightly-<time>.md: lock state before/after, the eval check line, delay/clock/evidence per sample/lan/latency.ps1
# -Rounds N (long-run trial, e.g. 3 rounds = about 75 minutes with every bug): runs eval N times in a row and adds a table
# per round (minutes, check line, VM clock offset, this PC's agent memory / handles, processes left behind). On every
# night sample/lan/watch-procs.ps1 samples this PC's processes once a minute; the report summarises it with the growth of runs/.
# Usage: powershell -ExecutionPolicy Bypass -File sample\nightly.ps1 [-Defs sample\statescope-lan] [-Repeat 1] [-Bugs a,b] [-Rounds 1]
# Exit code: eval's (0 = every bug found as expected, 1 = a miss in any round), 3 = an agent did not answer.
[CmdletBinding()]
param([string]$Defs = '', [int]$Repeat = 1, [string]$Bugs = '', [int]$Rounds = 1, [int]$KeepDays = 14)

$ErrorActionPreference = 'Stop'
if (-not $Defs) { $Defs = Join-Path $PSScriptRoot 'statescope' }
$Defs = (Resolve-Path $Defs).Path
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$runs = Join-Path $Defs 'runs'
New-Item -ItemType Directory -Force $runs | Out-Null
$report = Join-Path $runs "nightly-$stamp.md"
$log = Join-Path $runs "nightly-$stamp.log"
$started = Get-Date

# LogonUI runs while the lock screen (or the sign-in screen) is up: a hint, not a proof
function LockState { if (Get-Process LogonUI -ErrorAction SilentlyContinue) { 'locked (LogonUI running)' } else { 'unlocked' } }

$md = @("# StateScope nightly $(Get-Date -Format 'yyyy-MM-dd HH:mm')", '', "- definitions: $Defs", "- machine: lock state at start: $(LockState)")

# 0. old records (sample/lan/prune-runs.ps1)
$md += "- cleanup: " + $(if ($KeepDays -le 0) { 'off (-KeepDays 0)' } else { & (Join-Path $PSScriptRoot 'lan\prune-runs.ps1') -Runs $runs -KeepDays $KeepDays })

# 1. agents
$down = @()
foreach ($m in [regex]::Matches([IO.File]::ReadAllText((Join-Path $Defs 'system.yaml')), '(?m)^  ([A-Za-z0-9_-]+):\s*\{\s*address:\s*"([^":]+):(\d+)"')) {
    $name = $m.Groups[1].Value; $addr = $m.Groups[2].Value; $port = [int]$m.Groups[3].Value
    $tcp = New-Object Net.Sockets.TcpClient
    try { $ok = $tcp.ConnectAsync($addr, $port).Wait(3000) -and $tcp.Connected } catch { $ok = $false } finally { $tcp.Dispose() }
    $md += "- agent ${name} (${addr}:$port): $(if ($ok) { 'answers' } else { 'NO ANSWER' })"
    if (-not $ok) { $down += $name }
}
if ($down.Count -gt 0) {
    $md += @('', "Stopped: agent(s) $($down -join ', ') did not accept a connection (not started, firewall, VM off or asleep).")
    $md | Set-Content -Path $report -Encoding utf8
    Write-Host "agent(s) not answering: $($down -join ', ') -> $report"
    exit 3
}

# 2. eval, Rounds times (its own console output goes to the log); this PC's processes are sampled meanwhile
function RunsSizeMB { [Math]::Round((Get-ChildItem -Path $runs -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum / 1MB, 1) }
function Skews([string[]]$dirs) {
    # clock offsets the host measured for agents other than "local" (the VM), min..max over the given runs
    $v = @(foreach ($d in $dirs) {
        $e = Join-Path $d 'events.jsonl'
        if (Test-Path $e) { [regex]::Matches([IO.File]::ReadAllText($e), '"ev":"clock","rt":"[^"]+","data":\{"agent":"(?!local")[^"]+","rttMs":[-0-9.E]+,"skewMs":([-0-9.E]+)') | ForEach-Object { [double]::Parse($_.Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture) } }
    })
    if ($v.Count -eq 0) { '-' } else { '{0:0.0}..{1:0.0}' -f ($v | Measure-Object -Minimum).Minimum, ($v | Measure-Object -Maximum).Maximum }
}
$sizeBefore = RunsSizeMB
$procCsv = Join-Path $runs "nightly-$stamp-procs.csv"
$stopFile = Join-Path $runs "nightly-$stamp.stop"
$watch = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
    "`"$(Join-Path $PSScriptRoot 'lan\watch-procs.ps1')`"", '-Out', "`"$procCsv`"", '-IntervalSeconds', '60', '-StopFile', "`"$stopFile`"")
$evalArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'eval.ps1'), '-Defs', $Defs, '-Repeat', "$Repeat")
if ($Bugs) { $evalArgs += @('-Bugs', $Bugs) }
$code = 0; $checks = @(); $misses = @(); $evalMds = @(); $roundRows = @()
for ($round = 1; $round -le $Rounds; $round++) {
    $roundStart = Get-Date
    "=== round $round of $Rounds ($(Get-Date -Format 'HH:mm:ss'))" | Out-File -FilePath $log -Encoding utf8 -Append
    $text = (& powershell.exe @evalArgs *>&1 | Out-String)
    $text | Out-File -FilePath $log -Encoding utf8 -Append
    if ($LASTEXITCODE -ne 0 -and $code -eq 0) { $code = $LASTEXITCODE }
    $check = ([regex]::Match($text, '(?m)^check: .*$')).Value.Trim()
    $checks += $(if ($check) { $check } else { 'no check line (see the log)' })
    $evalMds += ([regex]::Match($text, '(?m)^saved (.+\.md)\s*$')).Groups[1].Value
    $misses += @([regex]::Matches($text, '(?m)^  \S+: (MISSED|UNEXPECTED|missed \(flaky\)).*$') | ForEach-Object { "round ${round}: $($_.Value.Trim())" })
    $roundDirs = @(Get-ChildItem -Directory $runs | Where-Object { $_.Name -match '^\d{8}-\d{6}' -and $_.CreationTime -ge $roundStart } | ForEach-Object { $_.FullName })
    # after a round no sample app, host or Playwright browser should be left; the agents stay
    $now = & (Join-Path $PSScriptRoot 'lan\watch-procs.ps1') -Once
    $agent = $now | Where-Object Group -eq 'agent'
    $left = @($now | Where-Object { $_.Group -in 'sample', 'host', 'browser' -and $_.Count -gt 0 } | ForEach-Object { "$($_.Group) $($_.Count)" })
    $roundRows += "| $round | $(Get-Date $roundStart -Format 'HH:mm') | $([Math]::Round(((Get-Date) - $roundStart).TotalMinutes, 1)) | $($roundDirs.Count) | $($checks[-1] -replace '^check: ', '') | $(Skews $roundDirs) | $($agent.WorkingSetMB) | $($agent.Handles) | $(if ($left.Count) { $left -join ', ' } else { 'none' }) |"
}
New-Item -ItemType File -Force $stopFile | Out-Null
if (-not $watch.WaitForExit(15000)) { $watch.Kill() }
Remove-Item $stopFile -ErrorAction SilentlyContinue

$md += @("- lock state at end: $(LockState)", "- took: $([int]((Get-Date) - $started).TotalMinutes) min, eval exit code $code", '', '## result', '')
for ($i = 0; $i -lt $Rounds; $i++) { $md += "- $(if ($Rounds -gt 1) { "round $($i + 1): " })$($checks[$i])" }
$md += $misses | ForEach-Object { "  - $_" }
$md += @("- eval table: $($evalMds -join ', ')", "- console log: $log", '')
if ($Rounds -gt 1) {
    $md += @('## rounds', '', '| round | start | minutes | runs | check | VM clock offset ms | agent MB (this PC) | agent handles | left behind |', '|---|---|---|---|---|---|---|---|---|')
    $md += $roundRows
    $md += ''
}
$md += @('## resources (this PC, every minute)', '', "- runs folder: $sizeBefore MB -> $(RunsSizeMB) MB; free disk: $([Math]::Round((Get-PSDrive ($runs.Substring(0, 1))).Free / 1GB, 1)) GB", "- samples: $procCsv", '')
if (Test-Path $procCsv) { $md += & (Join-Path $PSScriptRoot 'lan\watch-procs.ps1') -Summary $procCsv }
$md += ''

# 3. delay, clock and evidence of the runs made tonight
$tonight = @(Get-ChildItem -Directory $runs | Where-Object { $_.Name -match '^\d{8}-\d{6}' -and $_.CreationTime -ge $started } | Sort-Object Name | ForEach-Object { $_.FullName })
if ($tonight.Count -gt 0) {
    $md += @("## runs ($($tonight.Count))", '')
    $md += & (Join-Path $PSScriptRoot 'lan\latency.ps1') @tonight
}
$md | Set-Content -Path $report -Encoding utf8
Write-Host "nightly: $check -> $report"
exit $code
