"""When does Bolt stop listening? Its own _listen, with made-up sounds: no microphone, no speech models, done in a second.

    python -I tests/voice/listen_test.py

The new ear wakes while "Bolt" is still being said. That rest of the word was taken for the request, so "Hey Bolt" ... "what time is it"
with a moment between them came out as "Hey Bolt," (2026-12-27).
"""
import queue
import sys
import threading
import types
from pathlib import Path

import numpy as np

AGENT = Path(__file__).resolve().parents[2] / "agent"
sys.path[:0] = [str(AGENT)]
for m in ("sounddevice", "soundfile"):
    sys.modules.setdefault(m, types.ModuleType(m))
import bolt_agent as B  # noqa: E402

WAKE, ASK, OTHER, STRANGER = .2, .3, .1, .4                                    # how loud a frame is says what it is
frame = lambda v: np.full(B.FRAME, int(v * 32768), np.int16)


def agent(loud: bool):
    """Bolt's listener with ears that only know those three sounds."""
    a, got, wrote = B.Agent.__new__(B.Agent), {}, []
    B.log, B.CHIME = lambda *_: None, None
    B.sd.play = lambda *_, **__: None
    B.send = lambda **m: got.update(m) if m.get("t") in ("heard", "notme", "error") else None
    is_ = lambda x, v: abs(float(np.abs(x).max(initial=0)) - v) < .02
    a._is_speech = lambda heard: not is_(heard[-1], 0) and not is_(heard[-1], OTHER)

    def transcribe(pcm):
        f = [x for x in np.asarray(pcm)[: len(pcm) // B.FRAME * B.FRAME].reshape(-1, B.FRAME)]
        ask = "what time is it?" if sum(is_(x, ASK) for x in f) > 4 else "stop." if any(is_(x, ASK) for x in f) else ""
        text = ("Hey Bolt, " if any(is_(x, WAKE) for x in f) else "") + ask
        wrote.append(text)
        return text.strip()
    a.transcribe, a.known_command = transcribe, lambda pcm, text: text
    a.vad = lambda x: np.full(len(x) // 512, .9) * (np.abs(x[: len(x) // 512 * 512].reshape(-1, 512)).max(1) > .15)
    a.mic = types.SimpleNamespace(sound=threading.RLock())
    a.lock, a.words, a._rest, a.doubt = threading.Lock(), threading.Lock(), lambda: None, False
    a.mode, a.cancel, a.heard_q = "listen", threading.Event(), queue.Queue()
    if loud:
        a.follower = types.SimpleNamespace(start=lambda x: 10., talking=lambda x: 1., quiet_now=lambda x: 10.)
    return a, got, wrote


def hear(rest: int, pause: float, ask: int, loud=False) -> tuple[str, int]:
    """rest: frames of "Bolt" still to come when Bolt wakes; pause: seconds before the request; ask: frames of it."""
    a, got, wrote = agent(loud)
    room = OTHER if loud else 0
    for f in [WAKE] * rest + [room] * round(pause / .08) + [ASK] * ask + [room] * 100:
        a.heard_q.put(frame(f))
    a._listen([frame(room)] * 12 + [frame(WAKE)] * 7)
    return got.get("text", "?"), len(wrote)


CASES = [                                                        # rest of "Bolt", pause, request, what Bolt should hear, times it may write
    ("woke early, then a pause", 5, 1.5, 12, "what time is it?", 2),
    ("woke early, a long pause", 5, 4.0, 12, "what time is it?", 2),
    ("woke very early, slow voice", 9, 1.0, 12, "what time is it?", 2),
    ("woke at the end, then a pause", 1, 1.5, 12, "what time is it?", 2),
    ("no pause", 5, 0, 12, "what time is it?", 1),
    ("a short pause", 5, .4, 12, "what time is it?", 1),
    ("one word, no pause", 5, 0, 3, "stop.", 1),
    ("one word after a pause", 5, 1.2, 4, "stop.", 2),
    ("only Hey Bolt", 5, 0, 0, "", 2),
    ("woke late, only Hey Bolt", 0, 0, 0, "", 2),
]



def stranger() -> list[str]:
    """A noisy room: somebody else sounds like the user for a moment, before the user says anything. Bolt used to give up there (2026-12-31)."""
    a, got, _ = agent(True)
    for f in [WAKE] * 5 + [OTHER] * 12 + [STRANGER] * 5 + [OTHER] * 14 + [ASK] * 12 + [OTHER] * 100:
        a.heard_q.put(frame(f))
    a._listen([frame(OTHER)] * 12 + [frame(WAKE)] * 7)
    heard = got.get("text", "?")
    a, got, _ = agent(True)                                      # and when it never ends, Bolt does stop
    for f in ([STRANGER] * 5 + [OTHER] * 12) * 60:
        a.heard_q.put(frame(f))
    a._listen([frame(OTHER)] * 12 + [frame(WAKE)] * 7)
    return [heard, got.get("text", "?"), "stopped" if a.heard_q.qsize() > 500 else "went on for too long"]


if __name__ == "__main__":
    bad = 0
    for loud in (False, True):
        for name, rest, pause, ask, want, most in CASES:
            text, times = hear(rest, pause, ask, loud)
            ok = text == want and times <= most
            bad += not ok
            print("ok   " if ok else "WRONG", "loud" if loud else "calm", "|", name, "|", repr(text), "| wrote it down", times, "times")
    ok = (got := stranger()) == ["what time is it?", "", "stopped"]
    bad += not ok
    print("ok   " if ok else "WRONG", "loud | somebody else first |", got)
    print(f"{2 * len(CASES) + 1 - bad} of {2 * len(CASES) + 1} right")
    sys.exit(bool(bad))
