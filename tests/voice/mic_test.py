"""Does Bolt cope with a microphone that comes and goes? agent/microphone.py with a pretend sound library, done in a second.

    python -I tests/voice/mic_test.py

tests/voice/mic_real.py does it with a real (virtual) sound card on GitHub's PCs.
"""
import sys
import types
from pathlib import Path

import numpy as np

sys.path[:0] = [str(Path(__file__).resolve().parents[2] / "agent")]


class Sound(types.ModuleType):
    """Like PortAudio: it knows the devices there were when it started, and a stream whose device is gone just stops."""
    def __init__(self):
        super().__init__("sounddevice")
        self.mics, self.outs, self.blocked, self.starts, self.live = 0, 1, False, 0, []
        self._initialize()

    def _initialize(self): self.known, self.known_outs, self.starts = self.mics, self.outs, self.starts + 1
    def _terminate(self): self.live.clear()
    def stop(self): pass
    def query_devices(self): return [{"max_output_channels": 0}] * self.known + [{"max_output_channels": 2}] * self.known_outs

    def InputStream(self, callback, blocksize, **_):
        if not self.known or not self.mics or self.blocked:
            raise RuntimeError("Error querying device -1")
        s = types.SimpleNamespace(start=lambda: self.live.append(s), abort=lambda: None, close=lambda: None, tick=lambda: callback(np.zeros((blocksize, 1), np.int16), blocksize, None, None))
        return s


S = sys.modules["sounddevice"] = Sound()
import microphone as M  # noqa: E402

clock = [0.0]
M.time = types.SimpleNamespace(monotonic=lambda: clock[0])
M.microphones, M.speakers = lambda: S.mics, lambda: S.outs


def fresh(mics: int):
    S.__init__(); S.mics = mics; S._initialize()
    said, got = [], []
    m = M.Microphone(16000, 1280, got.append, said.append, lambda *_: None)
    m.open()
    return m, said, got


def looks(m, n: int):
    for _ in range(n):
        clock[0] += M.LOOK
        if S.mics:
            for s in S.live: s.tick()
        m.look()


bad = 0


def check(what: str, got, want):
    global bad
    bad += got != want
    print("ok   " if got == want else "WRONG", what, "" if got == want else f"| {got}, not {want}")


m, said, got = fresh(1); n = S.starts; looks(m, 100)
check("a microphone that works is left alone", (said, S.starts - n, len(got)), ([True], 0, 100))

m, said, got = fresh(0); n = S.starts; looks(m, 100)
check("none there: it waits and doesn't touch the sound library", (said, S.starts - n), ([False], 0))
S.mics = 1; looks(m, 1); looks(m, 3)
check("plugged in: it listens at the next look", (said, len(got)), ([False, True], 3))

m, said, got = fresh(1); looks(m, 3); S.mics = 0; looks(m, 5)
check("pulled out: noticed", (said, m.stream), ([True, False], None))
S.mics = 1; got.clear(); looks(m, 4)
check("and back again", (said, len(got) >= 2), ([True, False, True], True))

m, said, got = fresh(1); S.live.clear(); looks(m, 5)
check("it went dead but it's still there (after sleep): opened again, the user hears nothing of it", (said, bool(S.live)), ([True], True))

m, said, got = fresh(1); S.blocked = True; S.live.clear(); n = S.starts; looks(m, 200)
check("blocked in Windows' settings: said once, tried less and less often", (said, 5 < S.starts - n < 20), ([True, False], True))
S.blocked = False; looks(m, 25)
check("allowed again: back within a minute or so", said, [True, False, True])

m, said, got = fresh(1); S.outs = 0; S._initialize(); m.open(); S.outs = 1; n = S.starts; looks(m, 4)
check("a PC without speakers gets some: replies have somewhere to go", (S.starts - n, m.no_speaker, m.stream is not None), (1, False, True))

print("all right" if not bad else f"{bad} wrong")
sys.exit(bool(bad))
