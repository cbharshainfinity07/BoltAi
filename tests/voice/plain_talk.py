"""What the plain speech model (WakeCheck.plain) says about the moments mine_talk.py saved, for recordings that were gone through before it was asked.

    python -I tests/voice/plain_talk.py <folder with talk-*.json and .flac> <out folder>
"""
import json, os, sys
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np, soundfile

AGENT = Path(__file__).resolve().parents[2] / "agent"
sys.path.insert(0, str(AGENT))


def one(args):
    f, out = args
    from wake_check import WakeCheck
    check = one.__dict__.setdefault("check", None) or WakeCheck.load(AGENT / "models", 1); one.check = check
    z = json.loads(f.read_text()); sound = soundfile.read(f.with_suffix(".flac"), dtype="float32")[0]
    hard = [i for i, c in enumerate(z["clips"]) if c[1] == "hard"]
    for e, i in zip(sorted(z["events"], key=lambda e: -e[0]), hard):          # the clips are in this order; the last few may have none
        assert abs(z["clips"][i][0] - e[0]) < 1e-6
        del e[10:]; e.append(round(check.plain(sound[i * 32000: (i + 1) * 32000]), 2))
    (out / f.name).write_text(json.dumps({"hours": z["hours"], "events": z["events"]}))
    return len(hard)


if __name__ == "__main__":
    files, out = sorted(Path(sys.argv[1]).rglob("talk-*.json")), Path(sys.argv[2]); out.mkdir(parents=True, exist_ok=True)
    with ProcessPoolExecutor(os.cpu_count()) as ex:
        print(len(files), "recordings,", sum(ex.map(one, [(f, out) for f in files])), "moments")
