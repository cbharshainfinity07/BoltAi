# Hours of use without a break: requests, calls by voice, talk that isn't for Bolt, noise. Does it stay up, and does it grow?
param([Parameter(Mandatory)][string]$Setup, [string]$Out, [int]$Minutes = 300)
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title "$Minutes minutes without a break"
. "$PSScriptRoot\sounds.ps1"
$say = 'what time is it', 'volume 40', "what's 15% of 2400", 'make a note number {n}', 'set a timer for 30 minutes', 'how much time is left', 'cancel the timer', 'flip a coin', 'how do you spell necessary', 'mute', 'unmute', 'convert 10 kilos to pounds', 'show my notes', 'what day is it in 10 days', 'open notepad', 'close notepad', 'how many seconds are in an hour', 'open downloads', 'who are you', 'is my laptop charging'
$talk = 'I told Bob to open the downloads folder and play some music before we leave.', 'A word about the report: he bought a boat and a bowl yesterday.', 'The airport is about an hour away, let me know when you get there. Okay folks, that is it for today.', 'Hey Bob, could you hold this for a minute? They voted for the other one.'
$csv = [System.Collections.Generic.List[object]]::new()
try {
    Check 'Installs' ((Install) -eq 0); Settings; $s = StartBolt; Check 'Starts and listens' ($null -ne $s.Ready) "$($s.Secs) s"; $pid0 = (Get-Process Bolt).Id
    $i = 0; foreach ($t in $talk) { Speak "$Out\talk$i.wav" $t $i; $i++ }; foreach ($v in 0, 1) { Speak "$Out\call$v.wav" 'Hey Bolt, what time is it?' $v }; Noise "$Out\noise0.wav" 20; Noise "$Out\noise1.wav" 20 -Music
    $start = Get-Date; $n = $bad = $calls = $woke = $false_ = $talked = 0; $wrong = @(); $ms = @()
    while (((Get-Date) - $start).TotalMinutes -lt $Minutes) {
        foreach ($q in 1..3) { $text = $say[$n % $say.Count].Replace('{n}', "$n"); $r = Say $text; $n++; $ms += $r.Ms; if (-not ($r.End -match 'done')) { $bad++; $wrong += "$text -> $($r.End -replace '.*Voice: ', '')" } }
        $k = [int]($n / 3)
        if ($k % 2 -eq 0) { $at = (Log).Length; Play "$Out\call$($k / 2 % 2).wav"; $calls++; if (WaitLog 'Voice: wake word' 9 $at) { $woke++; $null = WaitLog $ends 25 $at } }
        else { $f = if ($k % 4 -eq 1) { "talk$(($k - 1) / 4 % 4)" } else { "noise$(($k - 3) / 4 % 2)" }; $at = (Log).Length; Play "$Out\$f.wav"; $talked++; Start-Sleep ([int](Seconds "$Out\$f.wav") + 3); if ((Log).Substring($at) -match 'Voice: wake word') { $false_++; Write-Host "woke at $f" ; $null = WaitLog $ends 20 $at } }
        $u = Use; $csv.Add([pscustomobject]@{ Minute = [math]::Round(((Get-Date) - $start).TotalMinutes, 1); MB = $u.MB; Shell = $u.Shell; Handles = $u.Handles; Threads = $u.Threads; Cpu = [int]$u.Cpu }); if ($k % 10 -eq 0) { Write-Host ($csv[-1]) }
        if (-not (Alive)) { break }
    }
    $csv | Export-Csv "$Out\use.csv" -NoTypeInformation; $mid = { param($a, $p) ($a | ForEach-Object $p | Sort-Object)[[int](@($a).Count / 2)] }
    $early = @($csv | Where-Object { $_.Minute -gt $Minutes * .1 -and $_.Minute -lt $Minutes * .25 }); $late = @($csv | Where-Object Minute -gt ($Minutes * .88))
    Check 'Still the same Bolt, and it answers' ((Alive) -and (Get-Process Bolt).Id -eq $pid0) "after $($csv[-1].Minute) minutes and $n requests"
    Check 'Its voice never stopped' (-not ((Log) -match 'agent exited')) "$([regex]::Matches((Log), 'agent exited').Count) times"
    Check 'Requests carried out' ($bad -eq 0) "$($n - $bad) of $n; $(($wrong | Group-Object | Sort-Object Count -Descending | Select-Object -First 5 | ForEach-Object { "$($_.Count)x $($_.Name)" }) -join ' // ')"
    Check 'Woke when called by voice' ($woke -ge $calls * .95) "$woke of $calls"; Check 'Not woken by talk, a fan or music' ($false_ -eq 0) "$false_ of $talked"
    foreach ($w in @('MB', 'memory of both, MB', 1.12, 40), @('Shell', 'memory of Bolt.exe, MB', 1.2, 40), @('Handles', 'handles', 1.15, 150), @('Threads', 'threads', 1.2, 15)) { $a = & $mid $early { $_.($w[0]) }; $b = & $mid $late { $_.($w[0]) }; Check "Doesn't grow: $($w[1])" ($b -le $a * $w[2] + $w[3]) "$a early, $b at the end" }
    $o = $ms | Sort-Object; $h = [int]($ms.Count / 5); Check 'Not slower at the end' ((($ms[-$h..-1] | Measure-Object -Average).Average) -lt 1.25 * (($ms[0..$h] | Measure-Object -Average).Average) + 200) "middle $($o[[int]($o.Count / 2)]) ms, slowest twentieth $($o[[int]($o.Count * .95)]) ms (with the spoken answer)"
    $t = Troubles; Check 'Nothing went wrong inside' ($t.Count -eq 0) "$($t.Count): $(($t | Select-Object -First 4) -join ' // ')"
} catch { Check 'The test itself got to its end' $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Finish }
