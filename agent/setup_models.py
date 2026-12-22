r"""One-time model download for Bolt Voice (run once; everything afterwards works offline).

  .venv\Scripts\python setup_models.py

Downloads into agent/models:
  whisper-small.en/      faster-whisper speech-to-text (~485 MB)
  whisper-base/          the strict second check on "Hey Bolt" (~145 MB)
  oww/                   openWakeWord feature models (~3 MB); the "Hey Bolt" model itself (hey_bolt.onnx)
                         comes from the Colab notebook and goes in models/ by hand.
  minilm/                all-MiniLM-L6-v2 sentence model, ONNX (~90 MB): matches commands by meaning
  kokoro/                Kokoro-82M natural reply voices, int8 ONNX (~89 MB) + 6 voices (~3 MB)
                         + g2p_en's pronunciation guesser for names (~3 MB). Without it Bolt
                         speaks with a voice built into Windows.
"""
import os, sys, urllib.request
from pathlib import Path

M = Path(__file__).resolve().parent / "models"
M.mkdir(exist_ok=True)

def whisper_base():
    from huggingface_hub import snapshot_download
    snapshot_download("Systran/faster-whisper-base", local_dir=M / "whisper-base")

def whisper():
    from huggingface_hub import snapshot_download
    snapshot_download("Systran/faster-whisper-small.en", local_dir=M / "whisper-small.en")

KOKORO_VOICES = ("af_heart", "af_bella", "af_nicole", "af_sky", "am_michael", "bf_emma")

def kokoro():
    from huggingface_hub import hf_hub_download
    d = M / "kokoro"
    r = "onnx-community/Kokoro-82M-v1.0-ONNX"        # Apache-2.0
    for f in ("onnx/model_quantized.onnx", "tokenizer.json", "config.json", *(f"voices/{v}.bin" for v in KOKORO_VOICES)):
        p = hf_hub_download(r, f, local_dir=d)
        if f.startswith("onnx/"):
            os.replace(p, d / "model_quantized.onnx")
    if not (d / "g2p_en.npz").exists():               # Kyubyong/g2p, Apache-2.0: weights only
        urllib.request.urlretrieve("https://github.com/Kyubyong/g2p/raw/master/g2p_en/checkpoint20.npz", d / "g2p_en.npz")

def oww():
    d = M / "oww"; d.mkdir(exist_ok=True)
    base = "https://github.com/dscripka/openWakeWord/releases/download/v0.5.1/"
    for f in ("melspectrogram.onnx", "embedding_model.onnx"):
        if not (d / f).exists():
            urllib.request.urlretrieve(base + f, d / f)

def minilm():
    from huggingface_hub import hf_hub_download
    for f in ("onnx/model.onnx", "tokenizer.json"):
        hf_hub_download("sentence-transformers/all-MiniLM-L6-v2", f, local_dir=M / "minilm")

for name, fn in (("Sentence model (all-MiniLM-L6-v2)", minilm), ("openWakeWord features", oww), ("Kokoro natural voices", kokoro), ("Whisper base", whisper_base), ("Whisper small.en", whisper)):
    print("Downloading", name, "...", flush=True)
    fn()
print("Done:", M)
