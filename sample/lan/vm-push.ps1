# Puts the current distribution package where the VM can take it (S3; README.md in this folder, D4). Run it ON THE PC,
# from the repository folder:
#   powershell -ExecutionPolicy Bypass -File sample\lan\vm-push.ps1 [-Build] [-Share <folder>] [-ShareName ss] [-Vm <name>]
# It copies deploy\out\StateScope-<version>-win-x64 (built by deploy\build.ps1 -NoZip; -Build builds it first, and so
# does a missing package) to <share>\update, where <share> is the PC folder of the VirtualBox shared folder <ShareName>
# (found with VBoxManage on the running VM unless -Share is given). The VM then runs, from that copy:
#   powershell -ExecutionPolicy Bypass -File \\VBOXSVR\<ShareName>\update\sample\lan\vm-update.ps1
# The token is not copied (the VM keeps its own). Nothing on the VM is changed by this script.
[CmdletBinding()]
# -NoScan (1.58E): build the package without the personal / environment data scan (deploy\build.ps1 -NoScan). Only for
#   this VM (the package is not handed out); gate-lan.ps1 scans the package itself and reports it as its own step.
param([string]$Share, [string]$ShareName = 'ss', [string]$Vm, [switch]$Build, [switch]$NoScan)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$version = (Select-String -Path (Join-Path $repo 'src\StateScope.Core\AppInfo.cs') -Pattern 'Version = "([^"]+)"').Matches[0].Groups[1].Value
$pkg = Join-Path $repo "deploy\out\StateScope-$version-win-x64"

if ($Build -or -not (Test-Path (Join-Path $pkg 'BUILD-INFO.txt'))) {
    Write-Host "== build the package $version (stop the agent and any run first)"
    $buildArgs = @('-NoZip') + $(if ($NoScan) { @('-NoScan') } else { @() })
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'deploy\build.ps1') @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "deploy\build.ps1 failed (exit $LASTEXITCODE)" }
}
$built = (Get-Item (Join-Path $pkg 'bin\agent\StateScope.Agent.dll')).LastWriteTime
$newer = Get-ChildItem -Path (Join-Path $repo 'src'), (Join-Path $repo 'sample') -Recurse -File -Include *.cs, *.csproj, *.xaml, *.ps1 |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.LastWriteTime -gt $built } | Select-Object -First 1
if ($newer) { Write-Warning "the package was built $built, before a change to $($newer.FullName.Substring($repo.Length + 1)): use -Build to rebuild it" }

if (-not $Share) {
    $vbm = Get-Command VBoxManage -ErrorAction SilentlyContinue
    $vbm = if ($vbm) { $vbm.Source } else { Join-Path $env:ProgramFiles 'Oracle\VirtualBox\VBoxManage.exe' }
    if (-not (Test-Path $vbm)) { throw 'VBoxManage not found: give the PC folder of the shared folder with -Share' }
    if (-not $Vm) {
        $running = @(& $vbm list runningvms | ForEach-Object { if ($_ -match '^"(.+)" \{') { $Matches[1] } })
        if ($running.Count -ne 1) { throw "found $($running.Count) running VMs ($($running -join ', ')): name one with -Vm, or give -Share" }
        $Vm = $running[0]
    }
    $info = @(& $vbm showvminfo $Vm --machinereadable)
    if ($LASTEXITCODE -ne 0) { throw "VBoxManage showvminfo '$Vm' failed" }
    # SharedFolderName(Machine|Transient)MappingN="ss" goes with SharedFolderPath(Machine|Transient)MappingN="<folder>"
    $key = $info | Where-Object { $_ -match "^SharedFolderName(\w+Mapping\d+)=`"$([regex]::Escape($ShareName))`"$" } | Select-Object -First 1
    if (-not $key) { throw "the VM '$Vm' has no shared folder named '$ShareName': add one in VirtualBox, or give -Share" }
    $suffix = ([regex]::Match($key, '^SharedFolderName(\w+Mapping\d+)=')).Groups[1].Value
    $line = $info | Where-Object { $_.StartsWith("SharedFolderPath$suffix=") } | Select-Object -First 1
    $Share = $line.Substring($line.IndexOf('=') + 1).Trim('"').Replace('\\', '\')
    Write-Host "shared folder '$ShareName' of VM '$Vm' is $Share on this PC"
}
if (-not (Test-Path $Share)) { throw "shared folder not found: $Share" }

$dest = Join-Path $Share 'update'
Write-Host "== copy StateScope $version to $dest"
& robocopy $pkg $dest /MIR /R:2 /W:2 /NFL /NDL /NJH /NP | Out-Host
if ($LASTEXITCODE -ge 8) { throw "robocopy failed (exit $LASTEXITCODE)" }
$copied = Get-Content (Join-Path $dest 'BUILD-INFO.txt') -TotalCount 1
Write-Host "copied: $copied"

$left = Get-ChildItem -Path $Share -Recurse -File -Filter *.token -ErrorAction SilentlyContinue
foreach ($t in $left) { Write-Warning "a token is left in the shared folder: $($t.FullName) (delete it once the VM has its copy in C:\StateScope\secrets)" }
Write-Host ''
Write-Host 'next, on the VM (a normal PowerShell; no administrator rights needed):'
Write-Host "  powershell -ExecutionPolicy Bypass -File \\VBOXSVR\$ShareName\update\sample\lan\vm-update.ps1"
