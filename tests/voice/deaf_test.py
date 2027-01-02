"""Bolt must still hear "Hey Bolt" after every request, whatever happened in it. No model needed.   python -I tests/voice/deaf_test.py [other bolt_agent.py]

0.2.2 went deaf on 2026-12-28: when two versions of a request were close, transcribe() left a list where the wake check keeps its own notes, and
the thread that listens died on the next sound."""
import collections, importlib.util, queue, sys, threading, time, types
from pathlib import Path

AGENT = Path(__file__).resolve().parents[2] / "agent"
sys.path.insert(0, str(AGENT))
import numpy as np

spec = importlib.util.spec_from_file_location("bolt_agent", sys.argv[1] if len(sys.argv) > 1 else AGENT / "bolt_agent.py")
B = importlib.util.module_from_spec(spec); spec.loader.exec_module(B)
B.log = lambda *a: logged.append(" ".join(map(str, a)))
logged, wrong = [], []


def agent(fail_at=None):
    ag, n = B.Agent.__new__(B.Agent), [0]
    def feed(top, sound):
        n[0] += 1
        if n[0] == fail_at:
            raise ValueError("a bad frame")
        return ("sure", 9.0) if top > .5 else (None, 0.0)
    ag.waker = types.SimpleNamespace(feed=feed, surely=lambda *a: True, STILL_ROOM=0, PERSON=0, reset=lambda: None, turned_down=lambda: None)
    ag.oww = types.SimpleNamespace(predict=lambda f: {"hey": float(f[0]) / 100}, reset=lambda: None)
    ag.vad = lambda x: np.zeros((8, 1), np.float32)
    ag.frames, ag.heard_q, ag.recent, ag.mode = queue.Queue(), queue.Queue(), collections.deque(maxlen=25), "wake"
    ag.lock, ag.cancel, ag.speaking = threading.Lock(), threading.Event(), threading.Event()
    ag.woke = threading.Event(); ag._wake = lambda *a, **k: ag.woke.set()
    ag.cleaner, ag.parakeet, ag.whisper, ag.prompt = None, object(), None, lambda: ""
    return ag


def hears(ag) -> bool:
    """Ten quiet frames, then the wake word: does the thread that listens notice?"""
    t = threading.Thread(target=ag.audio_loop, daemon=True); t.start()
    for v in [0] * 10 + [99]:
        ag.frames.put(np.full(1280, v, np.int16))
    ok = ag.woke.wait(2); ag.frames.put(None); t.join(5)
    return ok


def after_request(close):
    import two_minds
    def understand(w, p, pcm, prompt, loud, maybe=None):
        maybe.extend(close); return "who is that", "a close choice"
    two_minds.understand = understand
    ag = agent(); ag.transcribe(np.zeros(16000, np.float32))
    return ag


if __name__ == "__main__":
    threading.excepthook = lambda a: logged.append(f"{a.exc_type.__name__}: {a.exc_value}")
    checks = {"nothing happened": agent, "a clear request": lambda: after_request([]), "a close request": lambda: after_request(["who was that"]), "one bad frame": lambda: agent(fail_at=3)}
    for name, make in checks.items():
        logged.clear()
        if not hears(make()) or name != "one bad frame" and any("rror" in x for x in logged):
            wrong.append(name); print(f"DEAF after: {name}", logged[-1:])
    import wake_check                       # a noise with the fan loud (2027-01-01: ear 1.1, room 0.0094, person 0.09) is nobody; a voice in the same room is a call
    for name, person, should in ("a noise, loud fan", .09, False), ("a voice, loud fan", .68, True):
        ag = agent(); ag.waker = wake_check.Waker(None, every=1) if hasattr(wake_check, "Waker") else ag.waker; ag.waker.feed = lambda top, sound: ("sure", 1.1) if top > .5 else (None, 0.0)
        wake_check.person_heard, wake_check.room_level = (lambda vad, x, p=person: p), (lambda x: .0094); checks[name] = None
        if hears(ag) != should:
            wrong.append(name); print(f"WRONG: {name}")
    # with the judge, ear, judge and the words decide together: television music made the ear "sure" (2.6) of nothing at all. The strict check is never
    # asked, and the plain speech model (plain) only where it can change the answer: None means it must not be asked
    for name, ear, judge, said, plain, should in (("television, the ear sure", 2.6, -2.0, -17.0, None, False), ("a call the judge hears", .2, 8.0, -9.0, None, True),
                                                  ("a call only the ear hears well", 8.5, None, None, None, True), ("a doubtful call, and plain words fit worse", 1.0, 1.0, -8.0, -6.0, True),
                                                  ("\"okay, folks\"", 1.0, 1.0, -8.0, -14.0, False),
                                                  ("slow PC: the ear fairly sure", 4.5, None, None, None, True), ("slow PC: a doubtful call", 1.0, 1.0, -8.0, None, True), ("slow PC: television", 2.6, -2.0, -17.0, None, False)):
        ag = agent(); ag.waker = wake_check.Waker(None, every=1); ag.waker.judged = True; ag.waker.slow = 3 if name.startswith("slow") else 0; ag.waker.feed = lambda top, sound, e=ear: ("sure" if e >= 1 else "maybe", e) if top > .5 else (None, 0.0)
        never = lambda *a, n=name: logged.append(f"error: {n} asked somebody it needn't")
        ag.judge = types.SimpleNamespace(scores=never if judge is None else lambda sounds, j=judge, s=said: (j, s)); ag.checker = types.SimpleNamespace(score=never, plain=never if plain is None else lambda x, v=plain: v)
        wake_check.person_heard, wake_check.room_level = (lambda vad, x: .9), (lambda x: .03); checks[name] = None; logged.clear()
        put = ag.frames; t = threading.Thread(target=ag.audio_loop, daemon=True); t.start()
        for v in [0] * 10 + [99]: put.put(np.full(1280, v, np.int16))
        for _ in range(20): time.sleep(.02); put.put(np.zeros(1280, np.int16))
        ok = ag.woke.wait(.3); put.put(None); t.join(5)
        if ok != should or any("error" in x for x in logged):
            wrong.append(name); print(f"WRONG: {name}", logged[-1:])
    print(f"{len(checks) - len(wrong)} of {len(checks)} right"); sys.exit(bool(wrong))
