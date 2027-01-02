# Sounds for the pretend microphone, made with the voices every Windows PC has: 16 kHz, mono, 16-bit.
Add-Type -AssemblyName System.Speech
function Speak($file, $text, $voice = 0, $rate = 0) {
    $s = [Speech.Synthesis.SpeechSynthesizer]::new(); $v = @($s.GetInstalledVoices() | Where-Object Enabled); $s.SelectVoice($v[$voice % $v.Count].VoiceInfo.Name); $s.Rate = $rate
    $s.SetOutputToWaveFile($file, [Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000, 'Sixteen', 'Mono')); $s.Speak($text); $s.Dispose()
}
# a fan, or music-like tones that come and go: loud, and nobody talking
function Noise($file, $secs, [switch]$Music) {
    $n = 16000 * $secs; $r = [Random]::new(4); $b = [byte[]]::new($n * 2); $low = 0.0; $tones = 220, 277.2, 329.6, 440, 392, 349.2
    for ($i = 0; $i -lt $n; $i++) {
        if ($Music) { $f = $tones[[int][Math]::Floor($i / 8000) % 6]; $v = 5000 * [Math]::Sin(2 * [Math]::PI * $f * $i / 16000) * [Math]::Exp(-($i % 8000) / 4000) + 2500 * [Math]::Sin(2 * [Math]::PI * $f / 2 * $i / 16000) } else { $low = .94 * $low + .06 * ($r.NextDouble() * 2 - 1); $v = 18000 * $low }
        $q = [BitConverter]::GetBytes([int16][Math]::Clamp($v, -32000, 32000)); $b[2 * $i] = $q[0]; $b[2 * $i + 1] = $q[1]
    }
    $w = [IO.BinaryWriter]::new([IO.File]::Create($file)); $w.Write([Text.Encoding]::ASCII.GetBytes('RIFF')); $w.Write([int](36 + $b.Length)); $w.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt ')); $w.Write(16); $w.Write([int16]1); $w.Write([int16]1); $w.Write(16000); $w.Write(32000); $w.Write([int16]2); $w.Write([int16]16); $w.Write([Text.Encoding]::ASCII.GetBytes('data')); $w.Write($b.Length); $w.Write($b); $w.Dispose()
}
function Play($file) { Copy-Item $file "$data\voice-test.part" -Force; Move-Item "$data\voice-test.part" "$data\voice-test.wav" -Force }
function Seconds($file) { ((Get-Item $file).Length - 44) / 32000 }
