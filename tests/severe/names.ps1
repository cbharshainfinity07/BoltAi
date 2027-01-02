# Bolt for people who aren't administrators and whose Windows name isn't plain English: their folders (C:\Users\हर्ष राव\...) hold Bolt's program,
# its speech models and what it remembers. Each gets a real Windows user of their own on this throwaway PC.
param([string]$Setup, [string]$Out = 'out')
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title 'People with other names, without administrator rights'
. "$PSScriptRoot\sounds.ps1"
$Out = (Resolve-Path $Out).Path; $there = 'C:\Users\Public'; Copy-Item $Setup "$there\BoltSetup.exe" -Force; Speak "$Out\call.wav" 'Hey Bolt. What time is it?'
function AsUser($exe, $words = @(), [switch]$Wait) {
    $i = [Diagnostics.ProcessStartInfo]::new($exe); $i.UserName = $script:who; $i.Domain = $env:COMPUTERNAME; $i.Password = $script:pass; $i.LoadUserProfile = $true; $i.UseShellExecute = $false; $i.WorkingDirectory = $there
    foreach ($w in $words) { $i.ArgumentList.Add($w) }
    $p = [Diagnostics.Process]::Start($i); if ($Wait) { $p.WaitForExit(); return $p.ExitCode }
}
function Begin { $at = (Log).Length; $t = Get-Date; AsUser "$app\Bolt.exe"; $r = WaitLog 'Voice: agent ready.*' 180 $at; return @{ Ready = $r; Secs = [math]::Round(((Get-Date) - $t).TotalSeconds, 1) } }
$k = 0
foreach ($who in 'हर्ष राव', 'Jürgen Müßig', '王小明', "O'Neil & Co 100%") {
    $k++; $w = "$who`: "
    try {
        $pass = [Security.SecureString]::new(); foreach ($c in "Aa1!$([guid]::NewGuid().ToString('N'))".ToCharArray()) { $pass.AppendChar($c) }      # known to nobody, gone with this PC
        $user = New-LocalUser -Name $who -Password $pass; Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
        $null = AsUser "$env:SystemRoot\System32\cmd.exe" '/c', 'exit' -Wait
        $home1 = (Get-CimInstance Win32_UserProfile | Where-Object SID -eq $user.SID.Value).LocalPath
        $app = "$home1\AppData\Local\Programs\Bolt"; $data = "$home1\AppData\Local\Bolt"; $py = "$app\agent\python\python.exe"
        $code = AsUser "$there\BoltSetup.exe" '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/ROOMY=0' -Wait
        Check "${w}installs" ($code -eq 0 -and (Test-Path "$app\Bolt.exe")) "$home1, code $code"
        Settings; $s = Begin; Check "${w}starts, and the voice is ready" ($null -ne $s.Ready) "$($s.Secs) s"
        Start-Sleep 5; $at = (Log).Length; Play "$Out\call.wav"; $ok = WaitLog 'Voice: wake word' 20 $at; $e = WaitLog $ends 30 $at; Check "${w}wakes and answers by voice" ($null -ne $ok -and $e -match 'done') $e
        foreach ($q in 'remember my city is Hyderabad', 'note buy milk', 'make a folder called plums in documents', 'what is my city') { Start-Sleep 2; $r = Say $q; Check "$w$q" ($r.End -match 'done') $r.End }
        Check "${w}the folder is in their own Documents" (Test-Path "$home1\Documents\plums")
        StopBolt; $s = Begin; Start-Sleep 3; $r = Say 'what is my city'; Check "${w}still knows it after a restart" ($null -ne $s.Ready -and $r.Log -match 'Hyderabad') $r.End
        $t = Troubles; Check "${w}nothing went wrong inside" ($t.Count -eq 0) "$($t.Count): $(($t | Select-Object -First 3) -join ' // ')"
        Picture "user-$k"
    } catch { Check "${w}the test itself got to its end" $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" }
    StopBolt; Copy-Item "$data\logs" "$Out\logs-$k" -Recurse -Force -ErrorAction SilentlyContinue
}
Finish
