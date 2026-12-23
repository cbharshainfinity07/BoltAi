r"""Which model should do the strict check: did somebody really say "Hey Bolt"?

    python -I tests/voice/check_test.py wake <condition> <out> <taught model>       the hard voice test's recordings
    python -I tests/voice/check_test.py talk <meetings .parquet> <out> <taught model>

Every sound the second ear lets through is judged by Whisper base (as Bolt does now) and by the taught small model, which Bolt has in
memory anyway to write requests down. Talk: the AMI meetings (CC BY 4.0), four people chatting, recorded by one microphone on the table:
nearer to a laptop in a living room than the hard test's people reading aloud. The taught model as it is can't do it: it never learned from sounds without "Hey Bolt", and hears it in everything (2026-12-23).
"-" instead of the taught model measures Bolt as it is. The scores are written down, and the sounds with them, so
that a rule can be chosen on one half of the meetings and tested on the other. .github/workflows/check-test.yml runs it.
"""
import collections, io, json, os, sys, time
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1] / "agent")]
import hard_test as H


class Both:
    def __init__(self, taught, threads):
        self.lis = H.Listener(threads)
        self.checks = {"base": self.lis.checker}
        if taught != "-":                                                      # it learned on windows of 10 s
            from faster_whisper import WhisperModel
            from wake_check import WakeCheck
            self.checks["taught10"] = WakeCheck(WhisperModel(taught, device="cpu", compute_type="int8", cpu_threads=threads), 1000)

    def feed(self, top, get):
        sound = lambda n: np.concatenate(get(n)).astype(np.float32) / 32768
        kind, ear = self.lis.waker.feed(top, lambda: sound(25))
        if not kind:
            return None
        e, some = {"kind": kind, "ear": round(ear, 2)}, self.lis.waker.moments(sound(25))
        for name, c in self.checks.items():
            t = time.perf_counter()
            e[name] = round(max(map(c.score, some)), 2)
            e[name + " ms"] = round((time.perf_counter() - t) * 1000 / len(some))
        return e


def wake(cond, out, taught, count=150):
    both, oww, rows = Both(taught, os.cpu_count() or 4), H.wake_model(H.models()), []
    speakers = np.random.default_rng(5).permutation(H.SPEAKERS)[:count]
    for i, sp in enumerate(speakers):
        fr, events = H.frames(H.clip(None, cond, i, int(sp), "")), []
        oww.reset(), both.lis.waker.reset()
        for k, f in enumerate(fr):
            if e := both.feed(float(max(oww.predict(f).values())), lambda n: fr[max(0, k + 1 - n): k + 1]):
                events.append(e | {"at": k})
        rows.append({"cond": cond, "i": i, "events": events})
    (out / f"check-wake-{cond}.json").write_text(json.dumps(rows), encoding="utf-8")
    print(cond, len(rows), "sounds,", sum(bool(r["events"]) for r in rows), "noticed;", rows[0])


def _talk(args):
    import soundfile
    files, taught = args
    both, oww, ring, events, sounds, k = Both(taught, 1), H.wake_model(H.models()), collections.deque(maxlen=25), [], [], 0
    for f in files:
        a, sr = soundfile.read(f, dtype="int16")
        assert sr == H.SR and a.ndim == 1, (sr, a.shape)
        for fr in H.frames(a):
            ring.append(fr)
            k += 1
            if (e := both.feed(float(max(oww.predict(fr).values())), lambda n: list(ring)[-n:])):
                events.append(e | {"file": Path(f).stem, "t": round(k * H.FRAME / H.SR, 1)})
                sounds.append(np.concatenate(list(ring)))
    return k * H.FRAME / H.SR, events, sounds


def talk(parquet, out, taught):
    import pyarrow.parquet as pq, soundfile
    tmp, files, t0 = Path("meetings"), [], time.time()
    tmp.mkdir(exist_ok=True)
    table = pq.ParquetFile(parquet)
    for b in table.iter_batches(batch_size=1, columns=["audio"]):
        a, sr = soundfile.read(io.BytesIO(b.column(0)[0].as_py()["bytes"]), dtype="float32")
        a = a if a.ndim == 1 else a.mean(1)
        for p in range(0, len(a), sr * 600):                                   # pieces of 10 minutes, so that all processors have work
            f = tmp / f"m{len(files):04d}.wav"
            soundfile.write(f, a[p: p + sr * 600], sr, subtype="PCM_16")
            files.append(str(f))
    n = os.cpu_count() or 4
    with ProcessPoolExecutor(n) as ex:
        res = list(ex.map(_talk, [(files[j::n], taught) for j in range(n)]))
    hours, events = sum(r[0] for r in res) / 3600, [e for r in res for e in r[1]]
    name = Path(parquet).stem
    (out / f"check-talk-{name}.json").write_text(json.dumps({"set": name, "hours": hours, "events": events}), encoding="utf-8")
    if sounds := [s for r in res for s in r[2]]:
        np.savez_compressed(out / f"check-talk-{name}.npz", *sounds)
    print(f"{hours:.1f} hours of meetings in {time.time() - t0:.0f} s, {len(events)} sounds got past the second ear;",
          sum(e["ear"] >= 3.5 or e["ear"] + e["base"] >= -11 for e in events), "would wake Bolt now")


if __name__ == "__main__":
    what, src, out, taught = sys.argv[1], sys.argv[2], Path(sys.argv[3]), sys.argv[4]
    out.mkdir(parents=True, exist_ok=True)
    (wake if what == "wake" else talk)(src, out, taught)
