# Adds wake-word clips spoken by the Windows voices on this PC (e.g. Zira, David, Mark, Heera and Ravi:
# Heera and Ravi are Indian English). Each phrase is said at 5 speeds and 3 pitches. Ravi's clips go to the
# test folders only, so the model is always checked on a voice it never trained on.
#
#   powershell -ExecutionPolicy Bypass -File make_wake_clips_windows.ps1 ..\training\hey_bolt hey_bolt
#
# Writes 16 kHz mono WAVs next to make_wake_clips.py's clips (<out>\clips\{positive,negative}_{train,test}).
param([Parameter(Mandatory)][string]$Out, [string]$Phrase = "hey_bolt")

$phrases = @{
    hey_mira = @{
        pos = @("Hey Meera.", "Hey Mira.", "Hey, Meera.", "Hey Meera!", "Hey Meerah.")
        neg = @("Hey Maria.", "Hey Siri.", "Hey there.", "Mirror.", "Hey Vera.", "Hey Mia.", "Camera.", "Hey Mike.")
    }
    hey_bolt = @{
        pos = @("Hey Bolt.", "Hey, Bolt.", "Hey Bolt!", "Hey Bolt?", "Hey Bolt")
        neg = @("Hey bold.", "Hey Bob.", "Hey bowl.", "Hey volt.", "Hey Colt.", "Bolt.", "Hey boat.", "Hey Paul.")
    }
}
$pos = $phrases[$Phrase].pos; $neg = $phrases[$Phrase].neg
$clips = Join-Path (Resolve-Path $Out) "clips"

[Windows.Media.SpeechSynthesis.SpeechSynthesizer,Windows.Media.SpeechSynthesis,ContentType=WindowsRuntime] | Out-Null
[Windows.Storage.Streams.DataReader,Windows.Storage.Streams,ContentType=WindowsRuntime] | Out-Null
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } |
    Select-Object -First 1
function Await($op, [Type]$t) { $task = $asTask.MakeGenericMethod($t).Invoke($null, @($op)); $task.Wait(); $task.Result }

$rates = @("-25%", "-10%", "0%", "+15%", "+30%"); $pitches = @("-10%", "0%", "+10%")
$n = 0
foreach ($v in [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices) {
    if (-not $v.Language.StartsWith("en")) { continue }
    $name = $v.DisplayName.Replace("Microsoft ", "").ToLower()
    $test = $name -eq "ravi"
    $synth = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer; $synth.Voice = $v
    foreach ($kind in "positive", "negative") {
        $split = if ($test) { "${kind}_test" } else { "${kind}_train" }
        New-Item -ItemType Directory -Force "$clips\$split" | Out-Null
        $texts = if ($kind -eq "positive") { $pos } else { $neg }
        $i = 0
        foreach ($t in $texts) { foreach ($r in $rates) { foreach ($p in $pitches) {
            if ($kind -eq "negative" -and $p -ne "0%") { continue }
            $ssml = "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='$($v.Language)'><prosody rate='$r' pitch='$p'>$t</prosody></speak>"
            $stream = Await ($synth.SynthesizeSsmlToStreamAsync($ssml)) ([Windows.Media.SpeechSynthesis.SpeechSynthesisStream])
            $reader = New-Object Windows.Storage.Streams.DataReader($stream.GetInputStreamAt(0))
            $len = Await ($reader.LoadAsync([uint32]$stream.Size)) ([uint32])
            $bytes = New-Object byte[] $len; $reader.ReadBytes($bytes)
            [IO.File]::WriteAllBytes("$clips\$split\windows_${name}_$($i.ToString('000')).wav", $bytes)
            $i++; $n++
        } } }
    }
}
"$n Windows clips"
