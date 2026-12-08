# Prepares the second machine (the VM) of the two-machine sample (S3; README.md in this folder). Run it ON THE VM,
# from the unpacked StateScope package (this file is <package>\sample\lan\vm-setup.ps1), in an administrator
# PowerShell (the firewall rule needs it; without admin rights the rule is printed for you to add instead):
#   powershell -ExecutionPolicy Bypass -File sample\lan\vm-setup.ps1 -Pc 192.168.56.1
# It checks the package, the token and the .NET runtimes, allows the PC (only) to reach the agent through the
# firewall, and puts "StateScope agent.cmd" in this user's Startup folder so that the agent starts at logon:
#   StateScope.Agent.exe --listen 0.0.0.0 --allow <Pc> --token-file <package>\secrets\agent.token --keep-awake
# Use -Start to start the agent now as well. Nothing else on the VM is changed (no auto-logon, power or lock settings).
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Pc, [int]$Port = 7700, [switch]$Start)

$ErrorActionPreference = 'Stop'
if ($Pc -notmatch '^[0-9.]+$') { throw "-Pc must be the PC's IPv4 address as this VM sees it, not '$Pc'" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$agentExe = Join-Path $root 'bin\agent\StateScope.Agent.exe'
$token = Join-Path $root 'secrets\agent.token'
$problems = @()
foreach ($f in @($agentExe, (Join-Path $root 'sample\apps\Display\Sample.Display.exe'), (Join-Path $root 'sample\apps\Reception\Sample.Reception.exe'))) {
    if (-not (Test-Path $f)) { $problems += "missing: $f (unpack the whole package here)" }
}
if (-not (Test-Path $token)) { $problems += "missing: $token (copy sample\statescope\secrets\agent.token from the PC to this path)" }
# without any runtime there is no 'dotnet' command at all: report it as a missing runtime, not as a script error
$runtimes = @()
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $runtimes = @(& dotnet --list-runtimes 2>$null) }
foreach ($rt in @('Microsoft.AspNetCore.App 10.', 'Microsoft.WindowsDesktop.App 10.')) {
    if (-not ($runtimes | Where-Object { $_.StartsWith($rt) })) { $problems += "runtime not installed: $($rt.TrimEnd('.')) (install the .NET 10 Desktop Runtime and ASP.NET Core Runtime)" }
}
if ($problems.Count -gt 0) { $problems | ForEach-Object { Write-Host "  $_" }; throw 'fix the items above, then run this script again' }
Write-Host "package $root, token and runtimes: ok"

# firewall: only the PC may connect, only to the agent
$ruleName = 'StateScope agent'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$rule = "New-NetFirewallRule -DisplayName '$ruleName' -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -RemoteAddress $Pc -Program '$agentExe' -Profile Any"
if ($isAdmin) {
    Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    Invoke-Expression $rule | Out-Null
    Write-Host "firewall: inbound TCP $Port from $Pc to the agent allowed (rule '$ruleName')"
} else {
    Write-Warning "not an administrator: add the firewall rule yourself in an administrator PowerShell:`n  $rule"
}

# start at logon (an interactive desktop session is needed for UI Automation, so not a service)
$log = Join-Path $root 'agent.log'
$cmd = Join-Path ([Environment]::GetFolderPath('Startup')) 'StateScope agent.cmd'
$line = "start `"`" `"$agentExe`" --listen 0.0.0.0 --port $Port --allow $Pc --token-file `"$token`" --keep-awake --log `"$log`""
Set-Content -Path $cmd -Value @('@echo off', 'rem written by sample\lan\vm-setup.ps1 (StateScope S3 rehearsal)', $line) -Encoding ASCII
Write-Host "startup: $cmd"
if ($Start) {
    if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) { Write-Warning "port $Port is already in use (agent already running?): not started" }
    else { & cmd.exe /c $cmd; Write-Host "agent started (log $log)" }
}
Write-Host 'next: set up automatic sign-in and turn off sleep / screen lock on this VM yourself (README.md, VM step 5)'
