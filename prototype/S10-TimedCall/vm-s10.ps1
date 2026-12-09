# S-10 spike, the VM side (throwaway). Run on the VM from the shared folder, in an ADMINISTRATOR PowerShell:
#   powershell -ExecutionPolicy Bypass -File \\VBOXSVR\ss\s10\vm-s10.ps1 -Pc <PC address>
# 1. copies timedcall.exe to %TEMP%\statescope-s10 and measures this machine's wait precision (no network),
#    writing the result next to this script (vm-local.txt);
# 2. adds a temporary firewall rule (TCP 7710, only from -Pc, only this exe) and waits up to -Minutes for the PC
#    to connect once (the PC runs "timedcall probe <VM> 7710"); then removes the rule again.
# Without administrator rights only step 1 runs. Nothing else on the VM is changed.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Pc,
    [int]$Port = 7710,
    [int]$Minutes = 15
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$work = Join-Path $env:TEMP 'statescope-s10'
New-Item -ItemType Directory -Force $work | Out-Null
Copy-Item (Join-Path $here 'timedcall.*') $work -Exclude '*.ps1', '*.txt' -Force
$exe = Join-Path $work 'timedcall.exe'

Write-Host '1/2 local wait precision (about 1 minute)'
$local = & $exe local 50 300
$local | Set-Content -Encoding ascii (Join-Path $here 'vm-local.txt')
$local | Write-Host

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { Write-Warning 'not an administrator: step 2 (two machines) skipped'; return }

$rule = 'StateScope S-10 spike'
Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -RemoteAddress $Pc -Program $exe -Profile Any | Out-Null
try {
    Write-Host "2/2 waiting up to $Minutes minutes for the PC ($Pc) on port $Port ..."
    $p = Start-Process $exe -ArgumentList 'serve', $Port, '--allow', $Pc, '--once' -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $here 'vm-serve.txt')
    if (-not $p.WaitForExit($Minutes * 60 * 1000)) { $p.Kill(); Write-Warning 'the PC did not connect in time' }
    Get-Content (Join-Path $here 'vm-serve.txt') | Write-Host
}
finally {
    Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    Write-Host "firewall rule '$rule' removed"
}
