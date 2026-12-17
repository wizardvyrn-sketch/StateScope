# Builds the StateScope distribution package (spec 02 section 2.6.1):
#   deploy/out/StateScope-<version>-win-x64/       the unpacked package
#   deploy/out/StateScope-<version>-win-x64.zip    the archive to hand out
#   deploy/out/StateScope-<version>-win-x64.zip.sha256
# Release, framework-dependent (win-x64). Stop the agent and any running statescope first (files get locked).
# Usage: powershell -ExecutionPolicy Bypass -File deploy/build.ps1 [-NoZip] [-NoScan]
param([switch]$NoZip, [switch]$NoScan)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = (Select-String -Path (Join-Path $root 'src/StateScope.Core/AppInfo.cs') -Pattern 'Version = "([^"]+)"').Matches[0].Groups[1].Value
$name = "StateScope-$version-win-x64"
$outDir = Join-Path $PSScriptRoot 'out'
$pkg = Join-Path $outDir $name
$zip = "$pkg.zip"

function Step($text) { Write-Host "== $text" }

function Invoke-Dotnet([string[]]$arguments) {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($arguments -join ' ') failed (exit $LASTEXITCODE)" }
}

function Publish([string]$project, [string]$dest, [string]$framework = '') {
    # 1.51A: エージェントは net10.0-windows と net10.0 の 2 つを持つので、Windows の配布物は -f net10.0-windows を渡す
    $fw = if ($framework) { @('-f', $framework) } else { @() }
    Invoke-Dotnet (@('publish', (Join-Path $root $project), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '-o', $dest, '--nologo', '-v', 'q') + $fw)
}

function Copy-Into([string]$from, [string]$to) {
    New-Item -ItemType Directory -Force (Split-Path $to -Parent) | Out-Null
    Copy-Item -Path $from -Destination $to -Recurse -Force
}

Step "StateScope $version -> $pkg"
if (Test-Path $pkg) { Remove-Item -Recurse -Force $pkg }
foreach ($f in @($zip, "$zip.sha256")) { if (Test-Path $f) { Remove-Item -Force $f } }
New-Item -ItemType Directory -Force $pkg | Out-Null

Step 'publish host, agent, desktop'
Publish 'src/StateScope.Host/StateScope.Host.csproj' (Join-Path $pkg 'bin/host')
Publish 'src/StateScope.Agent/StateScope.Agent.csproj' (Join-Path $pkg 'bin/agent') 'net10.0-windows'
Publish 'src/StateScope.Desktop/StateScope.Desktop.csproj' (Join-Path $pkg 'bin/desktop')

Step 'probes'
Invoke-Dotnet @('build', (Join-Path $root 'src/StateScope.Probe/StateScope.Probe.csproj'), '-c', 'Release', '-o', (Join-Path $pkg 'probes/csharp'), '--nologo', '-v', 'q')
Copy-Into (Join-Path $root 'probes/node/statescope-probe.js') (Join-Path $pkg 'probes/node/statescope-probe.js')
Copy-Into (Join-Path $root 'probes/python/statescope_probe.py') (Join-Path $pkg 'probes/python/statescope_probe.py')

Step 'sample system'
Publish 'sample/Server/Sample.Server.csproj' (Join-Path $pkg 'sample/apps/Server')
Publish 'sample/Reception/Sample.Reception.csproj' (Join-Path $pkg 'sample/apps/Reception')
Publish 'sample/Display/Sample.Display.csproj' (Join-Path $pkg 'sample/apps/Display')
Publish 'sample/Cropper/Sample.Cropper.csproj' (Join-Path $pkg 'sample/apps/Cropper')
$defsSrc = Join-Path $root 'sample/statescope'
$defsDst = Join-Path $pkg 'sample/statescope'
foreach ($item in @('system.yaml', 'screens', 'model', 'scenarios', 'checks')) { Copy-Into (Join-Path $defsSrc $item) (Join-Path $defsDst $item) }
# the package keeps the sample executables under sample/apps/ (the repository uses each project's bin/Debug)
$sys = Join-Path $defsDst 'system.yaml'
$text = [IO.File]::ReadAllText($sys)
$text = $text.Replace('../Server/bin/Debug/net10.0/', '../apps/Server/').Replace('../Reception/bin/Debug/net10.0-windows/', '../apps/Reception/').Replace('../Display/bin/Debug/net10.0-windows/', '../apps/Display/').Replace('../Cropper/bin/Debug/net10.0-windows/', '../apps/Cropper/')
if ($text -match 'bin/Debug') { throw 'sample/statescope/system.yaml still points to a bin/Debug folder' }
[IO.File]::WriteAllText($sys, $text, (New-Object Text.UTF8Encoding($false)))
# two-machine sample (S3): the VM runs vm-setup.ps1 from the package; make-defs.ps1 also works on a package layout
foreach ($f in @('README.md', 'make-defs.ps1', 'vm-setup.ps1', 'vm-update.ps1', 'vm-push.ps1', 'latency.ps1', 'watch-procs.ps1', 'prune-runs.ps1')) { Copy-Into (Join-Path $root "sample/lan/$f") (Join-Path $pkg "sample/lan/$f") }

Step 'documents and package files'
Copy-Item -Path (Join-Path $PSScriptRoot 'package/*') -Destination $pkg -Recurse -Force
foreach ($f in @('LICENSE', 'THIRD-PARTY-NOTICES.md', 'SECURITY.md')) { Copy-Into (Join-Path $root $f) (Join-Path $pkg $f) }
foreach ($f in @('index.html', 'ja.html', 'en.html', 'manual.css', 'img')) { Copy-Into (Join-Path $root "docs/guide/$f") (Join-Path $pkg "docs/guide/$f") }
Copy-Into (Join-Path $root 'docs/ai/setup-guide.md') (Join-Path $pkg 'docs/ai/setup-guide.md')
Copy-Into (Join-Path $root 'docs/ai/setup-guide.md') (Join-Path $pkg 'ai/statescope-setup/setup-guide.md')
# full texts of the licenses that THIRD-PARTY-NOTICES.md names by SPDX expression (docs/publishing.md section 3)
$apache = Get-Content (Join-Path $pkg 'bin/agent/.playwright/package/LICENSE')
$end = [Array]::IndexOf($apache, ($apache | Where-Object { $_ -match 'END OF TERMS AND CONDITIONS' } | Select-Object -First 1))
if ($end -lt 0) { throw 'cannot find the Apache-2.0 terms in the Playwright LICENSE' }
Set-Content -Path (Join-Path $pkg 'licenses/Apache-2.0.txt') -Value $apache[0..$end] -Encoding ASCII
Set-Content -Path (Join-Path $pkg 'BUILD-INFO.txt') -Value @("StateScope $version (win-x64, framework-dependent)", "built $(Get-Date -Format 'yyyy-MM-dd')") -Encoding ASCII

Step 'check the packaged sample definitions'
& (Join-Path $pkg 'bin/host/statescope.exe') validate $defsDst
if ($LASTEXITCODE -ne 0) { throw 'the packaged sample definitions do not validate' }
# validate must not leave anything behind in the package
foreach ($d in @('runs', 'secrets')) { if (Test-Path (Join-Path $defsDst $d)) { Remove-Item -Recurse -Force (Join-Path $defsDst $d) } }

if (-not $NoZip) {
    Step 'zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($pkg, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    $hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
    Set-Content -Path "$zip.sha256" -Value "$hash  $name.zip" -Encoding ASCII
    Write-Host ("{0}  {1:N1} MB  sha256 {2}" -f $zip, ((Get-Item $zip).Length / 1MB), $hash)
}

if (-not $NoScan) {
    Step 'scan for personal and environment data'
    $target = if ($NoZip) { $pkg } else { $zip }
    $python = Get-Command python -ErrorAction SilentlyContinue
    if ($null -eq $python) { Write-Warning 'python not found: the package was NOT scanned (run deploy/scan.py before handing it out)'; exit 2 }
    & python -X utf8 (Join-Path $PSScriptRoot 'scan.py') $target
    if ($LASTEXITCODE -ne 0) { throw "scan found personal or environment data in $target (see above); do not hand it out" }
}
Step 'done'
