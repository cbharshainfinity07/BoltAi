r"""Which way of listening works best while others are talking? Every setting hears the same sounds.

    python -I tests/voice/noisy_test.py <condition> <out> <part> <of> [count]

Voices, sentences and background talk are not those of the hard voice test (like pick_test.py): the settings are chosen here and then tested
there, once. .github/workflows/noisy-test.yml runs it.
"""
import json, os, sys, time
from pathlib import Path

import numpy as np

sys.path[:0] = [str(Path(__file__).resolve().parent)]
import hard_test as H
import pick_test as P                                                          # its sentences, and other people in the background

TRY = {"before": dict(GO_ON=False, NOISY_LEAD=4, KEEP_AFTER=3),
       "go on": dict(GO_ON=True, NOISY_LEAD=4, KEEP_AFTER=3),
       "wider": dict(GO_ON=False, NOISY_LEAD=8, KEEP_AFTER=8),
       "both": dict(GO_ON=True, NOISY_LEAD=8, KEEP_AFTER=8),
       "both, a bit": dict(GO_ON=True, NOISY_LEAD=6, KEEP_AFTER=5)}


def main(cond, out, part, of, count=150):
    import bolt_agent as B
    from run_voice_tests import heard_score
    out.mkdir(parents=True, exist_ok=True)
    ms, hear, voices, rows, t0 = H.models(), H.listener(), H.Voices(), [], time.time()
    lis, oww = H.Listener(os.cpu_count() or 4), H.wake_model(ms)
    hear.follow(lis.waker.ear)
    speakers = np.random.default_rng(5).permutation(H.SPEAKERS)[400:]           # the exam has the first 150, pick_test.py the next 200
    for i in range(part, count, of):
        text = P.ASK[(i * 7 + 3) % len(P.ASK)]
        fr, hit, won = H.frames(H.make(voices, cond, text, int(speakers[i]), 130000 + i)), None, None
        oww.reset(); lis.waker.reset()
        for k, f in enumerate(fr):
            e = lis.feed(float(max(oww.predict(f).values())), lambda n: fr[max(0, k + 1 - n): k + 1])
            if e and e["ok"]:
                hit, won = k, e
                break
        doubt = bool(won) and won["kind"] == "maybe" and won["ear"] + won["check"] < B.DOUBT
        row = {"say": text, "woke": hit is not None, "heard": {}, "score": {}}
        for name, how in TRY.items():
            for k, v in how.items():
                setattr(B, k, v)
            row["heard"][name] = h = hear(fr, hit if hit is not None else int(2.3 * H.SR / H.FRAME), doubt)
            row["score"][name] = heard_score(text, h) if h else 0.0
        rows.append(row)
    (out / f"noisy-{cond}-{part}.json").write_text(json.dumps(rows), encoding="utf-8")
    print(f"{cond}: {len(rows)} in {time.time() - t0:.0f} s")
    for name in TRY:
        ok, none = sum(r["score"][name] >= .85 for r in rows), sum(not r["heard"][name].strip() for r in rows)
        print(f"  {name:12} right {ok}, nothing {none}, wrong {len(rows) - ok - none}")


if __name__ == "__main__":
    main(sys.argv[1], Path(sys.argv[2]), int(sys.argv[3]), int(sys.argv[4]), int((sys.argv[5:] or [150])[0]))
