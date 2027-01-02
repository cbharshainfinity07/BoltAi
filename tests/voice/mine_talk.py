r"""Finds real talk that fools Bolt's waking, to train it better and to choose its marks.

    python -I tests/voice/mine_talk.py <LibriSpeech train .parquet> <folder with ear.onnx and notice.onnx> <out> <name>

.github/workflows/mine-talk.yml runs it on GitHub's free PCs, on LibriSpeech TRAINING speakers and the AMI TRAINING meetings (both
CC BY 4.0; AMI: four people chatting, one microphone on the table). The hard voice test and check_test.py use other people, so they
stay fair. Keeps 2 s sounds: the ones it was most wrong about,
and some at random.
"""
import collections, io, json, os, sys, time, types, math
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "agent"), str(ROOT / "tests/voice")]
import numpy as np
import soundfile

sys.modules["sounddevice"] = types.ModuleType("sounddevice")          # GitHub's PCs have no microphone, and none is needed

HARD, RANDOM = 900, 450


def look(args):
    """Bolt's whole waking code with its marks wide open: every moment worth a check, with both scores and the sound."""
    files, d = args
    import hard_test as H
    from ear import Ear
    from wake_check import Waker
    Waker.YES, Waker.ASK = 99.0, -1.0
    lis = H.Listener(1)                                  # MARKS may say otherwise
    big = (d / "ear.onnx").stat().st_size > 5_000_000                        # a first ear is tried together with today's
    lis.waker.ear = Ear(lis.checker.w, H.AGENT / "models" / "hey_bolt_ear.onnx", d / "ear.onnx") if big else Ear(lis.checker.w, d / "ear.onnx")
    oww = H.wake_model({"notice": str(d / "notice.onnx")} if (d / "notice.onnx").exists() else H.models())
    g, out, k, looks, near = np.random.default_rng(len(files)), [], 0, 0, 0
    ring = collections.deque(maxlen=25)
    for f in files:
        for fr in H.frames(np.concatenate([soundfile.read(f, dtype="int16")[0], np.zeros(8000, np.int16)])):
            ring.append(fr)
            k += 1
            top = float(max(oww.predict(fr).values()))
            near = Waker.LOOK if top >= Waker.NOTICE else max(0, near - 1)
            looks += near > 0
            if e := lis.feed(top, lambda n: list(ring)[-n:]):
                out.append((e["ear"], e["check"], round(top, 4), "hard", np.concatenate(ring), e.get("judge", 0), e["room"], e["person"], lis.waker.early, lis.waker.behind, e.get("words"), e["ok"], e.get("plain")))
            elif g.random() < 0.0012 and len(ring) == 25:
                out.append((-99.0, -99.0, round(top, 4), "random", np.concatenate(ring)))
    return k * 0.08 / 3600, looks / max(k, 1), out


if __name__ == "__main__":
    parquet, models, out, part = sys.argv[1], Path(sys.argv[2]).resolve(), Path(sys.argv[3]), sys.argv[4]
    import pyarrow.parquet as pq
    out.mkdir(parents=True, exist_ok=True)
    d, files = out.parent / "talk", []
    d.mkdir(exist_ok=True)
    for b in pq.ParquetFile(parquet).iter_batches(batch_size=4, columns=["audio"]):
        for x in b.column(0).to_pylist():
            whole, sr = soundfile.read(io.BytesIO(x["bytes"]), dtype="int16", always_2d=True)
            whole = whole[:, :1]
            if sr != 16000:                                                 # Earnings-22 comes in many rates
                from scipy.signal import resample_poly
                g = math.gcd(sr, 16000)
                whole, sr = resample_poly(whole.astype(np.float32), 16000 // g, sr // g, axis=0).clip(-32768, 32767).astype(np.int16), 16000
            for k in range(0, len(whole), 600 * sr):                         # a meeting: in pieces of 10 minutes, so that all processors have work
                p = d / f"{len(files):06d}.wav"
                soundfile.write(p, whole[k: k + 600 * sr, 0], sr)
                files.append(str(p))
    cpus, t0 = os.cpu_count() or 4, time.time()
    with ProcessPoolExecutor(cpus) as ex:
        res = list(ex.map(look, [(files[k::cpus], models) for k in range(cpus)]))
    hours, clips = sum(r[0] for r in res), [c for r in res for c in r[2]]
    hard = sorted([c for c in clips if c[3] == "hard"], key=lambda c: -c[0])
    keep = [c for c in hard if len(c[4]) == 32000][:HARD] + [c for c in clips if c[3] == "random"][:RANDOM]
    soundfile.write(out / f"talk-{part}.flac", np.concatenate([c[4] for c in keep]), 16000)
    looks = float(np.mean([r[1] for r in res]))
    (out / f"talk-{part}.json").write_text(json.dumps({"hours": hours, "looking": looks, "events": [[*c[:3], *c[5:]] for c in hard], "clips": [[c[0], c[3]] for c in keep]}))
    print(f"{hours:.2f} hours in {time.time() - t0:.0f} s; looking {looks:.1%} of the time; {len(hard)} moments; ear above 1, 2, 3, 4: {[sum(c[0] > m for c in hard) for m in (1, 2, 3, 4)]}")
