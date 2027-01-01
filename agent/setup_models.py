r"""One-time model download for Bolt Voice (run once; everything afterwards works offline).

  .venv\Scripts\python setup_models.py
  python\python setup_models.py --only-parakeet      (what Bolt's installer runs on a PC with enough memory)

Downloads into agent/models:
  whisper-small.en/      speech-to-text: Whisper small.en, taught by Bolt to follow one voice in noise and crowds (~250 MB)
  whisper-base/          hears "Hey Bolt" through noise, and checks it (~145 MB)
  parakeet/              NVIDIA Parakeet TDT 0.6B v2, int8 ONNX (~650 MB): a second speech-to-text opinion. Only
                         downloaded on PCs with 12 GB of memory or more ("--parakeet" gets it anyway)
  oww/                   openWakeWord feature models (~3 MB); the "Hey Bolt" models themselves (hey_bolt*.onnx)
                         are already in models/, and so is hush.onnx (takes other voices out in a loud room).
  minilm/                all-MiniLM-L6-v2 sentence model, ONNX (~90 MB): matches commands by meaning
  kokoro/                Kokoro-82M natural reply voices, int8 ONNX (~89 MB) + 6 voices (~3 MB)
                         + g2p_en's pronunciation guesser for names (~3 MB). Without it Bolt
                         speaks with a voice built into Windows.
"""
import hashlib, os, shutil, sys, urllib.request, zipfile
from pathlib import Path

M = Path(__file__).resolve().parent / "models"
M.mkdir(exist_ok=True)

def whisper_base():
    from huggingface_hub import snapshot_download
    snapshot_download("Systran/faster-whisper-base", local_dir=M / "whisper-base")

SPEECH = "bolt-speech-2"
SPEECH_SHA = "f64bb3fde781d6f9d9d0f37ec1390ab8eba3844ea049bfcc1134a8d9c3d9e039"

def whisper():
    d, new = M / "whisper-small.en", M / "speech-new"
    if (d / "bolt-speech.txt").exists() and (d / "bolt-speech.txt").read_text().strip() == SPEECH:
        return
    z = M / f"{SPEECH}.zip"
    if not z.exists():                    # somebody may have put it there already (the GitHub tests do, by their token)
        urllib.request.urlretrieve(f"https://github.com/cbharshainfinity07/BoltAi/releases/download/speech-2/{SPEECH}.zip", z)
    with open(z, "rb") as f:
        right = hashlib.file_digest(f, "sha256").hexdigest() == SPEECH_SHA
    if not right:
        z.unlink()
        sys.exit("The speech model that arrived isn't the right one. Try again.")
    shutil.rmtree(new, ignore_errors=True)
    with zipfile.ZipFile(z) as f:
        f.extractall(new)
    (new / "whisper-small.en" / "bolt-speech.txt").write_text(SPEECH + "\n")
    shutil.rmtree(d, ignore_errors=True)
    os.replace(new / "whisper-small.en", d)
    new.rmdir(); z.unlink()

def parakeet():
    sys.path.insert(0, str(M.parent))
    from pc import memory_gb, ROOMY_GB
    if memory_gb() < ROOMY_GB and "--parakeet" not in sys.argv:
        return print("  skipped: this PC has less than 12 GB of memory")
    from huggingface_hub import hf_hub_download
    for f in ("config.json", "vocab.txt", "decoder_joint-model.int8.onnx", "encoder-model.int8.onnx"):
        hf_hub_download("istupakov/parakeet-tdt-0.6b-v2-onnx", f, revision="5493f90c6c3e427f793f61f4529a9d4038c54ca6", local_dir=M / "parakeet")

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

ALL = (("Sentence model (all-MiniLM-L6-v2)", minilm), ("openWakeWord features", oww), ("Kokoro natural voices", kokoro), ("Whisper base", whisper_base), ("speech to text (Whisper small.en, taught by Bolt)", whisper), ("Parakeet (second speech model)", parakeet))
for name, fn in ALL[-1:] if "--only-parakeet" in sys.argv else ALL:
    print("Downloading", name, "...", flush=True)
    fn()
print("Done:", M)
