# First run of StateScope on this PC with the bundled sample system:
# creates the shared token (once), starts the agent, runs the sample scenarios, then stops the agent.
# Usage (from the package folder):
#   powershell -ExecutionPolicy Bypass -File tools\run-sample.ps1 [-Scenario register,call] [-Bugs flash-dialog] [-KeepAgent]
# CmdletBinding: an unknown or mistyped argument (e.g. one typed with a full-width space) is an error instead of being
# ignored silently -- without it, '-Bugs' typed wrongly ran the scenarios with no planted bug and they passed.
[CmdletBinding()]
param([string]$Scenario = '', [string]$Bugs = '', [switch]$KeepAgent)

$ErrorActionPreference = 'Stop'
# the planted bugs of the sample (keep in step with Bugs.On("...") in sample/Shared and Server, sample/README.md)
$knownBugs = @('slow-display', 'double-register', 'cancel-no-notify', 'name-exception', 'flash-dialog', 'crash-input',
    'race-number', 'stale-notify', 'recall-no-notify', 'cancel-reuse', 'display-no-reconnect', 'name-check-modal')
$bugList = @($Bugs -split '[,\s]+' | Where-Object { $_ })
$unknown = @($bugList | Where-Object { $knownBugs -notcontains $_ })
if ($unknown.Count -gt 0) { throw "unknown bug name(s): $($unknown -join ', '). Known: $($knownBugs -join ', ')" }
$root = Split-Path $PSScriptRoot -Parent
$cli = Join-Path $root 'bin\host\statescope.exe'
$agentExe = Join-Path $root 'bin\agent\StateScope.Agent.exe'
$defs = Join-Path $root 'sample\statescope'
$token = Join-Path $defs 'secrets\agent.token'
$runs = Join-Path $defs 'runs'
$log = Join-Path $runs 'agent.log'

foreach ($f in @($cli, $agentExe)) { if (-not (Test-Path $f)) { throw "not found: $f (run this script from the unpacked package)" } }
New-Item -ItemType Directory -Force $runs | Out-Null
if (-not (Test-Path $token)) {
    & $cli token new $token
    if ($LASTEXITCODE -ne 0) { throw 'cannot create the token (is the .NET 10 runtime installed?)' }
}
if (Get-NetTCPConnection -LocalPort 7700 -State Listen -ErrorAction SilentlyContinue) {
    throw 'port 7700 is already in use (another StateScope agent?). Stop it first.'
}

if (Test-Path $log) { Remove-Item -Force $log }
$agent = Start-Process -FilePath $agentExe -ArgumentList @('--token-file', "`"$token`"", '--no-tray', '--log', "`"$log`"") -PassThru
$ready = $false
for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
    Start-Sleep -Milliseconds 250
    if ($agent.HasExited) { break }
    if ((Test-Path $log) -and (Select-String -Path $log -Pattern ' listening' -Quiet)) { $ready = $true }
}
if (-not $ready) {
    if (Test-Path $log) { Get-Content $log -Tail 20 }
    if (-not $agent.HasExited) { Stop-Process -Id $agent.Id -Force }
    throw 'the agent did not start (see the log above; is the ASP.NET Core Runtime 10 installed?)'
}
Write-Host "agent started (pid $($agent.Id), log $log)"
if ($bugList.Count -gt 0) { Write-Host "planted bugs ON: $($bugList -join ', ') (the scenarios that meet them should FAIL)" }
else { Write-Host 'planted bugs: none (all scenarios should pass)' }

$code = 1
$oldBugs = $env:SAMPLE_BUGS
try {
    $env:SAMPLE_BUGS = ($bugList -join ',')   # always set: a SAMPLE_BUGS left in this console does not leak into the run
    $cliArgs = @('run', $defs)
    if ($Scenario) { $cliArgs += @('--scenario', $Scenario) }
    & $cli @cliArgs
    $code = $LASTEXITCODE
    if ($bugList.Count -gt 0 -and $code -eq 0) { Write-Warning 'planted bugs were ON but every scenario passed: the bug was not detected (see the manual, troubleshooting)' }
}
finally {
    $env:SAMPLE_BUGS = $oldBugs
    if ($KeepAgent) { Write-Host "the agent keeps running (pid $($agent.Id)); stop it with: Stop-Process -Id $($agent.Id)" }
    elseif (-not $agent.HasExited) { Stop-Process -Id $agent.Id -Force; Write-Host 'agent stopped' }
}
exit $code
