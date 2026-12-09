# Delay and clock figures of one or more runs (S-4 on a LAN, S3 rehearsal), read from their events.jsonl:
#   clock   per agent: round trip (rttMs) and clock offset (skewMs) the host measured at connect (not corrected, 2.4-4)
#   delay   per terminal: rt - t of every state symbol (host receive time minus the agent's time stamp), in ms;
#           "adjusted" subtracts the agent's measured clock offset, so it is the transport + host delay
#   action  per terminal and operation (1.41A, N-1): ms = host sends act -> answer; find / call = the agent's
#           breakdown (find the element and see it enabled / the call itself); read = the terminal's last read;
#           rest = ms - find - call (transport and waiting inside the agent). Runs before 1.41A have no timings.
#           reused = how many of them used an element the agent already held (1.42A, N-2; find is then one UIA call)
#           (sync) rows = actions of a parallel step with sync: true (1.43A, N-3): ms covers prepare on every terminal,
#           the 100 ms lead and the call; late / late max = how long after the agreed time T the agent began the call
#   evidence images per run (count, smallest file): a locked or blank screen gives small, uniform images
# Usage: powershell -File sample\lan\latency.ps1 <run dir> [<run dir> ...]   (prints Markdown)
param([Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)][string[]]$RunDirs)

$ErrorActionPreference = 'Stop'
$symbolRx = [regex]'^\{"ev":"symbol","rt":"([^"]+)".*?"symbol":\{"kind":"\w+","t":"([^"]+)","term":"([^"]+)"'
$clockRx = [regex]'^\{"ev":"clock","rt":"[^"]+","data":\{"agent":"([^"]+)","rttMs":([-0-9.E]+),"skewMs":([-0-9.E]+)\}'
$inv = [Globalization.CultureInfo]::InvariantCulture
$actionRx = [regex]'^\{"ev":"action",.*?"term":"([^"]+)","op":"([^"]+)","ok":true,"data":\{"key":"([^"]*)"'
$partRx = @{ ms = [regex]'[{,]"ms":(\d+)'; find = [regex]'"findMs":(\d+)'; call = [regex]'"callMs":(\d+)'; read = [regex]'"readMs":(\d+)'; late = [regex]'"lateMs":(\d+)' }

function Pct([double[]]$sorted, [double]$p) {
    if ($sorted.Count -eq 0) { return [double]::NaN }
    $sorted[[Math]::Min($sorted.Count - 1, [int][Math]::Floor($p * ($sorted.Count - 1) + 0.5))]
}
function F([double]$v) { if ([double]::IsNaN($v)) { '-' } else { $v.ToString('0.0', $inv) } }

# terminal -> agent, from the definitions the run kept (defs/system.yaml)
function AgentsOf([string]$runDir) {
    $map = @{}
    $sys = Join-Path $runDir 'defs\system.yaml'
    if (-not (Test-Path $sys)) { return $map }
    $term = $null; $inTerms = $false
    foreach ($l in [IO.File]::ReadAllLines($sys)) {
        if ($l -match '^terminals:') { $inTerms = $true; continue }
        if ($inTerms -and $l -match '^\S') { $inTerms = $false }
        if (-not $inTerms) { continue }
        if ($l -match '^  ([A-Za-z0-9_-]+):\s*$') { $term = $Matches[1] }
        elseif ($term -and $l -match '^    agent:\s*([A-Za-z0-9_-]+)') { $map[$term] = $Matches[1] }
    }
    $map
}

$delays = @{}   # terminal -> list of raw ms
$adjusted = @{} # terminal -> list of ms minus the agent's skew
$clocks = @{}   # agent -> list of (rtt, skew)
$evidence = @()
$actions = @{}  # "terminal | op key" -> list of @{ ms; find; call; read } (NaN when missing)
foreach ($dir in $RunDirs) {
    $events = Join-Path $dir 'events.jsonl'
    if (-not (Test-Path $events)) { Write-Warning "no events.jsonl in $dir"; continue }
    $agentOf = AgentsOf $dir
    $skewOf = @{}
    foreach ($line in [IO.File]::ReadLines($events)) {
        $m = $clockRx.Match($line)
        if ($m.Success) {
            $rtt = [double]::Parse($m.Groups[2].Value, $inv); $skew = [double]::Parse($m.Groups[3].Value, $inv)
            if (-not $clocks.ContainsKey($m.Groups[1].Value)) { $clocks[$m.Groups[1].Value] = New-Object System.Collections.Generic.List[object] }
            $clocks[$m.Groups[1].Value].Add(@($rtt, $skew)); $skewOf[$m.Groups[1].Value] = $skew
            continue
        }
        $m = $actionRx.Match($line)
        if ($m.Success) {
            $p = @{}
            foreach ($k in $partRx.Keys) { $x = $partRx[$k].Match($line); $p[$k] = $(if ($x.Success) { [double]$x.Groups[1].Value } else { [double]::NaN }) }
            $p['reused'] = $line.Contains('"reused":true')  # 1.42A (N-2): the agent used an element it already held
            if ([double]::IsNaN($p.ms)) { continue }
            $name = "$($m.Groups[1].Value) | $($m.Groups[2].Value) $($m.Groups[3].Value)".TrimEnd()
            if ($line.Contains('"sync":true')) { $name += ' (sync)' }  # 1.43A (N-3)
            if (-not $actions.ContainsKey($name)) { $actions[$name] = New-Object System.Collections.Generic.List[object] }
            $actions[$name].Add($p)
            continue
        }
        $m = $symbolRx.Match($line)
        if (-not $m.Success) { continue }
        $ms = ([DateTimeOffset]::Parse($m.Groups[1].Value, $inv) - [DateTimeOffset]::Parse($m.Groups[2].Value, $inv)).TotalMilliseconds
        $t = $m.Groups[3].Value
        if (-not $delays.ContainsKey($t)) { $delays[$t] = New-Object System.Collections.Generic.List[double]; $adjusted[$t] = New-Object System.Collections.Generic.List[double] }
        $delays[$t].Add($ms)
        $a = $agentOf[$t]
        # the symbol's t is the agent's clock; the agent's clock is skew ms ahead of the host's
        $adjusted[$t].Add($(if ($a -and $skewOf.ContainsKey($a)) { $ms + $skewOf[$a] } else { [double]::NaN }))
    }
    $img = @(Get-ChildItem -Path (Join-Path $dir 'evidence') -Recurse -Include '*.png', '*.jpg' -ErrorAction SilentlyContinue)
    $evidence += [pscustomobject]@{ Run = (Split-Path $dir -Leaf); Count = $img.Count; Smallest = $(if ($img.Count) { ($img | Measure-Object Length -Minimum).Minimum } else { 0 }) }
}

$out = @('### clock (per agent, at each connect)', '', '| agent | connects | rtt ms max | skew ms min | skew ms max |', '|---|---|---|---|---|')
foreach ($a in ($clocks.Keys | Sort-Object)) {
    $r = @($clocks[$a] | ForEach-Object { $_[0] }); $s = @($clocks[$a] | ForEach-Object { $_[1] })
    $out += "| $a | $($clocks[$a].Count) | $(F ($r | Measure-Object -Maximum).Maximum) | $(F ($s | Measure-Object -Minimum).Minimum) | $(F ($s | Measure-Object -Maximum).Maximum) |"
}
$out += @('', '### delay of state symbols (rt - t, ms)', '', '| terminal | symbols | median | p95 | max | adjusted median | adjusted p95 | adjusted max |', '|---|---|---|---|---|---|---|---|')
foreach ($t in ($delays.Keys | Sort-Object)) {
    $d = [double[]]($delays[$t] | Sort-Object)
    $j = [double[]]($adjusted[$t] | Where-Object { -not [double]::IsNaN($_) } | Sort-Object)
    $jmax = if ($j.Count) { $j[$j.Count - 1] } else { [double]::NaN }
    $out += "| $t | $($d.Count) | $(F (Pct $d 0.5)) | $(F (Pct $d 0.95)) | $(F $d[$d.Count - 1]) | $(F (Pct $j 0.5)) | $(F (Pct $j 0.95)) | $(F $jmax) |"
}
$out += @('', '### action time (ms, median unless noted)', '')
if ($actions.Count -eq 0) { $out += '(no action timings: the runs were made before 1.41A)' }
else {
    $out += @('| terminal | action | count | reused | ms | ms p95 | ms max | find | call | read | rest | late | late max |', '|---|---|---|---|---|---|---|---|---|---|---|---|---|')
    function Med($list, [string]$k) { Pct ([double[]]($list | ForEach-Object { $_[$k] } | Where-Object { -not [double]::IsNaN($_) } | Sort-Object)) 0.5 }
    foreach ($a in ($actions.Keys | Sort-Object)) {
        $l = $actions[$a]
        $ms = [double[]]($l | ForEach-Object { $_.ms } | Sort-Object)
        # rest: what the agent's own breakdown does not explain (find is missing on web terminals)
        $rest = @($l | Where-Object { -not [double]::IsNaN($_.call) } | ForEach-Object { $_.ms - $_.call - $(if ([double]::IsNaN($_.find)) { 0 } else { $_.find }) })
        $restMed = Pct ([double[]]($rest | Sort-Object)) 0.5
        $t, $op = $a -split ' \| ', 2
        if ($op.EndsWith('(sync)')) { $restMed = [double]::NaN }  # ms includes the other terminals' prepare and the lead
        $late = [double[]]($l | ForEach-Object { $_.late } | Where-Object { -not [double]::IsNaN($_) } | Sort-Object)
        $out += "| $t | $op | $($l.Count) | $(@($l | Where-Object { $_.reused }).Count) | $(F (Pct $ms 0.5)) | $(F (Pct $ms 0.95)) | $(F $ms[$ms.Count - 1]) | $(F (Med $l 'find')) | $(F (Med $l 'call')) | $(F (Med $l 'read')) | $(F $restMed) | $(F (Pct $late 0.5)) | $(F $(if ($late.Count) { $late[$late.Count - 1] } else { [double]::NaN })) |"
    }
}
$out += @('', '### evidence images', '', '| run | images | smallest bytes |', '|---|---|---|')
foreach ($e in $evidence) { $out += "| $($e.Run) | $($e.Count) | $($e.Smallest) |" }
$out
