# Installs BoltSetup.exe the way a friend would, uses Bolt, updates it, removes it. Made for GitHub's throwaway Windows PCs:
# it stops Bolt and changes its settings, so don't run it on a PC where you use Bolt.
param([Parameter(Mandatory)][string]$Setup, [string]$Out = 'installer-test', [switch]$Roomy, [string]$Before)      # Before: an older BoltSetup.exe that is there first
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
function Log { (Get-ChildItem "$data\logs\bolt-*.log" -ErrorAction SilentlyContinue | ForEach-Object {
    $s = [IO.File]::Open($_.FullName, 'Open', 'Read', 'ReadWrite'); $r = [IO.StreamReader]::new($s); $r.ReadToEnd(); $r.Dispose() }) -join "`n" }
function WaitLog($pattern, $secs, $after = 0) {
    $end = (Get-Date).AddSeconds($secs)
    while ((Get-Date) -lt $end) { $l = Log; if ($l.Length -gt $after -and ($m = [regex]::Match($l.Substring($after), $pattern)).Success) { return $m.Value.Trim() }; Start-Sleep 1 }
    return $null
}
function Install($name, $file = $Setup) {
    $a = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$Out\$name.log"
    $a += if ($Roomy) { '/ROOMY=1' } else { '/ROOMY=0' }
    $t = Get-Date; $p = Start-Process $file $a -PassThru; $null = $p.Handle; $p.WaitForExit()
    return @{ Code = $p.ExitCode; Secs = [int]((Get-Date) - $t).TotalSeconds }
}
function Picture($name) {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $pic = [Drawing.Bitmap]::new($b.Width, $b.Height)
    [Drawing.Graphics]::FromImage($pic).CopyFromScreen(0, 0, 0, 0, $pic.Size); $pic.Save("$Out\$name.png")
}
function Uninstaller { Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -eq 'Bolt' }

try {
    if (-not $Roomy) { $env:BOLT_TEST_MEMORY_GB = '4' }      # GitHub's PCs have 16 GB; act like a small laptop
    if ($Before) {                                          # a friend who has the released Bolt, and has it open
        $r = Install 'before' $Before
        New-Item -ItemType Directory -Force $data | Out-Null
        Set-Content "$data\settings.json" '{"TimerMinutes": 7, "DevVoiceTests": true}'      # up to 0.2.0 this setting gave it the pretend microphone; these PCs have no real one
        Set-Content "$data\voice-tests.on" ''
        Start-Process "$app\Bolt.exe" '--welcome'
        $old = WaitLog 'Voice: agent ready.*' 180
        $was = "$((Get-Item "$app\Bolt.exe").VersionInfo.ProductVersion), $(Get-Content "$app\agent\models\whisper-small.en\bolt-speech.txt" -ErrorAction SilentlyContinue)"
        $dll = (Get-FileHash "$app\Bolt.dll").Hash
        Check 'The released Bolt was there and working' ($r.Code -eq 0 -and $null -ne $old) $was
    }
    # what a friend sees: the first two pages; nothing is installed yet
    $p = Start-Process $Setup "/ROOMY=$([int][bool]$Roomy)" -PassThru; Start-Sleep 12
    $keys = New-Object -ComObject WScript.Shell
    Picture 'setup-1'; $null = $keys.AppActivate('Setup - Bolt'); $keys.SendKeys('%n'); Start-Sleep 2; Picture 'setup-2'
    & taskkill /IM BoltSetup.tmp /F /T | Out-Null; & taskkill /IM BoltSetup.exe /F /T | Out-Null; Start-Sleep 2

    $r = Install 'install'
    Check 'Installs without questions' ($r.Code -eq 0) "$($r.Secs) s, code $($r.Code)"
    Check 'Bolt, its Python and the start menu entry are there' ((Test-Path "$app\Bolt.exe") -and (Test-Path $py) -and (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Bolt.lnk"))
    Check 'Does not start with Windows unless asked' (-not (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Startup\Bolt.lnk"))
    Check 'Shows up in Installed apps' ($null -ne (Uninstaller)) ('{0:n0} MB on disk' -f ((Get-ChildItem $app -Recurse -File -Force | Measure-Object Length -Sum).Sum / 1MB))
    $speech = "$(Get-Content "$app\agent\models\whisper-small.en\bolt-speech.txt" -ErrorAction SilentlyContinue)".Trim()
    $wanted = [regex]::Match((Get-Content "$repo\agent\setup_models.py" -Raw), '(?m)^SPEECH = "(.+?)"').Groups[1].Value
    Check 'Has the newest speech model' ($speech -and $speech -eq $wanted) $speech
    if ($Before) { Check 'Is the new Bolt now' ((Get-FileHash "$app\Bolt.dll").Hash -ne $dll) "$((Get-Item "$app\Bolt.exe").VersionInfo.ProductVersion), before: $was" }
    $big = Test-Path "$app\agent\models\parakeet\encoder-model.int8.onnx"
    Check $(if ($Roomy) { 'Fetched the better speech model' } else { 'Left the big speech model out' }) ($big -eq [bool]$Roomy)

    New-Item -ItemType Directory -Force $data | Out-Null
    Set-Content "$data\settings.json" '{"TimerMinutes": 7, "PhoneControl": true}'
    Set-Content "$data\voice-tests.on" ''                     # lets this script type a request (SettingsStore.Testing)
    $t = Get-Date; $at = (Log).Length
    Start-Process "$app\Bolt.exe" '--welcome'
    $ready = WaitLog 'Voice: agent ready.*' 180 $at
    Check 'Bolt opens and its voice starts' ($null -ne $ready) "$([int]((Get-Date) - $t).TotalSeconds) s, $ready"
    Check 'It listens for "Hey Bolt"' ("$ready" -match 'wake word true')
    Start-Sleep 12
    $dlls = Get-Process python -ErrorAction SilentlyContinue | Where-Object Path -eq $py | ForEach-Object { $_.Modules } | Where-Object ModuleName -match '^(msvcp140|vcruntime140|concrt140)'
    $far = $dlls | Where-Object FileName -notlike "$app*"
    Check 'Uses its own C++ files, so a new PC needs nothing else' ($dlls -and -not $far) (($dlls.FileName | Sort-Object -Unique | ForEach-Object { $_.Replace($app, '') }) -join ', ')
    Check 'Phone control needs no address' ((Log) -match 'Phone: No phone is connected yet')
    # by Bolt's own Python, which is made for the same kind of processor as Bolt (on an ARM PC this shell isn't)
    $loaded = "$(& $py -I -c "import ctypes, sys; ctypes.WinDLL(sys.argv[1], winmode=0x1100); print('loaded')" "$app\datachannel.dll" 2>&1 | Select-Object -Last 1)"
    $own = @('msvcp140', 'vcruntime140', 'vcruntime140_1' | Where-Object { Test-Path "$app\$_.dll" }).Count
    Check 'The direct connection to a phone can run, with its own C++ files' ($loaded -eq 'loaded' -and $own -eq 3) "$loaded, $own of 3"
    $at = (Log).Length
    Set-Content "$data\voice-test.tmp" 'what time is it' -NoNewline; Move-Item "$data\voice-test.tmp" "$data\voice-test.txt" -Force
    $null = WaitLog 'Voice: done .*' 45 $at                   # an ARM PC has to translate the voice for its own processor: 13 s the first time
    Write-Host '--- what Bolt did with "what time is it"'; Write-Host (Log).Substring($at)
    Check 'Answers a request' ((Log).Substring($at) -match '(?i)\b\d{1,2}:\d{2}\s?(am|pm)\b|It''s \d')
    Picture 'bolt'

    $r = Install 'update'
    Check 'Updates while Bolt is open' ($r.Code -eq 0) "$($r.Secs) s, code $($r.Code)"
    Check 'Keeps your settings' ((Get-Content "$data\settings.json" -Raw) -match '"TimerMinutes":\s*7')

    $env:BOLT_AGENT_DIR = "$app\agent"
    & $py -I "$repo\tests\voice\cloud_setup.py"
    & $py -I "$repo\tests\voice\agent_test.py" run clear "$Out\voice" 6
    $v = Get-Content "$Out\voice\clear.json" -Raw | ConvertFrom-Json
    $asked = @($v | Where-Object { -not $_.ignored }); $good = @($asked | Where-Object pass)
    Check 'Wakes to spoken "Hey Bolt" and hears the request' ($asked.Count -gt 0 -and $good.Count -ge $asked.Count - 1) "$($good.Count) of $($asked.Count)"

    $u = (Uninstaller).UninstallString.Trim('"')
    $p = Start-Process $u '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru; $null = $p.Handle; $p.WaitForExit(); Start-Sleep 5
    Check 'Uninstalls and leaves nothing behind' (-not (Test-Path $app) -and $null -eq (Uninstaller)) $(if (Test-Path $app) { (Get-ChildItem $app -Recurse -File | Select-Object -First 5 -Expand FullName) -join ', ' })
    Check 'Keeps your memory and settings unless you say so' (Test-Path "$data\settings.json")
}
finally {
    Copy-Item "$data\logs" "$Out\logs" -Recurse -Force -ErrorAction SilentlyContinue
    $bad = @($rows | Where-Object { -not $_.OK }).Count
    $md = "## Bolt's installer$(if ($Roomy) { ', PC with plenty of memory' })$(if ($Before) { ', updated from the released Bolt' })", '', "**$($rows.Count - $bad) of $($rows.Count) checks passed**", '', '| | Check | |', '|---|---|---|'
    $md += $rows | ForEach-Object { "| $(if ($_.OK) { '✅' } else { '❌' }) | $($_.What) | $($_.Note.Replace('|', '/')) |" }
    $md -join "`n" | Tee-Object "$Out\results.md" | Add-Content $env:GITHUB_STEP_SUMMARY
}
if ($bad) { exit 1 }
