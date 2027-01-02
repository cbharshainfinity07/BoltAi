# How much of a PC Bolt takes, and how fast it is: with all processors, and with only two, like a small laptop.
param([Parameter(Mandatory)][string]$Setup, [string]$Out)
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title 'Speed and load'
. "$PSScriptRoot\sounds.ps1"
function Few($on) { Get-Process Bolt, python -ErrorAction SilentlyContinue | Where-Object { $_.Path -in "$app\Bolt.exe", $py } | ForEach-Object { $_.ProcessorAffinity = if ($on) { 3 } else { [int64]([math]::Pow(2, [Environment]::ProcessorCount) - 1) } } }
$say = 'what time is it', "what's 15% of 2400", 'volume 40', 'flip a coin', 'make a note speed test', 'convert 10 kilos to pounds', 'mute', 'unmute', 'how do you spell necessary', 'what day is it in 10 days'
try {
    Check 'Installs' ((Install) -eq 0) ('{0:n0} MB on disk' -f ((Get-ChildItem $app -Recurse -File -Force | Measure-Object Length -Sum).Sum / 1MB)); Settings
    Noise "$Out\fan.wav" 60; Noise "$Out\music.wav" 60 -Music; Speak "$Out\talk.wav" ('Well, I told them about the report and the boat, and they said the airport is an hour away. ' * 10); Speak "$Out\call.wav" 'Hey Bolt, what time is it?'
    $s = StartBolt; Check 'First start' ($s.Ready -and $s.Secs -lt 60) "$($s.Secs) s until it hears ""Hey Bolt"""; StopBolt; $s = StartBolt; Check 'Second start' ($s.Ready -and $s.Secs -lt 40) "$($s.Secs) s"; Start-Sleep 30
    foreach ($few in $false, $true) {
        Few $few; $w = if ($few) { 'two processors: ' } else { "$([Environment]::ProcessorCount) processors: " }
        $at = (Log).Length; Play "$Out\call.wav"; $ok = WaitLog 'Voice: wake word' 15 $at; $null = WaitLog $ends 30 $at; Check "${w}wakes and answers by voice" ($null -ne $ok) ([regex]::Matches((Get-Content "$data\logs\voice-agent.log" -Raw), 'wake check.*in (\d+) ms') | Select-Object -Last 1)
        Start-Sleep 5; $c = Cores 40; Check "${w}load in a silent room" ($c -lt .35) "$c of one processor"
        foreach ($x in @('fan', .6), @('music', .6), @('talk', 1.6)) { Play "$Out\$($x[0]).wav"; Start-Sleep 4; $c = Cores ([Math]::Min(45, [int](Seconds "$Out\$($x[0]).wav") - 8)); Check "${w}load with $($x[0]) in the room" ($c -lt $x[1]) "$c of one processor"; Start-Sleep 20 }
        $before = (Get-Content "$data\logs\voice-agent.log").Count; $ms = foreach ($q in $say * 2) { (Say $q).Ms }; $o = $ms | Sort-Object; $new = (Get-Content "$data\logs\voice-agent.log" | Select-Object -Skip $before) -join "`n"
        $starts = @([regex]::Matches($new, 'speaks after (\d+) ms') | ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object); $windows = [regex]::Matches($new, 'a Windows voice speaks instead').Count
        Check "${w}until Bolt starts to speak" ($windows -or ($starts.Count -gt 3 -and $starts[[int]($starts.Count * .9)] -lt 4000)) $(if ($starts.Count) { "middle $($starts[[int]($starts.Count / 2)]) ms, slowest tenth $($starts[[int]($starts.Count * .9)]) ms; $windows times a Windows voice instead" } else { "the natural voice is too slow here, so a Windows voice speaks" })
        Check "${w}typed requests, until the answer has been spoken to its end" ($o[[int]($o.Count * .9)] -lt 13000) "middle $($o[[int]($o.Count / 2)]) ms, slowest tenth $($o[[int]($o.Count * .9)]) ms"
    }
    $u = Use; Check 'Memory' ($u.MB -lt 1800) "$($u.MB) MB together, $($u.Shell) MB of it Bolt.exe; $($u.Handles) handles, $($u.Threads) threads"
    $p = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object OwningProcess -in (Get-Process Bolt, python -ErrorAction SilentlyContinue | Where-Object { $_.Path -in "$app\Bolt.exe", $py }).Id); Check 'Nothing on this PC can be reached from outside through Bolt' ($p.Count -eq 0) "$($p | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" })"
    $t = Troubles; Check 'Nothing went wrong inside' ($t.Count -eq 0) "$($t.Count): $(($t | Select-Object -First 4) -join ' // ')"
} catch { Check 'The test itself got to its end' $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Finish }
