# The Settings window, as a person uses it and as a screen reader sees it: every control has a name, every switch and choice works, is kept, and
# nothing in there can bring Bolt down. Pictures of every part, light and dark.
param([Parameter(Mandatory)][string]$Setup, [string]$Out)
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title 'The Settings window'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
$A = [System.Windows.Automation.AutomationElement]; $CT = [System.Windows.Automation.ControlType]
function Win($name, $secs = 30) {
    $end = (Get-Date).AddSeconds($secs); $pid1 = (Get-Process Bolt).Id
    while ((Get-Date) -lt $end) { $w = $A::RootElement.FindAll('Children', [System.Windows.Automation.PropertyCondition]::new($A::ProcessIdProperty, $pid1)) | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1; if ($w) { return $w }; Start-Sleep -Milliseconds 300 }
}
function All($w, $type) { @($w.FindAll('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::ControlTypeProperty, $type))) }
function Pat($e, $p) { $o = $null; if ($e.TryGetCurrentPattern($p::Pattern, [ref]$o)) { $o } }
function Show($e) { $s = Pat $e ([System.Windows.Automation.ScrollItemPattern]); if ($s) { try { $s.ScrollIntoView() } catch { } } }
function Kept { Start-Sleep -Milliseconds 700; Get-Content "$data\settings.json" -Raw }
function Shots($name) {
    $sc = $w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, 'Scroller')); $p = Pat $sc ([System.Windows.Automation.ScrollPattern])
    foreach ($i in 0..5) { try { $p.SetScrollPercent(-1, $i * 20) } catch { }; Start-Sleep -Milliseconds 500; Picture "$name-$i" }
}
function Theme($light) { foreach ($n in 'AppsUseLightTheme', 'SystemUsesLightTheme') { Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' $n $light }; Start-Sleep 2 }
try {
    Check 'Installs' ((Install) -eq 0); Settings; $at = (Log).Length; Start-Process "$app\Bolt.exe" '--settings'; $null = WaitLog 'Voice: agent ready.*' 180 $at
    $w = Win 'Bolt Settings'; Check 'Settings opens' ($null -ne $w)
    Theme 1; Shots 'light'; Theme 0; Shots 'dark'; Check 'Changing between light and dark' (Alive)

    $nameless = @(foreach ($t in $CT::Button, $CT::CheckBox, $CT::RadioButton, $CT::ComboBox, $CT::Edit, $CT::Slider, $CT::List) { All $w $t | Where-Object { -not $_.Current.Name -and $_.Current.AutomationId -notmatch '^(PART_|Page|Line)' -and $_.Current.ClassName -ne 'RepeatButton' } | ForEach-Object { "$($t.ProgrammaticName -replace '.*\.') $($_.Current.AutomationId)" } })
    Check 'A screen reader can name everything' ($nameless.Count -eq 0) ($nameless -join ', ')
    $keys = 0; $w.SetFocus(); $seen = [Collections.Generic.HashSet[string]]::new()
    1..130 | ForEach-Object { [Windows.Forms.SendKeys]::SendWait('{TAB}'); Start-Sleep -Milliseconds 40; $f = $A::FocusedElement; if ($f.Current.ProcessId -eq (Get-Process Bolt).Id) { $null = $seen.Add("$($f.Current.AutomationId)/$($f.Current.Name)") } }
    Check 'The Tab key gets around in it' ($seen.Count -ge 40) "$($seen.Count) places"

    # every switch: there and back, and it is written down each time
    $bad = @(); $n = 0
    foreach ($id in @(All $w $CT::CheckBox | ForEach-Object { $_.Current.AutomationId } | Where-Object { $_ })) {
        $e = $w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, $id)); if (-not $e -or -not $e.Current.IsEnabled) { Write-Host "off now: $id"; continue }
        Show $e; $n++; $before = Kept; $p = Pat $e ([System.Windows.Automation.TogglePattern]); $s0 = $p.Current.ToggleState
        $p.Toggle(); $mid = Kept; $s1 = $p.Current.ToggleState; $p.Toggle(); $after = Kept; $s2 = $p.Current.ToggleState
        if ($s1 -eq $s0 -or $s2 -ne $s0 -or $mid -eq $before -or $after -eq $mid -or -not (Alive)) { $bad += "$id ($s0, $s1, $s2, written: $($mid -ne $before) $($after -ne $mid))" }
    }
    Check 'Every switch works, both ways, and is kept' ($n -gt 20 -and -not $bad) "$n switches; $($bad -join ', ')"
    $bad = @(); $n = 0
    foreach ($id in 'MotionBox', 'PreviewBox', 'VoiceKeyBox', 'ReplyVoiceBox', 'AiModelBox') {
        $e = $w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, $id)); if (-not $e) { $bad += "$id isn't there"; continue }
        if (-not $e.Current.IsEnabled) { Write-Host "off now: $id"; continue }
        Show $e; $x = Pat $e ([System.Windows.Automation.ExpandCollapsePattern]); $x.Expand(); Start-Sleep -Milliseconds 400; $items = All $e $CT::ListItem; $last = ''
        foreach ($i in $items + $items[0]) { $x.Expand(); Start-Sleep -Milliseconds 200; (Pat $i ([System.Windows.Automation.SelectionItemPattern])).Select(); $n++; $k = Kept; if ($items.Count -gt 1 -and $k -eq $last) { $bad += "$id '$($i.Current.Name)' isn't written" }; $last = $k }
        try { $x.Collapse() } catch { }
    }
    Check 'Every choice in every list works and is kept' ($n -ge 15 -and -not $bad) "$n choices; $($bad -join ', ')"
    foreach ($id in 'IslandMode', 'MacMode') { $e = $w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, $id)); Show $e; (Pat $e ([System.Windows.Automation.SelectionItemPattern])).Select(); Start-Sleep 2; Picture "place-$id" }
    Check 'Notch or island' (Alive)

    # what a person types: nothing, a lot, strange things
    function Put($id, $text) { $e = $w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, $id)); Show $e; $e.SetFocus(); (Pat $e ([System.Windows.Automation.ValuePattern])).SetValue($text) }
    function Press($name, $i = 0) { $e = @(All $w $CT::Button | Where-Object { $_.Current.Name -eq $name })[$i]; if (-not $e) { throw "no button $name" }; Show $e; (Pat $e ([System.Windows.Automation.InvokePattern])).Invoke(); Start-Sleep -Milliseconds 700
        $mine = [System.Windows.Automation.PropertyCondition]::new($A::ProcessIdProperty, (Get-Process Bolt).Id); $dialog = [System.Windows.Automation.PropertyCondition]::new($A::ClassNameProperty, '#32770')
        foreach ($try in 1..8) {       # Windows' own windows ("choose a file", "are you sure"): a picture, then No or Cancel
            $d = @($A::RootElement.FindAll('Children', $mine) | Where-Object { $_.Current.ClassName -eq '#32770' }) + @($w.FindAll('Children', $dialog)) | Select-Object -First 1
            if (-not $d) { break }
            if ($try -eq 1) { Picture "dialog-$($name -replace '\W')" }
            $no = @(All $d $CT::Button | Where-Object { $_.Current.Name -in 'No', 'Cancel', 'OK' }) | Select-Object -Last 1
            try { if ($no) { (Pat $no ([System.Windows.Automation.InvokePattern])).Invoke() } else { $d.SetFocus(); [Windows.Forms.SendKeys]::SendWait('{ESC}') } } catch { Write-Host "closing: $_" }
            Start-Sleep -Milliseconds 700
        } }
    $odd = '', ' ', ('x' * 20000), "a`tb", '{"t":"quit"}', "'; DROP TABLE facts; --", '../../../Windows', '😀🎉', 'مدينتي', 'ಬೆಂಗಳೂರು', '%s%n', '<script>alert(1)</script>'
    foreach ($t in $odd) { Put 'MemoryKeyBox' 'city'; Put 'MemoryValueBox' $t; Press 'Save'; Put 'MemoryKeyBox' $t; Put 'MemoryValueBox' 'Mysuru'; Press 'Save' }
    Check 'Strange things typed into Memory' (Alive) "$($odd.Count * 2)"
    foreach ($b in 'Remove', 'Forget everything', 'Stop', 'Stop all', 'Listen', 'Choose my own sound…', "Use Bolt's", 'Play sample', 'Add', 'Connect') { try { Press $b; if (-not (Alive)) { Check "The button '$b'" $false 'Bolt is gone' } } catch { Write-Host "$b : $_" } }
    Check 'Every button can be pressed with nothing chosen' (Alive)
    foreach ($b in 'Add', 'Connect') { foreach ($k in 'nonsense', ('y' * 5000)) { Put $(if ($b -eq 'Add') { 'GroqKeyBox' } else { 'CalendarLinkBox' }) $k; Press $b; Start-Sleep 2 } }
    Check 'A wrong key and a wrong calendar link' (Alive)
    $null = (Pat ($w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, 'PhoneOn'))) ([System.Windows.Automation.TogglePattern])).Toggle(); Start-Sleep 4; Shots 'after'
    foreach ($t in 'nonsense', 'http://', 'javascript:alert(1)', 'https://example.com', '') { Put 'PhoneRelayBox' $t; Press 'Save' 1; Start-Sleep 1 }
    Check 'A wrong address for the phone' (Alive)

    # kept after a restart; closing it leaves Bolt running; opening it twenty times leaks nothing
    $e = $w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, 'UtilMonitor')); $p = Pat $e ([System.Windows.Automation.TogglePattern]); $want = $p.Current.ToggleState; $p.Toggle(); $null = Kept
    (Pat $w ([System.Windows.Automation.WindowPattern])).Close(); Start-Sleep 2; Check 'Closing Settings leaves Bolt running' (Alive); $r = Say 'what time is it'; Check 'and it still answers' ($r.End -match 'done') $r.End
    StopBolt; $at = (Log).Length; Start-Process "$app\Bolt.exe" '--settings'; $null = WaitLog 'Voice: agent ready.*' 180 $at; $w = Win 'Bolt Settings'
    $p = Pat ($w.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, 'UtilMonitor'))) ([System.Windows.Automation.TogglePattern]); Check 'A change is still there after a restart' ($p.Current.ToggleState -ne $want)
    $t = Troubles; Check 'Nothing went wrong inside' ($t.Count -eq 0) "$($t.Count): $(($t | Select-Object -First 4) -join ' // ')"
} catch { Check 'The test itself got to its end' $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Picture 'end'; Finish }
