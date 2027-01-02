# Shared by the severe tests: installs Bolt on one of GitHub's throwaway Windows PCs, starts it, talks to it, watches it, writes the results down.
# They close Bolt, break its files and change Windows settings: never run them on a PC somebody uses.
param([string]$Setup, [string]$Out = 'severe', [string]$Title = 'Severe test')
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for GitHub''s test PCs.' }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path; $repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$app = "$env:LOCALAPPDATA\Programs\Bolt"; $data = "$env:LOCALAPPDATA\Bolt"; $py = "$app\agent\python\python.exe"
$rows = [System.Collections.Generic.List[object]]::new()
function Check($what, [bool]$ok, $note = '') {
    $rows.Add([pscustomobject]@{ What = $what; OK = $ok; Note = "$note" })
    Write-Host ("{0}  {1}  {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $what, $note)
}
function Log { (Get-ChildItem "$data\logs\bolt-*.log" -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object {
    $s = [IO.File]::Open($_.FullName, 'Open', 'Read', 'ReadWrite'); $r = [IO.StreamReader]::new($s); $r.ReadToEnd(); $r.Dispose() }) -join "`n" }
function WaitLog($pattern, $secs, $after = 0) {
    $end = (Get-Date).AddSeconds($secs)
    while ((Get-Date) -lt $end) { $l = Log; if ($l.Length -gt $after -and ($m = [regex]::Match($l.Substring($after), $pattern)).Success) { return $m.Value.Trim() }; Start-Sleep -Milliseconds 300 }
    return $null
}
function Install($file = $Setup, $more = @()) {
    $p = Start-Process $file (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/ROOMY=0', "/LOG=$Out\install.log") + $more) -PassThru; $null = $p.Handle; $p.WaitForExit(); return $p.ExitCode
}
function Settings($json = '{}') { New-Item -ItemType Directory -Force $data | Out-Null; [IO.File]::WriteAllText("$data\settings.json", $json); Set-Content "$data\voice-tests.on" '' }   # the tests are on: shutting down is only pretended
function StopBolt { Get-Process Bolt -ErrorAction SilentlyContinue | Stop-Process -Force; Get-Process python -ErrorAction SilentlyContinue | Where-Object Path -eq $py | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
function StartBolt($secs = 180) { $at = (Log).Length; $t = Get-Date; Start-Process "$app\Bolt.exe"; $r = WaitLog 'Voice: agent ready.*' $secs $at; return @{ Ready = $r; Secs = [math]::Round(((Get-Date) - $t).TotalSeconds, 1) } }
$ends = '\[INF\] Voice: (done|failed|cancelled|declined)\b.*'
# types a request as if it had been spoken; gives back how it ended, in how many ms, and everything Bolt wrote meanwhile
function Say($text, $secs = 40) {
    $at = (Log).Length; $w = [Diagnostics.Stopwatch]::StartNew()
    [IO.File]::WriteAllText("$data\voice-test.tmp", $text, [Text.UTF8Encoding]::new($false)); Move-Item "$data\voice-test.tmp" "$data\voice-test.txt" -Force
    $e = WaitLog $ends $secs $at; $ms = $w.ElapsedMilliseconds
    if ($null -eq $e -and (Log).Substring($at) -match 'Voice: asking|listening for the reply') { [IO.File]::WriteAllText("$data\voice-test.tmp", 'cancel'); Move-Item "$data\voice-test.tmp" "$data\voice-test.txt" -Force; $e = WaitLog $ends 15 $at }
    Start-Sleep -Milliseconds 400; return @{ End = $e; Ms = $ms; Log = (Log).Substring($at) }
}
function Alive { $b = @(Get-Process Bolt -ErrorAction SilentlyContinue | Where-Object Path -eq "$app\Bolt.exe"); return $b.Count -eq 1 -and $b[0].Responding }
# what Bolt and its voice use together: memory in MB (private), handles, threads, processor seconds so far
function Use {
    $p = @(Get-Process Bolt, python -ErrorAction SilentlyContinue | Where-Object { $_.Path -in "$app\Bolt.exe", $py })
    return [pscustomobject]@{ MB = [int](($p | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB); Handles = ($p | Measure-Object HandleCount -Sum).Sum; Threads = ($p | ForEach-Object { $_.Threads.Count } | Measure-Object -Sum).Sum
        Cpu = ($p | Measure-Object CPU -Sum).Sum; Shell = [int](($p | Where-Object Name -eq 'Bolt' | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB) }
}
function Cores($secs) { $a = Use; $t = Get-Date; Start-Sleep $secs; $b = Use; return [math]::Round(($b.Cpu - $a.Cpu) / ((Get-Date) - $t).TotalSeconds, 2) }
function Troubles { @([regex]::Matches((Log), '(?m)^.*(\[ERR\]|\[FTL\]|Unhandled).*$') | ForEach-Object { $_.Value.Trim() }) }
function Picture($name) {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $pic = [Drawing.Bitmap]::new($b.Width, $b.Height)
    [Drawing.Graphics]::FromImage($pic).CopyFromScreen(0, 0, 0, 0, $pic.Size); $pic.Save("$Out\$name.png"); $pic.Dispose()
}
function Finish($extra = @()) {
    Copy-Item "$data\logs" "$Out\logs" -Recurse -Force -ErrorAction SilentlyContinue
    $bad = @($rows | Where-Object { -not $_.OK }).Count
    $md = "## $Title", '', "**$($rows.Count - $bad) of $($rows.Count) checks passed.**", '', '| | Check | Note |', '|---|---|---|'
    $md += $rows | ForEach-Object { "| $(if ($_.OK) { '✅' } else { '❌' }) | $($_.What) | $($_.Note.Replace('|', '/').Replace("`n", ' ')) |" }
    ($md + $extra) -join "`n" | Tee-Object "$Out\results.md" | Add-Content $env:GITHUB_STEP_SUMMARY
    $rows | ConvertTo-Json -Depth 3 | Set-Content "$Out\results.json"
    if ($bad) { exit 1 }
}
