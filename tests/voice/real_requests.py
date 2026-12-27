r"""Does Bolt write down right what real people ask? Commands that people spoke to a home assistant (SLURP), by speakers nobody taught Bolt with.

    python -I tests/voice/real_requests.py get <folder> [count] [rest]   fetches them (once; the workflow keeps them); rest: all the others, to
                                                                         choose settings with, so that the exam stays an exam
    python -I tests/voice/real_requests.py run <folder> <out> <part> <of> [votes]

.github/workflows/real-requests.yml runs it. Computer voices made Bolt's hearing look better than it is (docs/DEVLOG.md, 2026-12-26), so this one has none.
SLURP: Bastianelli and others, 2020; the words are CC BY 4.0, the sound CC BY-NC 4.0. Only used for this check, not passed on.
"""
import io, json, os, sys, tarfile, time, urllib.request, zlib
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1] / "agent")]
import numpy as np
import hard_test as H

ROOMS = {"as it is": None, "people 5 dB": ("people", 5), "noise 5 dB": ("rumble", 5)}


def get(out: Path, count: int, rest: bool = False):
    import soundfile
    import teach_more as M
    out.mkdir(parents=True, exist_ok=True)
    who = {f: m.get("usrid", "?") for x in json.loads(M.slurp_file("metadata.json")).values() for f, m in x["recordings"].items()}
    want = {}
    for x in M.slurp_lines("test") + M.slurp_lines("devel"):                    # sentences that aren't in the teaching part either
        for m in x["recordings"]:
            f, p = m["file"], f"slurp{who.get(m['file'], '?')}"
            if m.get("status") == "correct" and zlib.crc32(p.encode()) % 10 == 0 and 2 <= len(x["sentence"].split()) <= 14:
                want[f] = (x["sentence"], p)
    keep = sorted(want, key=lambda f: zlib.crc32(f"3{f}".encode()))
    exam = set([f for f in keep if "headset" in f][: count // 2] + [f for f in keep if "headset" not in f][: count // 2])
    keep = set(keep) - exam if rest else exam
    print(len(want), "recordings by", len({p for _, p in want.values()}), "people nobody was taught with;", len(keep), "chosen", flush=True)
    rows = []
    with urllib.request.urlopen("https://zenodo.org/records/4274930/files/slurp_real.tar.gz?download=1", timeout=300) as web, tarfile.open(fileobj=web, mode="r|gz") as t:
        for m in t:
            f = m.name.rsplit("/", 1)[-1]
            if f in keep:
                a, sr = soundfile.read(io.BytesIO(t.extractfile(m).read()), dtype="float32")
                a = M.at_16k(a, sr)
                if .5 < len(a) / H.SR < 14 and np.abs(a).max() > .003:
                    soundfile.write(out / f, np.clip(a / np.abs(a).max() * .5, -1, 1), H.SR)
                    rows.append({"f": f, "say": want[f][0], "who": want[f][1], "near": "headset" in f})
    rows.sort(key=lambda r: r["f"])
    (out / "real.json").write_text(json.dumps(rows), encoding="utf-8")
    print(len(rows), "recordings by", len({r["who"] for r in rows}), "people")


def vote(ag, pcm) -> dict:
    """What each speech model makes of it alone, and what the choice between them is made from (two_minds.choose)."""
    out = {"loud": bool(ag.cleaner and ag.cleaner.noisy(pcm))}
    if out["loud"]:
        out["raw"] = opinions(ag, pcm, True)                                    # the same without taking the other voices out: does that still help?
        pcm = ag.cleaner(pcm)
    return out | opinions(ag, pcm, out["loud"])


def opinions(ag, pcm, loud) -> dict:
    import two_minds as T
    out = {"vote": {}, "parakeet": [], "whisper": ag.whisper_alone(pcm), "sure": round(float(getattr(ag, "sure", 0)), 3)}
    out["guesses"] = getattr(ag, "guesses", [])
    if ag.parakeet and len(T.speech_only(pcm)):
        e = ag.parakeet.listen(pcm)
        fast = [t for t, _ in ag.parakeet.write(e, 5) if t][:1]
        out["parakeet"] = [[t, round(float(p), 2)] for t, p in zip(fast, ag.parakeet.likely(e, fast))]
        out["now"], out["how"] = T.understand(ag.whisper, ag.parakeet, pcm, ag.prompt(), loud, out["vote"])
    return out


def run(src: Path, out: Path, part: int, of: int, votes: bool = False):
    import re, soundfile
    from run_voice_tests import real_score
    from bolt_agent import without_wake
    out.mkdir(parents=True, exist_ok=True)
    rows, res = json.loads((src / "real.json").read_text(encoding="utf-8")), []
    hear = H.listener()
    ag, t0 = hear.agent, time.time()
    load = lambda r: soundfile.read(src / r["f"], dtype="float32")[0]
    voiced = lambda a: a[np.abs(a) > .05 * np.abs(a).max()].std()
    for i in range(part, len(rows), of):
        r, x = rows[i], load(rows[i])
        x = np.concatenate([np.zeros(int(.4 * H.SR), np.float32), x, np.zeros(int(.6 * H.SR), np.float32)])
        for room, noise in ROOMS.items():
            g = np.random.default_rng(1000 + i)
            a = x + g.normal(0, .0005, len(x)).astype(np.float32)
            if noise and noise[0] == "people":                                      # three others of them, asking at the same time
                b = np.zeros(len(x), np.float32)
                for k in g.choice([k for k in range(len(rows)) if rows[k]["who"] != r["who"]], 3, replace=False):
                    y = load(rows[int(k)])
                    b += np.roll(np.resize(y, len(x)), int(g.integers(len(x)))) / voiced(y)
            elif noise:
                b = H.background(noise[0], len(x), g, None).astype(np.float32)
            if noise:
                a = x + b / b.std() * voiced(x) / 10 ** (noise[1] / 20)
            a = (np.clip(a / max(1., np.abs(a).max()), -1, 1) * 32767).astype(np.int16).astype(np.float32) / 32768
            t, v = time.perf_counter(), vote(ag, a) if votes else {}
            ag.unsure = False
            text = v.get("now", v["whisper"]) if votes else ag.transcribe(a)
            guess = bool(ag.unsure) and not (votes and "now" in v)                    # Bolt says "I didn't catch that" to these (bolt_agent.py)
            text = ag.known_command(a, text) if text else ""
            res.append({"i": i, "who": r["who"], "near": r["near"], "room": room, "say": r["say"], "heard": text, "guess": guess, "sure": round(float(getattr(ag, "sure", 0)), 3), "ms": round((time.perf_counter() - t) * 1000),
                        "score": real_score(r["say"], without_wake(text)) if text else 0.0} | v)
    (out / f"real-{part}.json").write_text(json.dumps(res), encoding="utf-8")
    print(len(res), "in", round(time.time() - t0), "s")
    for room in ROOMS:
        s = [r["score"] for r in res if r["room"] == room]
        print(f"{room}: every word right {np.mean([v == 1 for v in s]):.0%}, nearly {np.mean([v >= .85 for v in s]):.0%}, words right {np.mean(s):.1%}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if sys.argv[1] == "get":
        get(Path(sys.argv[2]).resolve(), int(sys.argv[3]) if len(sys.argv) > 3 else 480, "rest" in sys.argv)
    else:
        run(Path(sys.argv[2]).resolve(), Path(sys.argv[3]).resolve(), int(sys.argv[4]), int(sys.argv[5]), "votes" in sys.argv)
