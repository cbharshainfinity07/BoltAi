r"""Voiceover for the Bolt teaser, spoken by Heart: the natural voice Bolt itself answers with (Kokoro-82M, on this PC).

    <project 2>\agent\.venv\Scripts\python.exe tools\make_voice.py     (run from the video project folder)

Writes assets/audio/bolt-voice.wav (44.1 kHz stereo, 15 s, lines placed on the scene times) and
assets/audio/bolt-voice-lines.json (each line's start, end and text, used by compose_audio.py to duck the music).
"""
import json, sys, wave
from pathlib import Path
import numpy as np
from scipy.signal import resample_poly, butter, sosfilt

AGENT = Path(__file__).resolve().parents[4] / "agent"
sys.path.insert(0, str(AGENT))
from natural_voice import NaturalVoice, RATE  # noqa: E402

SR, DUR = 44100, 15.0
VOICE, SPEED = "af_heart", 1.08

# (start s, text, latest end s): one line per scene beat
LINES = [
    (0.25, "Your PC is about to wake up.", 2.9),
    (3.15, "Your music.", 4.7),
    (4.85, "Your focus.", 6.3),
    (6.45, "Your voice.", 7.9),
    (8.05, "Your messages.", 9.5),
    (9.7, "All in one island, right on your PC.", 11.95),
    (12.35, "Meet Bolt. Coming soon.", 14.6),
]

nv = NaturalVoice(AGENT / "models" / "kokoro")
track = np.zeros(int(SR * DUR))
placed = []
for start, text, latest in LINES:
    speed = SPEED
    while True:
        a = nv.speak(text, VOICE, speed).astype(np.float32) / 32768
        a = resample_poly(a, 147, 80)                        # 24 kHz -> 44.1 kHz
        loud = np.flatnonzero(np.abs(a) > 0.01)
        a = a[max(0, loud[0] - 200): loud[-1] + 2000]
        if start + len(a) / SR <= latest or speed >= 1.35:
            break
        speed += 0.04                                          # a line that runs long is said a little faster
    i = int(start * SR)
    track[i:i + len(a)] += a[: len(track) - i]
    placed.append({"start": start, "end": round(start + len(a) / SR, 3), "text": text, "speed": round(speed, 2)})
    print(f"{start:5.2f}-{start + len(a)/SR:5.2f}s  x{speed:.2f}  {text}")

# broadcast-style polish: low cut, gentle presence lift, soft compression, peak at -3 dBFS
track = sosfilt(butter(2, 90 / (SR / 2), "high", output="sos"), track)
pres = sosfilt(butter(2, [2500 / (SR / 2), 6000 / (SR / 2)], "band", output="sos"), track)
track = track + 0.35 * pres
track = np.tanh(track / np.max(np.abs(track)) * 1.8) / np.tanh(1.8)
track *= 10 ** (-3 / 20)

out = Path("assets/audio"); out.mkdir(parents=True, exist_ok=True)
pcm = (np.clip(np.stack([track, track], 1), -1, 1) * 32767).astype("<i2")
with wave.open(str(out / "bolt-voice.wav"), "wb") as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR); w.writeframes(pcm.tobytes())
(out / "bolt-voice-lines.json").write_text(json.dumps(placed, indent=1), encoding="utf-8")
