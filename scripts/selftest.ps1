# StateScope self-test: the tester build (the last commit, built into .selftest/tester/) drives the
# development build (this working tree) through the definitions in selftest/statescope.
# See selftest/README.md.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File scripts/selftest.ps1 [-Refresh] [-Scenario nav,lang] [-NoBuild]
#     -Refresh   rebuild the tester from the current HEAD commit (do this after committing a version)
#     -NoBuild   do not build the development build first
# Exit code: the tester host's exit code (0 = all scenarios passed, 3 = not all passed, 1 = definition error).
param(
    [switch]$Refresh,
    [string]$Scenario = "",
    [switch]$NoBuild
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root ".selftest"
$tester = Join-Path $work "tester"
$defs = Join-Path $root "selftest/statescope"
$testerHost = Join-Path $tester "host/statescope.exe"
$testerAgent = Join-Path $tester "agent/StateScope.Agent.exe"
$devHost = Join-Path $root "src/StateScope.Host/bin/Debug/net10.0/statescope.exe"

function Write-Step($text) { Write-Host "== $text" }

# 1) tester build (the previous version = the last commit)
if ($Refresh -or -not (Test-Path $testerHost) -or -not (Test-Path $testerAgent)) {
    $commit = (git -C $root rev-parse --short HEAD).Trim()
    Write-Step "building the tester from commit $commit"
    $src = Join-Path $work "src"
    if (Test-Path $src) { Remove-Item -Recurse -Force $src }
    if (Test-Path $tester) { Remove-Item -Recurse -Force $tester }
    New-Item -ItemType Directory -Force $src | Out-Null
    $archive = Join-Path $work "head.zip"
    git -C $root archive --format=zip -o $archive HEAD
    Expand-Archive -Path $archive -DestinationPath $src
    Remove-Item $archive
    dotnet build (Join-Path $src "src/StateScope.Host") -c Release -o (Join-Path $tester "host") -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "tester host build failed" }
    # 1.51A: エージェントが 2 つの TFM を持つ版からは -f が要る(それより前の版の csproj は 1 つなので、無くても同じ)
    $agentFw = if ((Get-Content (Join-Path $src "src/StateScope.Agent/StateScope.Agent.csproj") -Raw) -match '<TargetFrameworks>') { @('-f', 'net10.0-windows') } else { @() }
    dotnet build (Join-Path $src "src/StateScope.Agent") -c Release -o (Join-Path $tester "agent") -v q -nologo @agentFw
    if ($LASTEXITCODE -ne 0) { throw "tester agent build failed" }
    Set-Content -Path (Join-Path $tester "COMMIT.txt") -Value $commit -Encoding ascii
}
$testerCommit = (Get-Content (Join-Path $tester "COMMIT.txt") -Raw).Trim()
$testerVersion = (& $testerHost help 2>&1 | Select-Object -First 1)
Write-Step "tester: $testerVersion (commit $testerCommit)"

# 2) development build (fails while the agent under test or the desktop app is still running)
if (-not $NoBuild) {
    Write-Step "building the development build"
    dotnet build (Join-Path $root "StateScope.slnx") -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "development build failed (stop running agents / desktop apps first)" }
}

# 3) tokens: the tester's own, and the sample's (the agent under test and the desktop app use it)
$testerToken = Join-Path $defs "secrets/agent.token"
if (-not (Test-Path $testerToken)) { & $testerHost token new $testerToken | Out-Null }
$sampleToken = Join-Path $root "sample/statescope/secrets/agent.token"
if (-not (Test-Path $sampleToken)) { & $devHost token new $sampleToken | Out-Null }

# 4) tester agent on its own port, then the tester host runs the self-test
New-Item -ItemType Directory -Force (Join-Path $defs "runs") | Out-Null
$agentLog = Join-Path $defs "runs/tester-agent.log"
$agentArgs = @("--port", "7710", "--token-file", "`"$testerToken`"", "--no-tray", "--log", "`"$agentLog`"")
$agent = Start-Process -FilePath $testerAgent -ArgumentList $agentArgs -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Seconds 2
    if ($agent.HasExited) { throw "tester agent exited (port 7710 in use?)" }
    $runArgs = @("run", $defs)
    if ($Scenario) { $runArgs += @("--scenario", $Scenario) }
    Write-Step "running the self-test"
    & $testerHost @runArgs
    $code = $LASTEXITCODE
}
finally {
    if (-not $agent.HasExited) { Stop-Process -Id $agent.Id -Force }
}
Write-Step "self-test exit code $code (tester $testerCommit)"
exit $code
