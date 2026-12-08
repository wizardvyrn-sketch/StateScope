# Deletes old records from a runs/ folder (nightly.ps1 -KeepDays calls it before each night): what is judged by the
# date in its name, never by file times, and only names the runner, eval.ps1 and nightly.ps1 make --
#   run folders           yyyyMMdd-HHmmss
#   eval tables           eval-[explore-]yyyyMMdd-HHmmss.md
#   nightly outputs       nightly-yyyyMMdd-HHmmss.md / .log / -procs.csv
# Anything else (agent logs, server.jsonl, sample.db, folders with other names) stays.
# Usage: powershell -ExecutionPolicy Bypass -File sample\lan\prune-runs.ps1 -Runs <runs folder> [-KeepDays 14] [-WhatIf]
# Prints one line: what was removed (or, with -WhatIf, what would be).
param([Parameter(Mandatory = $true)][string]$Runs, [int]$KeepDays = 14, [switch]$WhatIf)

$ErrorActionPreference = 'Stop'
if ($KeepDays -lt 1) { throw "KeepDays must be 1 or more (nightly.ps1 -KeepDays 0 skips the cleanup)" }
$cutoff = (Get-Date).Date.AddDays(-$KeepDays)
$dirRx = '^(\d{8})-\d{6}$'
$fileRx = '^(?:eval-(?:explore-)?(\d{8})-\d{6}\.md|nightly-(\d{8})-\d{6}(?:\.md|\.log|-procs\.csv))$'

$old = @()
foreach ($item in Get-ChildItem -LiteralPath $Runs -Force) {
    $m = [regex]::Match($item.Name, $(if ($item.PSIsContainer) { $dirRx } else { $fileRx }))
    if (-not $m.Success) { continue }
    $day = if ($m.Groups[1].Success) { $m.Groups[1].Value } else { $m.Groups[2].Value }
    $date = [datetime]::MinValue
    if ([datetime]::TryParseExact($day, 'yyyyMMdd', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$date) -and $date -lt $cutoff) { $old += $item }
}
$bytes = 0; $failed = 0
foreach ($o in $old) {
    $bytes += $(if ($o.PSIsContainer) { [double](Get-ChildItem -LiteralPath $o.FullName -Recurse -File -Force | Measure-Object Length -Sum).Sum } else { $o.Length })
    if ($WhatIf) { continue }
    try { Remove-Item -LiteralPath $o.FullName -Recurse -Force -ErrorAction Stop } catch { $failed++ }
}
$dirs = @($old | Where-Object { $_.PSIsContainer }).Count
"$(if ($WhatIf) { 'would remove' } else { 'removed' }) $dirs run folder(s) and $($old.Count - $dirs) file(s) dated before $($cutoff.ToString('yyyy-MM-dd')) ($([Math]::Round($bytes / 1MB, 1)) MB, keeping $KeepDays days)" + $(if ($failed) { ", $failed could not be removed" } else { '' })
