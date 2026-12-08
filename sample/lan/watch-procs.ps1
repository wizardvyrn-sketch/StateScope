# Resource use of the StateScope and sample processes on this machine, for long runs (S3, 90-minute trial):
# memory, handles and threads per group, so growth over hours (leaks, processes left behind) shows up.
# Groups: agent (StateScope.Agent), playwright (the agent's Playwright driver node.exe), browser (msedge / chrome
# started by Playwright, told apart by "playwright" in the command line), host (statescope.exe), sample (Sample.*),
# and the machine's available memory. Reads only; never touches the processes.
# Usage (one of):
#   watch-procs.ps1 -Out <csv> [-IntervalSeconds 60] [-Minutes 100] [-StopFile <path>]   sample until the time is up or the stop file exists
#   watch-procs.ps1 -Once                                                               one sample, as objects
#   watch-procs.ps1 -Summary <csv>                                                      Markdown table: first / max / last per group
# On the VM: start it just before the trial with -Minutes long enough to cover it; copy the CSV back and use -Summary.
[CmdletBinding(DefaultParameterSetName = 'Watch')]
param(
    [Parameter(ParameterSetName = 'Watch', Mandatory = $true)][string]$Out,
    [Parameter(ParameterSetName = 'Watch')][int]$IntervalSeconds = 60,
    [Parameter(ParameterSetName = 'Watch')][int]$Minutes = 0,
    [Parameter(ParameterSetName = 'Watch')][string]$StopFile = '',
    [Parameter(ParameterSetName = 'Once', Mandatory = $true)][switch]$Once,
    [Parameter(ParameterSetName = 'Summary', Mandatory = $true)][string]$Summary
)

$ErrorActionPreference = 'Stop'
$inv = [Globalization.CultureInfo]::InvariantCulture
$groups = @('agent', 'playwright', 'browser', 'host', 'sample')

function GroupOf($p) {
    $n = $p.Name
    if ($n -eq 'StateScope.Agent.exe') { return 'agent' }
    if ($n -eq 'statescope.exe') { return 'host' }
    if ($n -like 'Sample.*') { return 'sample' }
    if ($n -eq 'node.exe' -and "$($p.ExecutablePath)" -like '*\.playwright\*') { return 'playwright' }
    if (($n -eq 'msedge.exe' -or $n -eq 'chrome.exe') -and "$($p.CommandLine)" -like '*playwright*') { return 'browser' }
    $null
}

function Sample {
    $time = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss', $inv)
    $acc = @{}
    foreach ($g in $groups) { $acc[$g] = [pscustomobject]@{ Time = $time; Group = $g; Count = 0; WorkingSetMB = 0.0; PrivateMB = 0.0; Handles = 0; Threads = 0 } }
    foreach ($p in Get-CimInstance Win32_Process -Property Name, ExecutablePath, CommandLine, WorkingSetSize, PrivatePageCount, HandleCount, ThreadCount) {
        $g = GroupOf $p
        if (-not $g) { continue }
        $a = $acc[$g]
        $a.Count++; $a.WorkingSetMB += $p.WorkingSetSize / 1MB; $a.PrivateMB += $p.PrivatePageCount / 1MB
        $a.Handles += $p.HandleCount; $a.Threads += $p.ThreadCount
    }
    $os = Get-CimInstance Win32_OperatingSystem -Property FreePhysicalMemory
    $rows = @($groups | ForEach-Object { $acc[$_] })
    $rows += [pscustomobject]@{ Time = $time; Group = 'machine-free'; Count = 1; WorkingSetMB = $os.FreePhysicalMemory / 1KB; PrivateMB = 0.0; Handles = 0; Threads = 0 }
    foreach ($r in $rows) { $r.WorkingSetMB = [Math]::Round($r.WorkingSetMB, 1); $r.PrivateMB = [Math]::Round($r.PrivateMB, 1) }
    $rows
}

if ($Once) { Sample; return }

if ($Summary) {
    $data = @(Import-Csv $Summary)
    $md = @("| group | samples | count max | MB first | MB max | MB last | private MB first | private MB last | handles first | handles max | handles last | threads last |",
             '|---|---|---|---|---|---|---|---|---|---|---|---|')
    foreach ($g in ($data | ForEach-Object Group | Select-Object -Unique)) {
        $rs = @($data | Where-Object Group -eq $g)
        # ($md, not $out: $Out is the [string] parameter and PowerShell names ignore case)
        # first / last among the samples where the group was running (a sample app runs only during a scenario)
        $on = @($rs | Where-Object { [int]$_.Count -gt 0 })
        if ($on.Count -eq 0) { $md += "| $g | $($rs.Count) | 0 | - | - | - | - | - | - | - | - | - |"; continue }
        $f = $on[0]; $l = $on[$on.Count - 1]
        $ws = $on | ForEach-Object { [double]::Parse($_.WorkingSetMB, $inv) } | Measure-Object -Maximum
        $h = $on | ForEach-Object { [int]$_.Handles } | Measure-Object -Maximum
        $c = $rs | ForEach-Object { [int]$_.Count } | Measure-Object -Maximum
        $md += "| $g | $($rs.Count) | $($c.Maximum) | $($f.WorkingSetMB) | $($ws.Maximum) | $($l.WorkingSetMB) | $($f.PrivateMB) | $($l.PrivateMB) | $($f.Handles) | $($h.Maximum) | $($l.Handles) | $($l.Threads) |"
    }
    $md
    return
}

$started = Get-Date
$first = -not (Test-Path $Out)
Write-Host "watch-procs: every $IntervalSeconds s -> $Out$(if ($Minutes) { " for $Minutes min" })$(if ($StopFile) { " until $StopFile exists" })"
while ($true) {
    $rows = Sample
    $csv = $rows | ConvertTo-Csv -NoTypeInformation
    # header once; Add-Content keeps the file readable while the trial runs
    Add-Content -Path $Out -Value $(if ($first) { $csv } else { $csv | Select-Object -Skip 1 }) -Encoding utf8
    $first = $false
    if ($StopFile -and (Test-Path $StopFile)) { break }
    if ($Minutes -gt 0 -and ((Get-Date) - $started).TotalMinutes -ge $Minutes) { break }
    # wake every second so the stop file ends the watch promptly
    $next = (Get-Date).AddSeconds($IntervalSeconds)
    while ((Get-Date) -lt $next) {
        if ($StopFile -and (Test-Path $StopFile)) { break }
        Start-Sleep -Seconds 1
    }
}
Write-Host "watch-procs: done"
