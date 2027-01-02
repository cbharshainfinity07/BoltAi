"""A PC too slow for the natural voice must not stay silent: a Windows voice speaks instead. No model and no sound needed.   python -I tests/voice/slow_voice_test.py"""
import contextlib, importlib.util, sys, threading, time, types
from pathlib import Path

AGENT = Path(__file__).resolve().parents[2] / "agent"
sys.path.insert(0, str(AGENT))
import numpy as np

spec = importlib.util.spec_from_file_location("bolt_agent", AGENT / "bolt_agent.py")
B = importlib.util.module_from_spec(spec); spec.loader.exec_module(B)
sent, played, asked, wrong = [], [], [], []
B.send = lambda **m: sent.append(m); B.log = lambda *a: None
import microphone
microphone.speaker = lambda: None


class Out:
    def __init__(self, **k): pass
    def __enter__(self): return self
    def __exit__(self, *a): pass
    def write(self, block): played.append(len(block))


B.sd = types.SimpleNamespace(OutputStream=Out)


def agent(takes):
    ag = B.Agent.__new__(B.Agent); ag.cancel, ag.speaking, ag.natural_loaded, ag.natural_lock = threading.Event(), threading.Event(), threading.Event(), threading.Lock()
    ag.natural_loaded.set(); ag.natural_ok, ag.mic, ag.PATIENCE, ag.PER_WORD, ag.used = True, types.SimpleNamespace(sound=contextlib.nullcontext()), .15, .01, 0
    def speak(s, voice):
        asked.append(s); time.sleep(ag.takes); return np.ones(2400, np.int16)
    ag.takes, ag.natural = takes, types.SimpleNamespace(speak=speak, sentences=lambda t: [x for x in t.split(". ") if x])
    return ag


def says(ag, text="It's noon. And warm"):
    sent.clear(); played.clear(); asked.clear(); t = time.perf_counter(); ag._say(None, text, "")
    return [m.get("failed", False) for m in sent if m["t"] == "spoken"], bool(played), len(asked), time.perf_counter() - t


def check(what, ok):
    if not ok: wrong.append(what); print("WRONG:", what)


n = 0
ag = agent(.01); r = says(ag); check("a normal PC speaks both sentences", r[0] == [False] and r[1] and r[2] == 2); n += 1
ag.takes = .6; r = says(ag); check("too slow: told once that a Windows voice must speak, nothing played", r[0] == [True] and not r[1] and r[3] < .5); n += 1
ag.takes = .01; time.sleep(.7); r = says(ag); check("only a busy moment: the natural voice is back", r[0] == [False] and ag.voice_slow == 0); n += 1
ag.takes = .6; says(ag); says(ag); r = says(ag); check("twice in a row: the third time it isn't even asked", r[0] == [True] and r[2] == 0 and r[3] < .05); n += 1
ag.voice_tried -= ag.VOICE_REST; ag.takes = .01; time.sleep(.7); r = says(ag); check("half an hour later it's tried again", r[0] == [False] and r[1]); n += 1
ag.natural = None; r = says(ag); check("no natural voice at all", r[0] == [True]); n += 1
print(f"{n - len(wrong)} of {n} right"); sys.exit(1 if wrong else 0)
