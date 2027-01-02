# "Tell me when ...": making a watch needs the AI, but it fires without it. So here the watches are put straight into Bolt's own file (encrypted the
# way Bolt does it), and then the things happen: programs open and close, files arrive, the clock reaches the time, the PC moves to another country.
param([Parameter(Mandatory)][string]$Setup, [string]$Out)
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title 'Tell me when ...'
Add-Type -AssemblyName System.Security
$now = { (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss') }
function Watching($list) {
    StopBolt; $json = ConvertTo-Json @($list) -Depth 4 -AsArray:($list.Count -eq 1)
    [IO.File]::WriteAllBytes("$data\watches.dat", [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($json), [Text.Encoding]::UTF8.GetBytes('Bolt.Watches.v1'), 'CurrentUser'))
    $null = StartBolt; Start-Sleep 4; $script:at = (Log).Length
}
function Fires($id, $what, $secs, $more = '') { $f = WaitLog "Watch: fired $id .*" $secs $at; $ok = $null -ne $f; if ($ok -and $more) { $m = WaitLog $more 45 $at; $ok = $null -ne $m; $f = "$f; $m" }; Check $what $ok $f }
$desk = [Environment]::GetFolderPath('Desktop'); $docs = [Environment]::GetFolderPath('MyDocuments'); $down = "$env:USERPROFILE\Downloads"; New-Item -ItemType Directory -Force $down | Out-Null
try {
    Check 'Installs' ((Install) -eq 0); Settings
    $t = Get-Date; Watching @(
        @{ Id = 'opens'; Spoken = 'x'; When = 'app_open'; App = 'character map'; Do = 'make a note the map was opened'; Created = & $now },
        @{ Id = 'closes'; Spoken = 'x'; When = 'app_close'; App = 'character map'; Say = 'The map is closed'; Created = & $now },
        @{ Id = 'image'; Spoken = 'x'; When = 'new_file'; Folder = 'desktop'; Kind = 'image'; Repeat = $true; Created = & $now },
        @{ Id = 'pdf'; Spoken = 'x'; When = 'download'; Kind = 'pdf'; FileAction = 'move'; To = 'documents'; Created = & $now },
        @{ Id = 'water'; Spoken = 'x'; When = 'time'; At = $t.AddMinutes(4).ToString('HH:mm'); Say = 'Drink water'; Created = & $now },
        @{ Id = 'every'; Spoken = 'x'; When = 'time'; On = 'every 5 min'; Repeat = $true; Say = 'Stretch'; Created = & $now })
    $r = Say 'what are you watching'; Check 'It knows all six after a start' ($r.End -match '6 things') $r.End
    Start-Process charmap; Fires 'opens' 'A program opens: it does what was asked' 40 'Notes: \d+ saved'
    Start-Sleep 12; Stop-Process -Name charmap -Force; Fires 'closes' 'A program closes' 40 'The map is closed'
    [IO.File]::WriteAllText("$desk\not an image.txt", 'x'); Start-Sleep 8; Check 'Another kind of file: nothing' (-not (WaitLog 'Watch: fired image' 1 $at))
    [IO.File]::WriteAllBytes("$desk\one.png", [byte[]](137, 80, 78, 71, 13, 10, 26, 10)); Fires 'image' 'A new picture on the desktop' 25
    $at = (Log).Length; Start-Sleep 17; [IO.File]::WriteAllBytes("$desk\two.png", [byte[]](137, 80, 78, 71, 13, 10, 26, 10)); Fires 'image' 'and the next one too' 25
    $at = (Log).Length; [IO.File]::WriteAllText("$down\report.pdf.crdownload", 'x' * 5000); Start-Sleep 4; Check 'A download that isn''t finished: nothing' (-not (WaitLog 'Watch: fired pdf' 1 $at)); Rename-Item "$down\report.pdf.crdownload" 'report.pdf'
    Fires 'pdf' 'A download is finished' 30; Start-Sleep 5; Check 'and the file was moved' ((Test-Path "$docs\report.pdf") -and -not (Test-Path "$down\report.pdf"))
    $at = 0; Fires 'water' 'The time has come' 260; $late = ([DateTime](([regex]::Match((Log), '(?m)^(\S+ \S+) .*Watch: fired water')).Groups[1].Value) - $t.Date.AddHours($t.AddMinutes(4).Hour).AddMinutes($t.AddMinutes(4).Minute)).TotalSeconds; Check 'on the minute' ($late -ge -2 -and $late -lt 5) "$([math]::Round($late, 1)) s late"
    Fires 'every' 'Every five minutes' 200
    $r = Say 'stop watching for the image'; $r2 = Say 'what are you watching'; Check 'One of them can be stopped' ($r.End -match 'done' -and $r.Log -match 'Watch: removed image') "$($r.End); $($r2.End)"
    $null = Say 'stop all watches'; $r = Say 'what are you watching'; Check 'and all of them' ($r.End -match 'not watching') $r.End

    # shutting down was agreed to when the watch was made: it still counts down out loud, and "stop" stops it (on test PCs it's only pretended)
    $off = @{ Id = 'off'; Spoken = 'x'; When = 'app_close'; App = 'character map'; Do = 'shut down the pc'; Approved = $true; Created = & $now }
    Start-Process charmap; Start-Sleep 3; Watching @($off); Start-Sleep 16; Stop-Process -Name charmap -Force; $a = WaitLog 'counting down' 40 $at; $b = WaitLog 'going ahead' 60 $at; $c = WaitLog 'Tool shut_down_pc .*only as a test.*' 15 $at; Check 'Shut down when a program closes: it counts down first' ($a -and $b -and $c) $c
    Start-Process charmap; Start-Sleep 3; Watching @($off); Start-Sleep 16; Stop-Process -Name charmap -Force; $a = WaitLog 'counting down' 40 $at; Start-Sleep 3; [IO.File]::WriteAllText("$data\voice-test.tmp", 'stop'); Move-Item "$data\voice-test.tmp" "$data\voice-test.txt" -Force; Start-Sleep 40; Check 'and "stop" stops it' ($a -and (Log).Substring($at) -notmatch 'Tool shut_down_pc') $a

    # the PC lands in another country: a reminder for six in the evening means six there
    $there = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTime]::UtcNow.AddSeconds(150), 'India Standard Time'); Watching @(@{ Id = 'abroad'; Spoken = 'x'; When = 'time'; At = $there.ToString('HH:mm'); On = $there.ToString('yyyy-MM-dd'); Say = 'Call home'; Created = & $now })
    tzutil /s 'India Standard Time'; $z = WaitLog 'Clock or time zone changed.*' 20 $at; Check 'It notices another time zone by itself' ($null -ne $z) $z; Fires 'abroad' 'and a reminder follows the new clock' 170
    $t = Troubles; Check 'Nothing went wrong inside' ($t.Count -eq 0) "$($t.Count): $(($t | Select-Object -First 4) -join ' // ')"
} catch { Check 'The test itself got to its end' $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Finish }
