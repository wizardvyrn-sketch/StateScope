# クラウドのセッションで作った版を、手元の開発 PC と VM(2 台構成)で確かめる(1.58A、docs/proposals/verification-env-2026-12-13.md)。
# PC のリポジトリのフォルダから、普通の PowerShell で流す(VM は README.md の A〜C の準備が済んでいること):
#   powershell -ExecutionPolicy Bypass -File sample\lan\gate-lan.ps1 -Vm <VM のアドレス> -Pc <PC のアドレス> [-Branch <ブランチ>] [-SkipVmUpdate] [-WithPc]
#     -Branch        先にそのブランチを取ってきて切り替える(git fetch → checkout → pull --ff-only。手元の変更があれば止まる)
#     -SkipVmUpdate  VM の配布物を替えない(VM が同じ版のとき。違えばホストが警告し、この関門は不合格にする)
#     -WithPc        PC 1 台の関門(scripts/gate-windows.ps1 -Level quick)も流す。1.59A から既定は流さない(利用者の決定: 手元の PC は
#                    ほかの作業に使うので、PC の画面にサンプルのアプリを開く段は要るときだけ)。-SkipPc は前の書き方で、今は何もしない
# すること:
#   1. ビルド(-WithPc なら PC 1 台の quick の関門: ビルド → 単体 → サンプルの全シナリオ、scripts/gate-windows.ps1)
#   2. VM の配布物を新しくする: 配布物を作って共有フォルダに置き(vm-push.ps1 -Build)、VM で流す 1 行をクリップボードに写して待つ
#   3. 2 台構成の定義を作り直す(make-defs.ps1)→ PC のエージェントを起動 → VM のエージェントに届くのを待つ
#   4. 2 台構成のサンプルの全シナリオ(run sample/statescope-lan)。VM のエージェントの版がこの版と違えば不合格
#   5. 報告: runs/gate-lan-<日時>.md(Git の対象外)と、クラウドのセッションに貼る要約をクリップボードに
# 終了コード: 0 = すべて合格、1 = どれかが不合格、2 = 準備の誤り(VM に届かない、手元の変更があるなど)。
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Vm,
    [Parameter(Mandatory = $true)][string]$Pc,
    [string]$Branch = '',
    [switch]$SkipVmUpdate,
    [switch]$WithPc,
    [switch]$SkipPc,   # 1.58 の書き方(今は既定で飛ばすので、何もしない)
    [string]$VmRoot = 'C:\StateScope',
    [int]$VmPort = 7700
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $repo
foreach ($a in @($Vm, $Pc)) { if ($a -notmatch '^[A-Za-z0-9.\-:]+$') { Write-Host "not an address: '$a'"; exit 2 } }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
New-Item -ItemType Directory -Force (Join-Path $repo 'runs') | Out-Null
$report = Join-Path $repo "runs\gate-lan-$stamp.md"
$rows = [System.Collections.Generic.List[string]]::new()
$scanPackage = $null
$failed = $false
$tails = [System.Collections.Generic.List[string]]::new()
# 1.58D: 子のスクリプトを流し、出力をそのまま見せつつ控える。落ちたら最初の誤りの行を返し、最後の 30 行を報告に残す
# (Windows PowerShell 5.1 は標準エラーを 2>&1 で受けると Stop で止まるので、この中だけ Continue)
function Invoke-Child([string]$name, [string]$script, [string[]]$arguments) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $lines = [System.Collections.Generic.List[string]]::new(); $firstError = ''
    try {
        $global:LASTEXITCODE = 0
        & powershell -NoProfile -ExecutionPolicy Bypass -File $script @arguments 2>&1 | ForEach-Object {
            $t = "$_"
            if ($_ -is [System.Management.Automation.ErrorRecord] -and -not $firstError -and $t.Trim()) { $firstError = $t.Trim() }
            $lines.Add($t); Write-Host $t
        }
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    if ($code -ne 0) {
        if (-not $firstError) { $firstError = (@($lines | Where-Object { $_ -match '(?i)error|failed|not found|exception|throw' }) | Select-Object -Last 1) }
        $tail = @($lines | Where-Object { $_.Trim() }) | Select-Object -Last 30
        $script:tails.Add("## $name (last lines of the output, exit $code)`n`n``````text`n$($tail -join "`n")`n``````")
    }
    return [pscustomobject]@{ Code = $code; Error = ("$firstError" -replace '\x1b\[[0-9;]*m', '').Trim() }
}

function Row([string]$step, [bool]$ok, [string]$text) {
    $script:rows.Add("| $step | $(if ($ok) { 'pass' } else { 'FAIL' }) | $($text -replace '\|', '/') |")
    if (-not $ok) { $script:failed = $true }
    Write-Host "== ${step}: $(if ($ok) { 'pass' } else { 'FAIL' }) $text"
}

# 0. 版を取ってくる
if ($Branch) {
    if (git status --porcelain) { Write-Host 'the working tree has local changes: commit or stash them first'; exit 2 }
    git fetch origin $Branch; if ($LASTEXITCODE) { exit 2 }
    git checkout $Branch; if ($LASTEXITCODE) { exit 2 }
    git pull --ff-only origin $Branch; if ($LASTEXITCODE) { exit 2 }
}
$rev = (git rev-parse --short HEAD).Trim()
$version = (Select-String -Path (Join-Path $repo 'src\StateScope.Core\AppInfo.cs') -Pattern 'Version = "([^"]+)"').Matches[0].Groups[1].Value
Write-Host "== gate-lan $version ($rev)"

# 1. PC 1 台(ビルドもここで。動いているこのリポジトリのエージェント・アプリは止まる)
if ($WithPc) {
    $pcReport = Join-Path $repo "runs\gate-windows-$stamp.md"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'scripts\gate-windows.ps1') -Level quick -Report $pcReport
    $pcOk = $LASTEXITCODE -eq 0
    # 1.58B: 落ちた段は要約の 1 行も添える(貼った要約だけで原因の見当が付くように)。報告が無ければそう書く
    $detail = if (Test-Path $pcReport) {
        ((Get-Content $pcReport -Encoding UTF8) | Where-Object { $_ -match '^\| (build|unit|sample|eval|selftest|script) ' } | ForEach-Object {
            $c = $_ -split '\|'
            if ($c[2].Trim() -eq 'pass') { "$($c[1].Trim()) pass" } else { "$($c[1].Trim()) FAIL: $($c[4].Trim())" }
        }) -join '; '
    } else { "gate-windows.ps1 stopped without a report (exit $LASTEXITCODE); see the console" }
    if (-not $pcOk) { $detail += " (details: $pcReport)" }
    Row 'PC quick' $pcOk $detail
}
else {
    dotnet build StateScope.slnx --nologo -v q | Out-Null
    if ($LASTEXITCODE) { Row 'build' $false 'dotnet build failed'; $SkipVmUpdate = $true }
}

# 2. VM の配布物
if (-not $SkipVmUpdate -and -not $failed) {
    # 1.58E: 配布物の検査(個人・環境の情報)はこの VM に渡すだけなら止めない。最後に別の段として流して報告する
    $push = Invoke-Child 'vm-push.ps1' (Join-Path $PSScriptRoot 'vm-push.ps1') @('-Build', '-NoScan')
    $scanPackage = Join-Path $repo "deploy\out\StateScope-$version-win-x64"
    if ($push.Code) { Row 'VM package' $false "vm-push.ps1 failed: $($push.Error)" }
    else {
        $cmd = 'powershell -ExecutionPolicy Bypass -File \\VBOXSVR\ss\update\sample\lan\vm-update.ps1'
        try { Set-Clipboard -Value $cmd } catch { }
        Write-Host ''
        Write-Host "Run this line on the VM (it is on the clipboard), then press Enter here:"
        Write-Host "  $cmd"
        [void](Read-Host)
        Row 'VM package' $true "$version put on the shared folder; updated on the VM by hand"
    }
}

# 3. 2 台構成の定義、PC のエージェント、VM のエージェント
$lanOk = $false
if (-not $failed) {
    $defs = Invoke-Child 'make-defs.ps1' (Join-Path $PSScriptRoot 'make-defs.ps1') @('-Vm', $Vm, '-Pc', $Pc, '-VmRoot', $VmRoot, '-VmPort', "$VmPort")
    if ($defs.Code) { Row 'LAN definitions' $false "make-defs.ps1 failed: $($defs.Error)" }
    else {
        $reach = $false
        for ($i = 0; $i -lt 30 -and -not $reach; $i++) {
            $reach = (Test-NetConnection $Vm -Port $VmPort -WarningAction SilentlyContinue).TcpTestSucceeded
            if (-not $reach) { Start-Sleep -Seconds 2 }
        }
        if (-not $reach) { Row 'VM agent' $false "no answer on ${Vm}:$VmPort (VM off, agent not started, firewall)" }
        else { $lanOk = $true }
    }
}

# 4. 2 台構成のサンプル
if ($lanOk) {
    $agentExe = Join-Path $repo 'src\StateScope.Agent\bin\Debug\net10.0-windows\StateScope.Agent.exe'
    $hostExe = Join-Path $repo 'src\StateScope.Host\bin\Debug\net10.0\statescope.exe'
    $token = Join-Path $repo 'sample\statescope\secrets\agent.token'
    $agent = Start-Process -FilePath $agentExe -ArgumentList @('--token-file', $token, '--no-tray') -PassThru -WindowStyle Minimized
    try {
        Start-Sleep -Seconds 3
        $env:SAMPLE_BUGS = ''
        $ErrorActionPreference = 'Continue'   # 1.58B: Windows PowerShell 5.1 は標準エラーの 1 行で止まるため
        $out = & $hostExe run sample\statescope-lan 2>&1 | ForEach-Object { "$_" } | Out-String
        $ErrorActionPreference = 'Stop'
        Write-Host $out
        $result = ([regex]::Match($out, 'result: \w+')).Value
        $versionWarning = ([regex]::Match($out, 'agent \S+: warning: the agent runs [^\r\n]*')).Value
        # 1.58F: 結果の行は 2 つの形(途中の指摘を出したシナリオは「  名前: 判定」の新しい行)。合格でないものは最初の指摘を添える
        $verdicts = [ordered]@{}; $firstFinding = @{}; $lastBad = $null
        foreach ($l in ($out -split "\r?\n")) {
            $m = [regex]::Match($l, '^  (\S+?)(?: \.\.\.|:) (pass|fail|needsreview|aborted|skipped)\b')
            if ($m.Success) { $verdicts[$m.Groups[1].Value] = $m.Groups[2].Value; $lastBad = if ($m.Groups[2].Value -ne 'pass') { $m.Groups[1].Value } else { $null }; continue }
            $f = [regex]::Match($l, '^      - (\[\S+\] .*)$')
            if ($f.Success -and $lastBad -and -not $firstFinding.ContainsKey($lastBad)) { $firstFinding[$lastBad] = $f.Groups[1].Value.Trim() }
        }
        $scenarios = ($verdicts.Keys | ForEach-Object { "$_ $($verdicts[$_])$(if ($firstFinding.ContainsKey($_)) { " ($($firstFinding[$_]))" })" }) -join ', '
        Row 'LAN sample' ($result -eq 'result: pass' -and -not $versionWarning) "$result; $scenarios$(if ($versionWarning) { "; $versionWarning" })"
    }
    finally { if (-not $agent.HasExited) { $agent.Kill() } }
}

# 4b. 配布物の検査(1.58E): 見つかったものは scan.py が値を伏せて出す(<term>)。合否には数えるが、VM での確認は止めない
if ($scanPackage -and (Test-Path $scanPackage) -and -not (Get-Command python -ErrorAction SilentlyContinue)) {
    Row 'package scan' $false 'python not found: the package was not scanned'
}
elseif ($scanPackage -and (Test-Path $scanPackage)) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $scanOut = @(& python -X utf8 (Join-Path $repo 'deploy\scan.py') $scanPackage 2>&1 | ForEach-Object { "$_" })
    $scanCode = $LASTEXITCODE
    $ErrorActionPreference = $prev
    $scanOut | ForEach-Object { Write-Host $_ }
    $problems = @($scanOut | Where-Object { $_ -match '^  \S.*: (personal term|pdb path|GitHub token|API key|AWS access key|private key)' } | ForEach-Object { $_.Trim() })
    $first = if ($problems.Count) { "$($problems.Count) problem(s), e.g. $($problems[0])" } elseif ($scanCode -eq 0) { 'ok' } else { "exit $scanCode" }
    Row 'package scan' ($scanCode -eq 0) $first
    if ($problems.Count) { $tails.Add("## package scan (problems; values are masked as <term>)`n`n``````text`n$($problems -join "`n")`n``````") }
}

# 5. 報告
$md = @("# LAN gate $version ($rev, $stamp)", '', '| step | result | summary |', '|---|---|---|') + $rows
$md += @('', "PC: $([Environment]::OSVersion.VersionString). VM agent: ${Vm}:$VmPort. Run records stay in runs\ (not in Git).")
if ($tails.Count) { $md += @('') + $tails }
[IO.File]::WriteAllLines($report, $md)
$summary = "Windows LAN gate $version ($rev): $(if ($failed) { 'NOT all passed' } else { 'all passed' })`n" + (($rows | ForEach-Object { $_.Trim('|').Trim() }) -join "`n")
try { Set-Clipboard -Value $summary } catch { }
Write-Host ''
Write-Host $summary
Write-Host "report: $report (the summary is on the clipboard: paste it into the cloud session)"
exit $(if ($failed) { 1 } else { 0 })
