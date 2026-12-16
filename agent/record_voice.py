r"""Record your own voice so Bolt can learn how *you* say "Hey Bolt".

    .venv\Scripts\python.exe record_voice.py [name]      (name: e.g. a friend's, so their takes are kept apart)

Saves 16 kHz mono WAV files to agent\voice\ (positive\ = "Hey Bolt", negative\ = normal talk).
The recordings never leave this PC. Then run train_verifier.py.
"""
import sys, time, wave
from pathlib import Path

import numpy as np
import sounddevice as sd

RATE = 16000
OUT = Path(__file__).resolve().parent / "voice"
TAKES = [
    ("normally, at your desk", 12),
    ("quietly, like you're tired", 6),
    ("quickly and casually, like calling a friend", 10),
    ("from across the room (walk away first, it waits 5 s)", 8),
]


def save(path: Path, audio: np.ndarray):
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
        w.writeframes(audio.astype(np.int16).tobytes())


def record(seconds: float) -> np.ndarray:
    a = sd.rec(int(seconds * RATE), samplerate=RATE, channels=1, dtype="int16")
    sd.wait()
    return a[:, 0]


def level(a: np.ndarray) -> float:
    return float(np.sqrt(np.mean((a.astype(np.float32) / 32768) ** 2)))


def main():
    who = (sys.argv[1] if len(sys.argv) > 1 else "me").lower()
    print(f"Microphone: {sd.query_devices(kind='input')['name']}")
    print("Part 1 of 2: say \"Hey Bolt\" once each time you see  >>> SAY IT <<<  (you get 2.5 seconds).")
    input("Press Enter to start... ")
    n = 0
    for how, count in TAKES:
        print(f"\nNext {count}: say it {how}.")
        if "across" in how:
            for s in range(5, 0, -1):
                print(f"  starting in {s}...", end="\r"); time.sleep(1)
        for _ in range(count):
            n += 1
            print("  get ready...       ", end="\r"); time.sleep(1.0)
            print(f"  >>> SAY IT <<<  ({n})", end="\r")
            a = record(2.5)
            lv = level(a)
            note = "  (very quiet - fine if it was the far one)" if lv < 0.005 else ""
            print(f"  take {n:2d} saved, level {lv:.3f}{note}        ")
            save(OUT / "positive" / f"hey_bolt_{who}_{n:02d}.wav", a)
            time.sleep(0.4)

    print("\nPart 2 of 2: talk normally for 60 seconds - NOT \"Hey Bolt\".")
    print("Read anything aloud, or chat. Try to include words like: hey, hi, bold, boat, bowl, volt, both, ball, open.")
    input("Press Enter, then start talking... ")
    for i in range(4):
        print(f"  recording... {60 - i * 15} s left   ", end="\r")
        save(OUT / "negative" / f"talk_{who}_{i + 1}.wav", record(15))
    print("  done.                       ")

    print("\nPart 2b: 15 seconds of the room being quiet (just sit still).")
    input("Press Enter... ")
    save(OUT / "negative" / f"room_{who}.wav", record(15))

    print(f"\nAll saved in {OUT}")
    print("Tell Claude you're done - it will score Bolt on these takes.")


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        print("\nStopped. Run it again to start over.")
        sys.exit(1)
