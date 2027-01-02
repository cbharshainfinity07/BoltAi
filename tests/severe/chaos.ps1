# Everything that can go wrong around Bolt, on purpose: its voice is killed, its files are broken or locked, no internet, a full disk, no memory,
# another screen, another clock. After each, Bolt must still be there and answer.
param([Parameter(Mandatory)][string]$Setup, [string]$Out)
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title 'Breaking things on purpose'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class W {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DEVMODE { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string n; public short v, d, s, x; public int f, px, py, o, fo; public short c, du, y, t, col; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string fn; public short lp; public int bpp, w, h, fl, fr, a, b, e, g, i, j, k, l; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(ref DEVMODE m, int f); [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string d, int i, ref DEVMODE m);
  public static int Size(int w, int h) { var m = new DEVMODE(); m.s = (short)Marshal.SizeOf<DEVMODE>(); EnumDisplaySettings(null, -1, ref m); m.w = w; m.h = h; m.f = 0x180000; return ChangeDisplaySettings(ref m, 0); }
  delegate bool P(IntPtr h, IntPtr l); [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l); [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int p); [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, IntPtr l, int f, int t, out IntPtr r);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r); public struct R { public int l, t, r, b; }
  static List<IntPtr> Of(int pid) { var a = new List<IntPtr>(); EnumWindows((h, l) => { GetWindowThreadProcessId(h, out int p); if (p == pid) a.Add(h); return true; }, IntPtr.Zero); return a; }
  public static string AskToEnd(int pid) { int no = 0, late = 0, n = 0; foreach (var h in Of(pid)) { n++; if (SendMessageTimeout(h, 0x11, IntPtr.Zero, IntPtr.Zero, 2, 5000, out var r) == IntPtr.Zero) late++; else if (r == IntPtr.Zero) no++; } return n + " windows, " + no + " said no, " + late + " didn't answer"; }
  public static string Seen(int pid) { var s = ""; foreach (var h in Of(pid)) if (IsWindowVisible(h) && GetWindowRect(h, out var r) && r.r > r.l) s += r.l + "," + r.t + "," + r.r + "," + r.b + " "; return s.Trim(); }
}
'@
function Fine($what, $note = '') { $r = Say 'what time is it'; Check $what ((Alive) -and $r.End -match 'done') "$note $($r.End -replace '.*Voice: ', '') in $($r.Ms) ms" }
function Again($what) { $s = StartBolt; Fine $what "ready after $($s.Secs) s;" }
try {
    Check 'Installs' ((Install) -eq 0); Settings; $s = StartBolt; Check 'Starts and listens' ($null -ne $s.Ready) "$($s.Secs) s"; Fine 'Answers'

    foreach ($n in 1..3) { $at = (Log).Length; Get-Process python -ErrorAction SilentlyContinue | Where-Object Path -eq $py | Stop-Process -Force -ErrorAction SilentlyContinue; $r = WaitLog 'Voice: agent ready.*' 90 $at; Check "Its voice comes back after it was killed ($n)" ($null -ne $r) "$r" }
    Fine 'Answers after that'
    1..5 | ForEach-Object { Start-Process "$app\Bolt.exe" }; Start-Sleep 6; Check 'Started five more times there is still one Bolt' (@(Get-Process Bolt).Count -eq 1) "$(@(Get-Process Bolt).Count)"
    1..30 | ForEach-Object { [IO.File]::WriteAllText("$data\voice-test.tmp", "volume $_"); Move-Item "$data\voice-test.tmp" "$data\voice-test.txt" -Force; Start-Sleep -Milliseconds 120 }; Start-Sleep 15; Fine 'Thirty requests within four seconds'

    # settings and data that are damaged, as after a power cut
    $kinds = [ordered]@{ 'empty' = ''; 'cut in half' = '{"TimerMinutes": 7, "Voi'; 'null' = 'null'; 'a list' = '[]'; 'the wrong kind of values' = '{"TimerMinutes": "abc", "Voice": 3}'; 'nulls inside' = '{"PinnedApps": null, "MutedApps": null, "VoiceHotkey": null, "AiModel": null, "PhoneRelay": null, "ReplyVoice": null, "MessageSoundFile": null}'
        'senseless values' = '{"TimerMinutes": -5, "VoiceHotkey": "Banana+Ctrl", "PhoneControl": true, "PhoneRelay": "not an address", "ReplyVoice": "natural:nobody", "MessageSoundFile": "Z:\\no\\such.mp3"}'; 'zeros' = [string]::new([char]0, 4096) }
    foreach ($k in $kinds.Keys) { StopBolt; Settings $kinds[$k]; Again "Settings file: $k" }
    StopBolt; Settings; $s = StartBolt; $null = Say 'make a note buy a charger'; $null = Say 'remember my city is Hyderabad'; Start-Sleep 2; StopBolt
    $files = Get-ChildItem $data -File | Where-Object Name -notmatch '^(settings\.json|voice-tests\.on)$'; Write-Host "its files: $($files.Name -join ', ')"
    foreach ($kind in 'empty', 'garbage', 'cut in half') {
        foreach ($f in $files) { $b = [IO.File]::ReadAllBytes($f.FullName); [IO.File]::WriteAllBytes($f.FullName, $(switch ($kind) { 'empty' { , [byte[]]::new(0) } 'garbage' { , [byte[]](1..500 | ForEach-Object { Get-Random -Maximum 256 }) } default { , [byte[]]$b[0..[int]($b.Length / 2)] } })) }
        Again "Every data file $kind"; $r = Say 'make a note still works'; Check "and it can write a note again ($kind)" ($r.End -match 'done') "$($r.End -replace '.*Voice: ', '')"; StopBolt
    }
    # killed again and again while it writes: no note may be lost
    Remove-Item "$data\notes.json" -ErrorAction SilentlyContinue; Settings; $null = StartBolt; $null = Say 'make a note the first one'
    foreach ($n in 1..6) { [IO.File]::WriteAllText("$data\voice-test.tmp", "make a note number $n"); Move-Item "$data\voice-test.tmp" "$data\voice-test.txt" -Force; Start-Sleep -Milliseconds (200 + 250 * $n); StopBolt; $null = StartBolt }
    $notes = Get-Content "$data\notes.json" -Raw -ErrorAction SilentlyContinue; $ok = try { $null = $notes | ConvertFrom-Json; $true } catch { $false }; Check 'Killed six times while writing: the notes are whole' ($ok -and $notes -match 'first one') "$($notes.Length) letters"
    $lock = [IO.File]::Open("$data\notes.json", 'Open', 'ReadWrite', 'None'); $r = Say 'make a note while locked'; $lock.Dispose(); Fine 'Another program holds the notes file' "said: $($r.End -replace '.*Voice: ', '');"

    # no internet
    foreach ($p in "$app\Bolt.exe", $py) { $null = New-NetFirewallRule -DisplayName "severe $p" -Direction Outbound -Program $p -Action Block }
    $r = Say "what's the weather in Delhi" 60; Check 'Without internet it says so, and soon' ($r.End -match 'failed' -and $r.Ms -lt 30000) "$($r.End -replace '.*Voice: ', ''), $($r.Ms) ms"; Fine 'and everything else goes on'
    Get-NetFirewallRule -DisplayName 'severe*' | Remove-NetFirewallRule; $r = Say "what's the weather in Delhi" 60; Check 'With internet again the weather is back' ($r.End -match 'done') "$($r.End -replace '.*Voice: ', '')"

    # the screen, the desktop, the clock
    foreach ($x in @(800, 600), @(1024, 768), @(1280, 720), @(1920, 1080), @(2560, 1440), @(1366, 768)) {
        $c = [W]::Size($x[0], $x[1]); Start-Sleep 4; if ($c -ne 0) { Write-Host "no $($x -join 'x') on this PC ($c)"; continue }
        $null = Say 'what time is it'; $w = [W]::Seen((Get-Process Bolt).Id); Picture "screen-$($x -join 'x')"
        $off = @($w.Split(' ') | Where-Object { $_ } | Where-Object { $q = $_.Split(','); [int]$q[0] -ge $x[0] -or [int]$q[2] -le 0 -or [int]$q[1] -ge $x[1] -or [int]$q[3] -le 0 })
        Check "A $($x -join ' by ') screen" ((Alive) -and $w -and -not $off) $w
    }
    Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 8; Fine 'After the Windows desktop (Explorer) crashed'
    tzutil /s 'India Standard Time'; Start-Sleep 2; $r = Say 'what time is it'; $now = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTime]::UtcNow, 'India Standard Time')
    Check 'In another time zone it tells the right time, without a restart' ($r.End -match ($now.ToString('h:mm')) -or $r.End -match ($now.AddMinutes(-1).ToString('h:mm'))) "$($r.End -replace '.*Voice: ', ''), it is $($now.ToString('h:mm tt'))"
    $null = Say 'set a timer for 5 minutes'; $was = Get-Date; Set-Date $was.AddHours(3) | Out-Null; Start-Sleep 5; Fine 'The clock jumps three hours ahead with a timer on'      # not further: the switch for tests ends after 12 hours
    $r = Say 'how much time is left'; Check 'and the timer goes on as if nothing had happened' ($r.Log -match '4:\d\d|4 min|four min') "$($r.End -replace '.*Voice: ', '')"; Set-Date (Get-Date).AddHours(-3) | Out-Null; Start-Sleep 3; Fine 'and back again'; $null = Say 'cancel the timer'

    # a full disk, and hardly any memory
    $free = (Get-PSDrive C).Free; $big = [IO.File]::Create('C:\full.bin'); try { $big.SetLength($free - 3MB) } catch { Write-Host "full disk: $_" }; $big.Dispose(); $r = Say 'make a note on a full disk'; $left = [int]((Get-PSDrive C).Free / 1MB); Fine 'With a full disk' "$left MB free, the note: $($r.End -replace '.*Voice: ', '');"; Remove-Item C:\full.bin -Force
    $eat = Start-Process pwsh '-NoProfile', '-c', '$a = [Collections.Generic.List[byte[]]]::new(); while ((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory -gt 400000) { $b = [byte[]]::new(200MB); [Random]::new().NextBytes($b); $a.Add($b) }; Start-Sleep 90' -PassThru
    Start-Sleep 45; $mb = [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1KB); Fine 'With hardly any memory left' "$mb MB free;"; Stop-Process $eat -Force; Start-Sleep 5; Fine 'and when there is some again'

    $e = [W]::AskToEnd((Get-Process Bolt).Id); Check "It doesn't hold up signing out of Windows" ($e -match ' 0 said no, 0 didn') $e
    $t = Troubles | Where-Object { $_ -notmatch 'full disk' }; Check 'Nothing went wrong inside' ($t.Count -eq 0) "$($t.Count): $(($t | Select-Object -First 4) -join ' // ')"
} catch { Check 'The test itself got to its end' $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Remove-Item C:\full.bin -Force -ErrorAction SilentlyContinue; Finish }
