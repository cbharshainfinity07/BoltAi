"""Downloads the test voices for spoken tests (Kokoro, Apache-2.0) into training/hey_bolt/voices. Used by the GitHub tests."""
import shutil
from pathlib import Path

from huggingface_hub import hf_hub_download

out = Path(__file__).resolve().parents[2] / "training" / "hey_bolt" / "voices"
out.mkdir(parents=True, exist_ok=True)
for v in ("hf_beta", "hm_psi", "af_river", "am_eric", "bf_lily", "bm_lewis", "am_puck", "af_bella"):
    if not (out / f"{v}.bin").exists():
        shutil.copyfile(hf_hub_download("onnx-community/Kokoro-82M-v1.0-ONNX", f"voices/{v}.bin"), out / f"{v}.bin")
print("test voices:", len(list(out.glob("*.bin"))))
