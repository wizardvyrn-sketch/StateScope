# Replaces the StateScope package installed on the VM with a newer one (S3; README.md in this folder, D4). Run it ON
# THE VM, from the NEW package (vm-push.ps1 puts it on the shared folder), in a normal PowerShell:
#   powershell -ExecutionPolicy Bypass -File \\VBOXSVR\ss\update\sample\lan\vm-update.ps1 [-To C:\StateScope] [-NoStart]
# It stops only the processes that run from the installed package (the agent, the sample apps), moves the old bin,
# probes and sample\apps to <To>\previous (one generation, for going back), copies the new package over <To> and
# starts the agent again with the Startup entry that vm-setup.ps1 wrote. secrets\ (the token), agent.log and any other
# files of this machine are kept. The paths do not change, so the firewall rule and the Startup entry stay valid.
# Going back: stop the agent, delete <To>\bin, <To>\probes and <To>\sample\apps, move the folders in <To>\previous back.
[CmdletBinding()]
param([string]$To = 'C:\StateScope', [switch]$NoStart)

$ErrorActionPreference = 'Stop'
# GetFullPath, not Resolve-Path: on \\VBOXSVR\... Resolve-Path returns a provider-qualified path robocopy cannot use
$from = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')).TrimEnd('\')
$to = [IO.Path]::GetFullPath($To).TrimEnd('\')
$fromInfo = Join-Path $from 'BUILD-INFO.txt'
if (-not (Test-Path (Join-Path $from 'bin\agent\StateScope.Agent.exe')) -or -not (Test-Path $fromInfo)) { throw "$from is not an unpacked StateScope package" }
if ($from -ieq $to) { throw "run this script from the new package (e.g. \\VBOXSVR\ss\update\sample\lan\vm-update.ps1), not from $to" }
$newVersion = Get-Content $fromInfo -TotalCount 1
$oldInfo = Join-Path $to 'BUILD-INFO.txt'
$oldVersion = if (Test-Path $oldInfo) { Get-Content $oldInfo -TotalCount 1 } else { '(none)' }
Write-Host "installed: $oldVersion  ($to)"
Write-Host "new:       $newVersion  ($from)"

# stop what runs from the installed package, and nothing else
$procs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$to\", [StringComparison]::OrdinalIgnoreCase) })
foreach ($p in $procs) {
    Write-Host "stop $($p.ProcessName) (pid $($p.Id))"
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    if (-not $p.WaitForExit(15000)) { throw "$($p.ProcessName) (pid $($p.Id)) did not exit: stop it and run this script again" }
}

# keep one previous generation of the program folders
$prev = Join-Path $to 'previous'
$code = @('bin', 'probes', 'sample\apps')
if (Test-Path $prev) { Remove-Item -Recurse -Force $prev }
foreach ($rel in $code) {
    $src = Join-Path $to $rel
    if (Test-Path $src) {
        $dst = Join-Path $prev $rel
        New-Item -ItemType Directory -Force (Split-Path $dst -Parent) | Out-Null
        Move-Item -Path $src -Destination $dst
    }
}
if (Test-Path $oldInfo) { New-Item -ItemType Directory -Force $prev | Out-Null; Copy-Item $oldInfo (Join-Path $prev 'BUILD-INFO.txt') }

# copy the new package (a secrets folder on the share never overwrites the token here)
& robocopy $from $to /E /R:2 /W:2 /XD (Join-Path $from 'secrets') /NFL /NDL /NJH /NP | Out-Host
if ($LASTEXITCODE -ge 8) { throw "robocopy failed (exit $LASTEXITCODE); the old program folders are in $prev" }
Write-Host "copied: $(Get-Content $oldInfo -TotalCount 1)"
if (-not (Test-Path (Join-Path $to 'secrets\agent.token'))) {
    Write-Warning "no token at $to\secrets\agent.token: copy it from the PC and run vm-setup.ps1 (README.md, C)"
    return
}

if ($NoStart) { Write-Host 'not started (-NoStart)'; return }
$cmd = Join-Path ([Environment]::GetFolderPath('Startup')) 'StateScope agent.cmd'
if (-not (Test-Path $cmd)) { Write-Warning "no Startup entry $cmd`: run vm-setup.ps1 -Start in an administrator PowerShell (README.md, C-4)"; return }
$log = Join-Path $to 'agent.log'
$offset = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }
& cmd.exe /c $cmd
# the agent appends "StateScope Agent <version> starting" and then "listening" to its log
$deadline = (Get-Date).AddSeconds(30)
$started = $null; $listening = $false
while ((Get-Date) -lt $deadline -and -not $listening) {
    Start-Sleep -Milliseconds 500
    if (-not (Test-Path $log)) { continue }
    $fs = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite')
    try {
        [void]$fs.Seek($offset, 'Begin')
        $text = (New-Object IO.StreamReader($fs)).ReadToEnd()
    } finally { $fs.Dispose() }
    $m = [regex]::Match($text, 'StateScope Agent (\S+) starting')
    if ($m.Success) { $started = $m.Groups[1].Value }
    $listening = $text -match 'listening'
}
if ($listening) { Write-Host "agent $started started and listening (log $log)" }
else { Write-Warning "the agent did not report 'listening' within 30 s: see $log" }
