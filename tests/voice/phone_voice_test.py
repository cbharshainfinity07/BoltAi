r"""Tests talking to Bolt from a phone: does the PC write it down right, notice the end by itself, and answer with sound?

    agent\.venv\Scripts\python.exe -I tests\voice\phone_voice_test.py <out folder> [clear indian fast quiet noise music]

It starts the real bolt_agent.py and sends computer voices the way Bolt passes on a phone's sound: 8-bit pieces of a quarter second. Every third
sentence comes over "bad internet": nothing for a while, then several pieces at once.
"""
import base64, json, os, queue, subprocess, sys, threading, time, wave
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
AGENT = Path(os.environ.get("BOLT_AGENT_DIR") or HERE.parents[1] / "agent")
sys.path.insert(0, str(AGENT))

SAY = ["what time is it", "open downloads", "set the brightness to sixty percent", "play some relaxing music on youtube", "shut down the laptop",
       "tell me when my battery drops to fifteen percent", "what is the weather in hyderabad today", "make a folder called taxes in documents"]


def main(out: Path, kinds) -> int:
    from phone_voice import from_ulaw, to_ulaw
    from run_voice_tests import heard_score
    from spoken import OTHERS, VOICES, Speaker
    out.mkdir(parents=True, exist_ok=True)
    x = np.arange(-32768, 32768, dtype=np.int16)
    y = from_ulaw(to_ulaw(x)).astype(int)
    worst = float((np.abs(y - x.astype(int)) / np.maximum(np.abs(x.astype(int)), 256)).max())
    sp, jobs = Speaker(), []
    for kind in kinds:
        k, _, more = kind.partition("+")                                  # "noise+100": the same with other voices and another room
        for i, text in enumerate(SAY):
            wav, seed = out / f"phone-{kind}-{i}.wav", i + int(more or 0)
            sp.make(wav, text, k, seed, wake=False, voice=VOICES.get(k, OTHERS)[(seed + seed // 100) % len(VOICES.get(k, OTHERS))])
            with wave.open(str(wav)) as w:
                pcm = np.frombuffer(w.readframes(w.getnframes()), np.int16)
            if k in ("noise", "music"):                                   # the room goes on after the sentence, as loud as before
                room = sp._room(80000, seed + 7) if k == "noise" else sp._music(80000, seed + 7)
                tail = room / room.std() * pcm[-4000:].astype(float).std()
            else:
                tail = np.random.default_rng(3 + i).normal(0, 12, 64000)
            jobs.append((k, i, text, pcm, np.clip(tail, -32768, 32767).astype(np.int16)))
    del sp
    log = open(out / "phone-agent.log", "w", encoding="utf-8")
    p = subprocess.Popen([sys.executable, "-I", "-u", str(AGENT / "bolt_agent.py"), "--wake"], cwd=AGENT, text=True, encoding="utf-8", stdin=subprocess.PIPE,
                         stdout=subprocess.PIPE, stderr=log, env=os.environ | {"BOLT_TEST_MIC": str(out), "PYTHONIOENCODING": "utf-8", "HF_HUB_OFFLINE": "1"})
    q: "queue.Queue" = queue.Queue()

    def read():
        for line in p.stdout:
            m = json.loads(line)
            if m["t"] in ("ready", "wake") or m["t"].startswith("phone_"):
                q.put((time.monotonic(), m))
    threading.Thread(target=read, daemon=True).start()

    def wait(t, n=None, secs=30.0):
        end = time.monotonic() + secs
        while (left := end - time.monotonic()) > 0:
            try: at, m = q.get(timeout=left)
            except queue.Empty: break
            if m["t"] == t and (n is None or m["id"] == n):
                return at, m
        return None

    def tell(**m):
        p.stdin.write(json.dumps(m) + "\n"); p.stdin.flush()

    if not wait("ready", secs=180):
        sys.exit("the voice agent didn't start")
    time.sleep(10)
    results, n, good = [], 0, True

    def check(what, ok, more=""):
        nonlocal good
        good &= bool(ok)
        print("PASS" if ok else "FAIL", what, "" if ok else more, flush=True)

    check("8-bit sound stays close to the original", worst < .06, worst)
    room = np.random.default_rng(3)
    for k, i, text, pcm, tail in jobs:
        n += 1
        loud = np.flatnonzero(np.abs(pcm.astype(int)) > 0.15 * np.abs(pcm.astype(int)).max())
        said = (loud[-1] + 1) / 16000                                     # when the talking stopped
        b = to_ulaw(np.concatenate([pcm, tail]))
        t0, stop, heard, bad = time.monotonic(), None, None, i % 3 == 2
        for c in range(0, len(b), 4000):
            at = (c + 4000) / 16000
            if bad:
                at = np.ceil(at / 1.5) * 1.5                                # bad internet: 1.5 s of sound arrives at once
            time.sleep(max(0, t0 + at - time.monotonic()))
            tell(t="phone_audio", id=n, b=base64.b64encode(b[c:c + 4000]).decode())
            if not q.empty() and (got := wait("phone_stop", n, .01)):
                stop = got[0] - t0
                break
        if stop is None and (got := wait("phone_stop", n, 3)):
            stop = got[0] - t0
        got = wait("phone_heard", n)
        heard = got[1]["text"] if got else ""
        score = heard_score(text, heard)
        results.append({"kind": k, "say": text, "heard": heard, "score": score, "bad": bad, "after": None if stop is None else stop - said, "ms": got[1]["ms"] if got else None})
        print("PASS" if score >= .85 else "FAIL", f"[{k}{', bad internet' if bad else ''}]", text, "->", heard, f"(noticed the end after {stop - said:.1f} s, written down in {got[1]['ms']} ms)" if stop and got else "", flush=True)

    one = to_ulaw(jobs[0][3])
    n += 1
    for c in range(0, len(one), 4000): tell(t="phone_audio", id=n, b=base64.b64encode(one[c:c + 4000]).decode())
    tell(t="phone_end", id=n)
    got = wait("phone_heard", n, 15)
    check("tapping stop writes down what was said", got and heard_score(SAY[0], got[1]["text"]) >= .85, got)
    n += 1
    for c in range(0, len(one), 4000): tell(t="phone_audio", id=n, b=base64.b64encode(one[c:c + 4000]).decode())
    tell(t="phone_cancel", id=n)
    check("a cancelled sentence is dropped", wait("phone_heard", n, 4) is None)
    n += 1
    for _ in range(28): tell(t="phone_audio", id=n, b=base64.b64encode(to_ulaw(room.normal(0, 12, 4000).astype(np.int16))).decode())
    got = wait("phone_heard", n, 10)
    check("silence ends by itself with nothing heard", got and got[1]["text"] == "", got)
    n += 1
    t0 = time.monotonic()
    tell(t="phone_say", id=n, text="It's a quarter past five. Your battery is at seventy nine percent.", voice="af_heart")
    pieces, first = [], None
    while got := wait("phone_sound", n, 20):
        first = first or got[0] - t0
        if got[1]["last"]: break
        pieces.append((got[1]["rate"], base64.b64decode(got[1]["b"])))
    secs = sum(len(b) / r for r, b in pieces)
    check(f"the answer comes as sound ({secs:.1f} s of it, the first after {first or 0:.1f} s)", 2.5 < secs < 9 and all(len(b) <= 16000 for _, b in pieces), secs)
    (out / "answer.json").write_text(json.dumps(secs))
    with wave.open(str(out / "phone-answer.wav"), "wb") as w:
        w.setparams((1, 2, pieces[0][0] if pieces else 24000, 0, "NONE", "")); w.writeframes(b"".join(from_ulaw(b).tobytes() for _, b in pieces))
    tell(t="quit")
    try: p.wait(10)
    except subprocess.TimeoutExpired: p.kill()
    ok = sum(r["score"] >= .85 for r in results)
    ends = sorted(r["after"] for r in results if r["after"] is not None and not r["bad"] and r["kind"] not in ("noise", "music"))      # there the last word can't be found by loudness
    print(f"::notice title=Phone voice::{ok}/{len(results)} heard right" + (f"; the end noticed {ends[len(ends) // 2]:.1f} s after the last word (middle value)" if ends else ""))
    (out / "phone-voice.json").write_text(json.dumps(results, indent=1), encoding="utf-8")
    return 0 if good and ok >= .9 * len(results) else 1


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.exit(main(Path(sys.argv[1]).resolve(), sys.argv[2:] or ["clear", "indian", "fast", "quiet", "noise", "music"]))
