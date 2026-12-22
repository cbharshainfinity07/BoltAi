r"""Finds real talk that fools Bolt's second ear, to train it better.

    python -I tests/voice/mine_talk.py <LibriSpeech train .tar.gz> <head.onnx> <out> <part> <parts>

.github/workflows/mine-talk.yml runs it on GitHub's free PCs, on LibriSpeech TRAINING speakers (CC BY 4.0). The hard voice test
uses the dev and test speakers, which are other people, so it stays fair. Keeps 2 s sounds: the ones it was most wrong about,
and some at random.
"""
import io, json, os, sys, tarfile, time
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "agent"))
import numpy as np
import soundfile

HOP, HARD, RANDOM = int(0.24 * 16000), 900, 450


def look(args):
    files, head = args
    from ear import SIZE, Ear
    from faster_whisper import WhisperModel
    ear = Ear(WhisperModel(str(ROOT / "agent/models/whisper-base"), device="cpu", compute_type="int8", cpu_threads=1), Path(head))
    g, out, hours, counts = np.random.default_rng(len(files)), [], 0.0, np.zeros(8, int)
    for f in files:
        a = soundfile.read(f, dtype="float32")[0]
        hours += len(a) / 16000 / 3600
        ends = list(range(SIZE, len(a), HOP))
        s = np.concatenate([ear.scores([a[e - SIZE:e] for e in ends[i:i + 16]]) for i in range(0, len(ends), 16)]) if ends else np.zeros(0)
        counts += [(s > t).sum() for t in (-4, -2, 0, 1, 2, 3, 4, 6)]
        if len(s):
            k = int(s.argmax())                              # at most one hard one from each recording
            out.append((float(s[k]), "hard", (a[ends[k] - SIZE:ends[k]] * 32767).astype(np.int16)))
        if len(s) and g.random() < 3 * RANDOM / 28000 * 8:
            k = int(g.integers(len(s)))
            out.append((float(s[k]), "random", (a[ends[k] - SIZE:ends[k]] * 32767).astype(np.int16)))
        if len(out) > 4000:
            out = sorted([o for o in out if o[1] == "hard"], key=lambda o: -o[0])[:HARD] + [o for o in out if o[1] == "random"]
    return hours, counts, out


if __name__ == "__main__":
    archive, head, out, part, parts = sys.argv[1], sys.argv[2], Path(sys.argv[3]), int(sys.argv[4]), int(sys.argv[5])
    out.mkdir(parents=True, exist_ok=True)
    d, files, n = out.parent / "talk", [], 0
    d.mkdir(exist_ok=True)
    with tarfile.open(archive, "r|gz") as t:
        for m in t:
            if m.name.endswith(".flac"):
                n += 1
                if n % parts == part:
                    p = d / Path(m.name).name
                    p.write_bytes(t.extractfile(m).read())
                    files.append(str(p))
    cpus, t0 = os.cpu_count() or 4, time.time()
    with ProcessPoolExecutor(cpus) as ex:
        res = list(ex.map(look, [(files[k::cpus], head) for k in range(cpus)]))
    clips = [c for r in res for c in r[2]]
    keep = sorted([c for c in clips if c[1] == "hard"], key=lambda c: -c[0])[:HARD] + [c for c in clips if c[1] == "random"][:RANDOM]
    soundfile.write(out / f"talk-{part}.flac", np.concatenate([c[2] for c in keep]), 16000)
    hours, counts = sum(r[0] for r in res), sum(r[1] for r in res)
    (out / f"talk-{part}.json").write_text(json.dumps({"hours": hours, "above": counts.tolist(), "clips": [[c[0], c[1]] for c in keep]}))
    print(f"{hours:.2f} hours in {time.time() - t0:.0f} s; 2 s sounds scoring above -4, -2, 0, 1, 2, 3, 4, 6: {counts.tolist()}")
