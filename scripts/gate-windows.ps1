# Windows の関門を 1 本で流す(検証環境の検討 2026-12-13、docs/proposals/verification-env-2026-12-13.md)。
# 開発 PC・Windows の VM(GitHub Actions のセルフホストのランナー)のどちらでも、リポジトリのフォルダから流す。
#   powershell -ExecutionPolicy Bypass -File scripts/gate-windows.ps1 [-Level quick|full] [-NoBuild] [-Report <md>]
#     quick: ビルド → 単体テスト → サンプルの全シナリオ(エージェントはこのスクリプトが起動・停止)       約 5 分
#     full:  quick ＋ 自己試験(scripts/selftest.ps1) ＋ eval(sample/eval.ps1、全部の仕込みのバグ)    約 20 分
# 前提: 対話のデスクトップのセッション(UI Automation はサービスのセッション 0 では動かない)、画面のロック・スクリーンセーバーなし。
# 出力: 報告の Markdown(既定 runs/gate-windows-<日時>.md、Git の対象外)。GitHub Actions の中では、段ごとの結果を
#   注記(::notice / ::error)にも書く(クラウドのセッションは check-runs の annotations で読める)。値・画面の中身は書かない。
# 終了コード: 0 = すべての段が合格、1 = どれかが不合格。
param(
    [ValidateSet("quick", "full")][string]$Level = "quick",
    [switch]$NoBuild,
    [string]$Report = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$inActions = [bool]$env:GITHUB_ACTIONS
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
if (-not $Report) { New-Item -ItemType Directory -Force (Join-Path $root "runs") | Out-Null; $Report = Join-Path $root "runs/gate-windows-$stamp.md" }
$rev = (git rev-parse --short HEAD).Trim()
$results = [System.Collections.Generic.List[object]]::new()

function Note([string]$level, [string]$title, [string]$text) {
    Write-Host "== ${title}: $text"
    if ($inActions) { Write-Host "::${level} title=${title}::$($text -replace '[\r\n]+', ' ')" }
}

# 段を流し、合否・時間・最後の要約の行を残す。落ちた段は出力の最後の 40 行を報告に残す
# (1.58B: Windows PowerShell 5.1 は、$ErrorActionPreference = Stop のまま外部のコマンドの標準エラーを 2>&1 で受けると、
#  その 1 行で止まる。段の中だけ Continue にして、合否は終了コードで決める)
$failTails = [System.Collections.Generic.List[string]]::new()
function Step([string]$name, [scriptblock]$body, [string]$summaryPattern = "") {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $ok = $false; $line = ""; $out = ""
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $global:LASTEXITCODE = 0
        $out = & $body 2>&1 | ForEach-Object { "$_" } | Out-String
        $ok = ($LASTEXITCODE -eq 0)
        # 1.58C: 当たらなければ空の文字(null のまま .Trim() を呼んで止まっていた。Windows の dotnet build -v q は要約の行を出さない)
        if ($summaryPattern) { $line = "$(([regex]::Matches($out, $summaryPattern) | Select-Object -Last 1).Value)" }
        if (-not $line -and -not $ok) { $line = "exit code $LASTEXITCODE" }
    }
    catch { $line = $_.Exception.Message; $out += "`n" + $_.Exception.ToString() }
    finally { $ErrorActionPreference = $prev }
    if (-not $ok) {
        Write-Host $out
        $tail = @($out -split "\r?\n" | Where-Object { $_.Trim() }) | Select-Object -Last 40
        $failTails.Add("## $name (last lines of the output)`n`n``````text`n$($tail -join "`n")`n``````")
    }
    $min = [Math]::Round($sw.Elapsed.TotalMinutes, 1)
    $results.Add([pscustomobject]@{ Step = $name; Ok = $ok; Minutes = $min; Line = "$line".Trim() })
    Note ($(if ($ok) { "notice" } else { "error" })) "gate $name" "$(if ($ok) { 'pass' } else { 'FAIL' }) ($min min) $("$line".Trim())"
    return $ok
}

$agentExe = Join-Path $root "src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe"
$hostExe = Join-Path $root "src/StateScope.Host/bin/Debug/net10.0/statescope.exe"
$token = Join-Path $root "sample/statescope/secrets/agent.token"

function Stop-Ours {
    # このリポジトリのビルドのエージェント・サンプルのアプリだけを止める(ほかの StateScope は止めない)
    Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -and $_.ProcessName -ne "powershell" } |
        ForEach-Object { try { $_.Kill() } catch { } }
}

Stop-Ours
$stop = $false   # 1.58B: 引数 $Level には ValidateSet が付いているので、"stop" を入れると例外で止まり報告を書かなかった
try {
if (-not $NoBuild) {
    if (-not (Step "build" { dotnet build StateScope.slnx --nologo -v q } "\d+ Warning\(s\)|\d+ Error\(s\)|error [A-Z]+\d+[^\r\n]*")) { $stop = $true }
}
if (-not $stop) {
    Step "unit" { dotnet test StateScope.slnx --no-build --nologo } "(Passed|Failed)!.*" | Out-Null

    if (-not (Test-Path $token)) { & $hostExe token new $token | Out-Null }
    $agent = Start-Process -FilePath $agentExe -ArgumentList @("--token-file", $token, "--no-tray") -PassThru -WindowStyle Minimized
    try {
        Start-Sleep -Seconds 3
        $env:SAMPLE_BUGS = ""
        Step "sample" { & $hostExe run sample/statescope } "result: \w+" | Out-Null
        if ($Level -eq "full") {
            Step "eval" { powershell -ExecutionPolicy Bypass -File sample/eval.ps1 } "check: .*" | Out-Null
        }
    }
    finally { if (-not $agent.HasExited) { $agent.Kill() }; Stop-Ours }

    if ($Level -eq "full") {
        # 自己試験は自分でテスター版を作り、エージェントを起動する(scripts/selftest.ps1)
        Step "selftest" { powershell -ExecutionPolicy Bypass -File scripts/selftest.ps1 -NoBuild } "result: \w+" | Out-Null
    }
}

}
catch { $results.Add([pscustomobject]@{ Step = "script"; Ok = $false; Minutes = 0; Line = "$($_.Exception.Message) (gate-windows.ps1 line $($_.InvocationInfo.ScriptLineNumber))" }) }

$allOk = $results.Count -gt 0 -and -not ($results | Where-Object { -not $_.Ok })
$md = @("# Windows gate $rev ($Level, $stamp)", "", "| step | result | minutes | summary |", "|---|---|---|---|")
$md += $results | ForEach-Object { "| $($_.Step) | $(if ($_.Ok) { 'pass' } else { 'FAIL' }) | $($_.Minutes) | $($_.Line -replace '\|', '/' -replace '\s*[\r\n]+\s*', ' ') |" }
$md += @("", "machine: $([Environment]::OSVersion.VersionString), .NET $((dotnet --version) -join ' ')")
if ($failTails.Count) { $md += @("") + $failTails }
[IO.File]::WriteAllLines($Report, $md)
if ($inActions -and $env:GITHUB_STEP_SUMMARY) { Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value ($md -join "`n") }
Note ($(if ($allOk) { "notice" } else { "error" })) "gate" "$(if ($allOk) { 'all passed' } else { 'NOT all passed' }) -> $Report"
exit $(if ($allOk) { 0 } else { 1 })
