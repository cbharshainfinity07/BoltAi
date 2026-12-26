"""Whole, natural "Hey Bolt" calls in the voices of real people, to teach the ear (2026-12-26: it caught 97% of the computer voices, but under half
of the calls put together from real people's words).

    python -I tests/voice/borrow_voices.py <calls folder> <out> <part> <of>

The calls are computer voices (tests/voice/teach_more.py); kNN-VC (github.com/bshall/knn-vc, MIT) says them again out of small pieces of a real
person's speech, about half a minute of a reader of LibriSpeech (CC BY 4.0). Only for teaching: readers are numbers, and nothing of this ships.
"""
import io
import json
import sys
import time
from pathlib import Path

import numpy as np
import soundfile
import torch

sys.path.insert(0, str(Path(__file__).parent))
from teach_more import Far, at_16k  # noqa: E402

SITE = "https://huggingface.co/datasets/gilkeyio/librispeech-alignments/resolve/main/data/"
FILES = [f"{s}-{i:05d}-of-{n:05d}.parquet" for s, n in (("train_clean_100", 14), ("train_clean_360", 49), ("train_other_500", 66)) for i in range(n)]
EACH, MINUTES = 6, 75                                            # calls for every reader; stop after this long


def calls(folder: Path) -> list[np.ndarray]:
    out = []
    for j in sorted(folder.rglob("*.json")):
        for r in json.loads(j.read_text(encoding="utf-8")):
            if r.get("wake", 0) > .35 and r["text"].startswith("Hey Bolt"):
                a, sr = soundfile.read(j.parent / r["f"], dtype="float32")
                a = at_16k(a, sr)[: int((r["wake"] + .05) * 16000)]
                k = np.flatnonzero(np.abs(a) > .02 * np.abs(a).max())
                if .35 < (len(k) and (k[-1] - k[0]) / 16000) < 1.4:
                    a = a[k[0]: k[-1] + 1]
                    out.append(np.pad(a / np.abs(a).max() * .6, (4800, 4800)).astype(np.float32))
    return out


def main():
    import pyarrow.parquet as pq
    src, out, part, of = Path(sys.argv[1]), Path(sys.argv[2]), int(sys.argv[3]), int(sys.argv[4])
    out.mkdir(parents=True, exist_ok=True)
    said, g, t0 = calls(src), np.random.default_rng(100 + part), time.time()
    print(len(said), "calls to choose from", flush=True)
    torch.set_grad_enabled(False)
    vc = torch.hub.load("bshall/knn-vc", "knn_vc", prematched=True, trust_repo=True, pretrained=True, device="cpu")
    done, sounds, rows = set(), [], []
    for f in FILES[part::of]:
        q = pq.ParquetFile(io.BufferedReader(Far(SITE + f), 1 << 20))
        for k in range(q.num_row_groups):
            ids = q.read_row_group(k, columns=["id"]).column(0).to_pylist()
            people = {}
            for i, x in enumerate(ids):
                people.setdefault(x.split("-")[0], []).append(i)
            people = {p: v for p, v in people.items() if p not in done and len(v) >= 3}
            if not people:
                continue
            table = q.read_row_group(k, columns=["audio"])
            for p, v in people.items():
                if time.time() - t0 > MINUTES * 60:
                    break
                ref = []
                for i in v:
                    a, sr = soundfile.read(io.BytesIO(table.slice(i, 1).to_pylist()[0]["audio"]["bytes"]), dtype="float32")
                    ref.append(torch.from_numpy(at_16k(a, sr).astype(np.float32)))
                    if sum(map(len, ref)) > 30 * 16000:
                        break
                pool = vc.get_matching_set(ref, vad_trigger_level=0)
                for n in g.choice(len(said), EACH, replace=False):
                    y = vc.match(vc.get_features(torch.from_numpy(said[n])), pool, topk=4, tgt_loudness_db=None).numpy().reshape(-1)
                    y = y[4000: len(said[n]) - 3200]
                    sounds.append(np.clip(y / (np.abs(y).max() + 1e-6) * .8, -1, 1))
                    rows.append([f"libri{p}", len(y)])
                done.add(p)
            print(f, k, len(done), "readers", len(rows), "calls", round((time.time() - t0) / 60, 1), "min", flush=True)
            soundfile.write(out / f"borrowed-{part}.flac", (np.concatenate(sounds) * 32767).astype(np.int16), 16000)
            (out / f"borrowed-{part}.json").write_text(json.dumps(rows), encoding="utf-8")
            if time.time() - t0 > MINUTES * 60:
                return


if __name__ == "__main__":
    main()
