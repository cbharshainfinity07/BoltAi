r"""Scores "Hey Bolt" wake models on recordings, the way the agent runs them (80 ms frames, 0.2 trigger).

    .venv\Scripts\python.exe -I test_wake.py models\hey_bolt.onnx [models\hey_bolt_v3.onnx ...]

Sets (any that exist):
  voice/positive/*.wav                          your own "Hey Bolt" takes (record_voice.py): should wake
  voice/negative/*.wav                          your normal speech: should not wake
  ../training/hey_bolt/clips/positive_test      Kokoro voices the model never trained on: should wake
  ../training/hey_bolt/clips/negative_test      look-alikes ("Hey bold", "Hey volt", "Bolt"...): should not wake
"""
import glob, os, sys
from pathlib import Path

os.environ.setdefault("HF_HUB_OFFLINE", "1")
import numpy as np
import scipy.io.wavfile
from openwakeword.model import Model

ROOT = Path(__file__).resolve().parent
M = ROOT / "models"
THRESHOLD = 0.2
SETS = [
    ("your Hey Bolt takes", ROOT / "voice" / "positive", True),
    ("your normal speech", ROOT / "voice" / "negative", False),
    ("unseen Kokoro voices", ROOT.parent / "training" / "hey_bolt" / "clips" / "positive_test", True),
    ("look-alike phrases", ROOT.parent / "training" / "hey_bolt" / "clips" / "negative_test", False),
]


def top_score(m: Model, a: np.ndarray) -> float:
    m.reset()
    a = np.concatenate([np.zeros(16000, np.int16), a, np.zeros(16000, np.int16)])
    return max(float(max(m.predict(a[i:i + 1280]).values())) for i in range(0, len(a) - 1280, 1280))


def main():
    models = sys.argv[1:] or [str(M / "hey_bolt.onnx")]
    for path in models:
        m = Model(wakeword_models=[path], inference_framework="onnx",
                  melspec_model_path=str(M / "oww" / "melspectrogram.onnx"),
                  embedding_model_path=str(M / "oww" / "embedding_model.onnx"))
        print(f"\n== {Path(path).name}")
        for name, d, should in SETS:
            files = sorted(glob.glob(str(d / "*.wav")))
            if not files:
                continue
            scores = []
            for f in files:
                sr, a = scipy.io.wavfile.read(f)
                if a.ndim > 1:
                    a = a[:, 0]
                if sr != 16000:
                    continue
                scores.append(top_score(m, a.astype(np.int16)))
            s = np.array(scores)
            hits = int((s >= THRESHOLD).sum())
            verdict = f"woke {hits}/{len(s)}" if should else f"false wakes {hits}/{len(s)}"
            print(f"  {name:22} {verdict:18} median {np.median(s):.2f}  "
                  f"scores {' '.join(f'{x:.2f}' for x in s) if len(s) <= 15 else ''}")


if __name__ == "__main__":
    main()
