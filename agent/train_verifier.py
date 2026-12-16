r"""Train Mira's personal "Hey Mira" check from the recordings made by record_voice.py.

    .venv\Scripts\python.exe -I train_verifier.py

openWakeWord's custom verifier: a small classifier on top of the wake model's own audio features,
taught from your voice saying "Hey Mira" against your normal speech (plus look-alike phrases spoken
by the Windows voices on this PC). Mira then runs the wake model more sensitively, and only wakes when this
check agrees. Writes models\hey_mira_verifier.pkl. Everything stays on this PC.
"""
import os, pickle, sys
from pathlib import Path

os.environ.setdefault("HF_HUB_OFFLINE", "1")
import numpy as np
import scipy.io.wavfile
from openwakeword.model import Model
from openwakeword.custom_verifier_model import get_reference_clip_features, train_verifier_model

ROOT = Path(__file__).resolve().parent
M = ROOT / "models"
VOICE = ROOT / "voice"
OUT = M / "hey_mira_verifier.pkl"
NAME = "hey_mira"
BASE_MIN = 0.1         # the wake model must give at least this before the check is asked


def model():
    return Model(wakeword_models=[str(M / "hey_mira.onnx")], inference_framework="onnx",
                 melspec_model_path=str(M / "oww" / "melspectrogram.onnx"),
                 embedding_model_path=str(M / "oww" / "embedding_model.onnx"))


def load(p):
    sr, a = scipy.io.wavfile.read(p)
    assert sr == 16000 and a.dtype == np.int16, f"{p}: need 16 kHz 16-bit mono"
    return np.concatenate([np.zeros(32000, np.int16), a, np.zeros(16000, np.int16)])


def base_peak(oww, a):
    oww.reset(); best = 0.0
    for i in range(0, len(a) - 1280, 1280):
        best = max(best, float(oww.predict(a[i:i + 1280])[NAME]))
    return best


def feats(oww, a, thr, n):
    oww.reset()
    return get_reference_clip_features(a, oww, NAME, threshold=thr, N=n)


LOOKALIKES = ["Hey there.", "Hey Maria.", "Hey, mirror.", "Hey Siri.", "Hi Mia.", "Hey, near here.",
              "A mirror.", "Hey Mike.", "Okay, I'm here.", "Hey, my rack is here.", "Amira.", "Hey Myra."]

# Windows' built-in voices (System.Speech, part of Windows) write each phrase as a 16 kHz mono WAV.
_PS = r"""
Add-Type -AssemblyName System.Speech
$out = $args[0]; $lines = Get-Content -LiteralPath $args[1] -Encoding UTF8
$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$s = New-Object System.Speech.Synthesis.SpeechSynthesizer
$n = 0
foreach ($v in $s.GetInstalledVoices() | Where-Object Enabled) {
  $s.SelectVoice($v.VoiceInfo.Name)
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $s.SetOutputToWaveFile((Join-Path $out ("{0:D2}_{1:D2}.wav" -f $n, $i)), $fmt); $s.Speak($lines[$i])
  }
  $n++
}
$s.SetOutputToNull()
"""


def lookalikes():
    """Phrases that sound a bit like "Hey Mira", in every Windows voice on this PC, as extra 'no' examples."""
    import subprocess, tempfile
    with tempfile.TemporaryDirectory() as d:
        d = Path(d)
        (d / "lines.txt").write_text("\n".join(LOOKALIKES), encoding="utf-8")
        (d / "say.ps1").write_text(_PS, encoding="utf-8")
        try:
            subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(d / "say.ps1"),
                            str(d), str(d / "lines.txt")], check=True, capture_output=True, timeout=300)
        except Exception as e:  # noqa: BLE001 - the check still trains from your own recordings
            print("Windows voices unavailable, skipping look-alike phrases:", e)
            return []
        out = []
        for f in sorted(d.glob("*.wav")):
            _, a = scipy.io.wavfile.read(f)
            t = LOOKALIKES[int(f.stem.split("_")[1])]
            out.append((t, np.concatenate([np.zeros(8000, np.int16), a.astype(np.int16), np.zeros(8000, np.int16)])))
        return out


def main():
    pos_files = sorted((VOICE / "positive").glob("*.wav"))
    neg_files = sorted((VOICE / "negative").glob("*.wav"))
    if len(pos_files) < 5 or not neg_files:
        sys.exit("Not enough recordings - run record_voice.py first.")
    oww = model()

    print("Your 'Hey Mira' takes, wake model score before the check:")
    pos = []
    for p in pos_files:
        a = load(p); pk = base_peak(oww, a)
        f = feats(oww, a, BASE_MIN, 5)
        print(f"  {p.name}: {pk:.2f}  ({len(f)} samples)" + ("   <- not heard at all, skipped" if not len(f) else ""))
        if len(f): pos.append((p.name, f))
    if len(pos) < 5:
        sys.exit("Fewer than 5 usable takes - record again, a bit closer to the mic.")

    neg = [feats(oww, load(p), 0.0, 1) for p in neg_files]
    look = lookalikes()
    neg += [feats(oww, a, 0.0, 1) for _, a in look]
    neg = np.vstack([n for n in neg if len(n)])
    print(f"'No' samples: {len(neg)} (your normal talk, room quiet, {len(look)} look-alike phrases)")

    # Honest estimate: leave each take out, train on the rest, see if the left-out take passes.
    print("\nLeave-one-out check (each take judged by a check trained without it):")
    passed = 0
    for i, (name, f) in enumerate(pos):
        rest = np.vstack([g for j, (_, g) in enumerate(pos) if j != i])
        clf = train_verifier_model(np.vstack((rest, neg)), np.array([1] * len(rest) + [0] * len(neg)))
        s = float(clf.predict_proba(f)[:, 1].max())
        passed += s >= 0.5
        print(f"  {name}: {s:.2f} {'pass' if s >= 0.5 else 'MISS'}")
    print(f"  {passed}/{len(pos)} of your takes would wake Mira")

    allpos = np.vstack([f for _, f in pos])
    clf = train_verifier_model(np.vstack((allpos, neg)), np.array([1] * len(allpos) + [0] * len(neg)))
    with open(OUT, "wb") as fh:
        pickle.dump(clf, fh)
    print(f"\nSaved {OUT.name}. Restart Mira to use it.")

    # Look-alikes through the full path (wake model + check), as Mira will run it.
    oww2 = Model(wakeword_models=[str(M / "hey_mira.onnx")], inference_framework="onnx",
                 melspec_model_path=str(M / "oww" / "melspectrogram.onnx"),
                 embedding_model_path=str(M / "oww" / "embedding_model.onnx"),
                 custom_verifier_models={NAME: str(OUT)}, custom_verifier_threshold=BASE_MIN)
    print("Look-alike phrases with the check on (need 0.5 to wake):")
    for t, a in look:
        print(f"  {t!r:24} {base_peak(oww2, a):.2f}")


if __name__ == "__main__":
    main()
