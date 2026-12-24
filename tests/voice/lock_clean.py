r"""Takes the other voices out of what Bolt heard, in a few ways (.github/workflows/voice-lock.yml, on Linux: not part of Bolt).

    python lock_clean.py <folder with pick-*.flac> <out> <Hush folder> <name-part>        part 0 or 1: every other file

hush: weya-ai/hush (Apache-2.0, 8 MB), made to keep the nearest voice. wesep: WeSep's BSRNN + ECAPA, which gets the first 0.8 s, "Hey Bolt"
itself, as the voice to follow; wesep2 does it again with everything the first pass kept. "half", "30", "70": so much cleaned sound in the mix, the rest untouched.
"""
import json, sys, time
from pathlib import Path

import numpy as np
import soundfile
import torch

SR, KEY = 16000, int(0.8 * 16000)
src, out, hush_dir = map(Path, sys.argv[1:4])
part, wanted = sys.argv[4], sys.argv[5].split()
torch.set_num_threads(2)
sys.path[:0] = [str(hush_dir), str(hush_dir / "scripts")]


def level(x, like):
    return x * (np.sqrt(np.mean(like ** 2)) / (np.sqrt(np.mean(x ** 2)) + 1e-9))


def load_hush():
    from infer_single import DfNetSE, enhance, get_config
    m = DfNetSE(get_config())
    s = torch.load(hush_dir / "deployment/models/model_best.ckpt", map_location="cpu", weights_only=True)
    s = s.get("state_dict", s)
    for net, d in ((m.model, s), (m, s), (m.model, {k.removeprefix("model."): v for k, v in s.items()})):
        try:
            net.load_state_dict(d, strict=True)
            break
        except RuntimeError as e:
            last = e
    else:
        raise last
    m.eval()
    return lambda a: enhance(m, torch.from_numpy(a)[None])[0].numpy()


def load_wesep():
    from wesep.cli.extractor import load_model
    m = load_model("english")
    m.set_output_norm(False)
    return lambda a, key: m.extract_speech_from_pcm(torch.from_numpy(a)[None], SR, torch.from_numpy(key)[None], SR)[0].numpy()


def load_bolt():
    """What Bolt would run: agent/clean.py with the file from the "Hush model" workflow."""
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "agent"))
    from clean import Cleaner
    c = Cleaner(Path("hushfile/hush.onnx"))

    def do(a, mix):
        c.MIX = mix
        return c(a)
    return do


def main():
    if "bolt" in wanted:
        do = load_bolt()
        for f in sorted(src.rglob("pick-*.flac"))[int(part[-1])::2]:
            a = soundfile.read(f, dtype="float32")[0]
            for name, x in (("asis", a), ("bolt", do(a, .5)), ("bolt30", do(a, .3))):
                (out / name).mkdir(parents=True, exist_ok=True)
                soundfile.write(out / name / f.name, x, SR)
        (out / f"speed-{part}.json").write_text("{}")
        return
    ways, spent, sound = {}, {}, 0.0
    for name, load in (("hush", load_hush), ("wesep", load_wesep)):
        if name not in wanted:
            continue
        try:
            ways[name] = load()
        except Exception as e:  # noqa: BLE001
            print(f"::warning::{name} does not load: {type(e).__name__}: {e}", flush=True)
    files = sorted(src.rglob("pick-*.flac"))[int(part[-1])::2]
    for n, f in enumerate(files):
        a = soundfile.read(f, dtype="float32")[0]
        sound += len(a) / SR
        made = {"asis": a}
        for name, do in ways.items():
            t = time.perf_counter()
            made[name] = do(a) if name == "hush" else do(a, a[:KEY])
            spent[name] = spent.get(name, 0) + time.perf_counter() - t
        if "wesep" in made:
            x = made["wesep"]
            made["wesep2"] = ways["wesep"](a, x / (np.abs(x).max() + 1e-9) * 0.9)
        for name in [k for k in made if k != "asis"]:
            x = made[name][: len(a)]
            x = made[name] = level(x * (1 if np.dot(x, a[: len(x)]) >= 0 else -1), a)          # WeSep turns the sound upside down
            if name != "wesep2":
                for call, m in (("half", .5), ("30", .3), ("70", .7)):
                    made[name + call] = m * x + (1 - m) * a
        for name, x in made.items():
            (out / name).mkdir(parents=True, exist_ok=True)
            soundfile.write(out / name / f.name, np.clip(x / max(1, np.abs(x).max()), -1, 1), SR)
        if n % 20 == 0:
            print(n, "of", len(files), {k: round(v / sound, 3) for k, v in spent.items()}, flush=True)
    (out / f"speed-{part}.json").write_text(json.dumps({k: v / sound for k, v in spent.items()}))


main()
