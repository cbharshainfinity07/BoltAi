r"""Which speech model understands Bolt's users best? Same sounds for all, new sentences, and voices that are not in the hard voice test.

    python -I tests/voice/stt_race.py <engine> <out> [clips for each condition]
    python -I tests/voice/stt_race.py record:<condition> <out> [clips]      only saves what Bolt records, to work on elsewhere
    python -I tests/voice/stt_race.py opinions:<condition>[:<part>:<of>] <out> [clips]      what both models think of every version, to choose two_minds.py's marks

.github/workflows/stt-race.yml runs it on GitHub's free PCs. Every engine gets exactly what Bolt records after waking (Agent._listen,
with the user's voice followed), so only the understanding differs.
"""
import json, os, sys, time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import hard_test as H
import numpy as np

SAY = ["set an alarm for six forty five", "open my resume", "turn the brightness up a little", "close all the chrome tabs", "mute the sound", "play some old hindi songs on spotify",
       "create a folder called office bills on the desktop", "restart the laptop in thirty minutes", "warn me when the battery is below twenty percent", "will it rain in bangalore this evening",
       "put word on the right side", "wake me up at quarter past seven", "set a timer for fifteen minutes", "remind me to pay the rent on friday", "read this page to me",
       "rename this file to holiday plan", "what is forty six times nineteen", "skip this song", "where is the invoice I saved last week", "how tall is mount everest",
       "turn on the night light", "search youtube for biryani recipe", "minimize everything", "translate good morning to french"]
# for opinions: known commands and cities, and things that sound a little like them but must be left alone
KNOWN = ["what time is it", "what's the date", "tell me the time", "what day is it", "skip this song", "mute", "louder", "take a screenshot", "next tab", "close tab",
         "unmute", "pause", "stop the stopwatch", "open my inbox", "refresh the page"]
CITY = [q % c for q, c in zip(["what's the weather in %s tomorrow", "is it raining in %s right now", "what's the temperature in %s", "what time is it in %s"] * 6,
        ["hyderabad", "visakhapatnam", "mangalore", "coimbatore", "hyderabad", "vijayawada", "kolhapur", "belagavi", "guwahati", "chandigarh", "hyderabad", "jaipur",
         "london", "tokyo", "bangalore", "mumbai", "singapore", "chennai", "hubli", "kathmandu", "delhi", "new york", "dubai", "bijapur"])]
OTHER = ["did I miss it", "what line is this", "who is it", "say it again please", "what's the weather in athani tomorrow", "what's the weather in gokak today", "is it raining in jamkhandi",
         "is my friend online", "call it a day", "that was a good one", "what did they say about it", "who won the match in mudhol"]


def similar(text, phrases, most=8, least=0.45):
    """Known commands whose letters look a bit like the text; none if it is a known command, or long."""
    import difflib
    from second_guess import _letters
    t = _letters(text)
    if not t or len(text.split()) > 7 or any(_letters(p) == t for p in phrases):
        return []
    near = sorted(((difflib.SequenceMatcher(None, t, _letters(p)).ratio(), p) for p in phrases), reverse=True)
    return [p for r, p in near[:most] if r >= least]


def opinions(ag, pcm):
    """Everything two_minds.understand weighs, and known commands and cities that look like either text."""
    import second_guess as G, two_minds as M
    e, w = ag.parakeet.listen(pcm), M.Whisper(ag.whisper)
    x = M.speech_only(pcm)
    fast = ag.parakeet.write(e, 5)
    if not len(x) or not fast:
        return None
    w.listen(x, ag.prompt())
    slow = w.write()
    if not slow:
        return None
    from bolt_agent import without_wake
    texts, kind = [t for t in dict.fromkeys([slow[0], fast[0][0], *slow, *(t for t, _ in fast), *M.mix(slow[0], fast[0][0])]) if t], {}
    for t in (slow[0], fast[0][0]):
        t = without_wake(t).strip(" .?!,")
        extra = [(c, "city") for c in G.with_places(t)] + [(c, "known") for c in similar(t, G.known())]
        for c, k in extra:
            kind.setdefault("Hey Bolt, " + c, k)
    texts = [t for p, t in M.fair(ag.parakeet, e, texts)[:8]] + [slow[0]] + list(kind)
    texts = list(dict.fromkeys(texts))
    return {"slow": slow[0], "fast": fast[0][0], "sure": ag.parakeet.likely(e, [fast[0][0]])[0], "c": texts, "kind": [kind.get(t, "") for t in texts],
            "p": [next(p for p, _ in M.fair(ag.parakeet, e, [t])) for t in texts], "w": w.likely(texts)}


CONDS = ["normal", "noise", "people", "worst", "far", "fast"]


def engine(name):
    if name == "small.en":
        return None
    if name.startswith("whisper:"):
        from faster_whisper import WhisperModel
        import bolt_agent as B
        ag = B.Agent.__new__(B.Agent)
        ag.whisper = WhisperModel(name[8:], device="cpu", compute_type="int8", cpu_threads=os.cpu_count() or 4)
        return ag.transcribe
    import onnx_asr
    m = onnx_asr.load_model(name, quantization="int8")
    return lambda pcm: m.recognize(np.asarray(pcm, np.float32), sample_rate=16000)


if __name__ == "__main__":
    import psutil
    import bolt_agent as B
    from run_voice_tests import heard_score
    name, out, count = sys.argv[1], Path(sys.argv[2]), int(sys.argv[3]) if len(sys.argv) > 3 else 48
    os.environ.pop("HF_HUB_OFFLINE", None)
    out.mkdir(parents=True, exist_ok=True)
    voices, hear, lis = H.Voices(), H.listener(), H.Listener(os.cpu_count() or 4)
    hear.follow(lis.waker.ear)
    oww, ag, got = H.wake_model(H.models()), hear.agent, []
    before = psutil.Process().memory_info().rss
    look = name.startswith("opinions:")
    only, part, of = (name.split(":")[1:] + ["0", "1"])[:3] if look or name.startswith("record:") else (None, 0, 1)
    if look:
        SAY = KNOWN + CITY + OTHER
    say = (lambda pcm: "") if only else engine(name) or ag.transcribe
    ag.transcribe, ag.known_command = lambda pcm: (got.append(pcm), "x")[1], lambda pcm, text: text
    speakers, rows = np.random.default_rng(5).permutation(voices.count)[150:], []
    for c, cond in enumerate(CONDS):
        if only not in (None, cond):
            continue
        for i in range(int(part), count, int(of)):
            text, sp = SAY[(i + 5 * c) % len(SAY)], int(speakers[(c * count + i) % len(speakers)])
            fr, hit = H.frames(H.make(voices, cond, text, sp, 90000 + c * 1000 + i)), None
            oww.reset(); lis.waker.reset(); got.clear()
            for k, f in enumerate(fr):
                e = lis.feed(float(max(oww.predict(f).values())), lambda n: fr[max(0, k + 1 - n): k + 1])
                if e and e["ok"]:
                    hit = k
                    break
            hear(fr, hit if hit is not None else int(2.3 * H.SR / H.FRAME))
            t, raw = time.perf_counter(), say(got[0]) if got else ""
            took = time.perf_counter() - t
            if look:
                rows.append({"cond": cond, "say": text, "o": opinions(ag, got[0]) if got else None, "woke": hit is not None})
                continue
            if only and got:
                import soundfile
                soundfile.write(out / f"{cond}-{i:03d}.flac", np.clip(got[0], -1, 1), 16000)
            heard = B.without_wake(raw)
            rows.append({"cond": cond, "say": text, "raw": raw, "heard": heard, "score": heard_score(text, heard) if heard else 0.0, "s": round(took, 2), "audio": round(len(got[0]) / 16000, 1) if got else 0, "woke": hit is not None})
        if look:
            print(cond, len(rows), "opinions", flush=True)
            continue
        some = [r for r in rows if r["cond"] == cond]
        print(f"{name} {cond}: right {sum(r['score'] >= 0.85 for r in some) / len(some):.0%}, words {np.mean([r['score'] for r in some]):.0%}, {np.median([r['s'] for r in some]):.2f} s each", flush=True)
    ram = (psutil.Process().memory_info().rss - before) / 1e6
    if not look:
        print(f"{name}: right {sum(r['score'] >= 0.85 for r in rows) / len(rows):.0%} of {len(rows)}; about {ram:.0f} MB more memory", flush=True)
    (out / ("race-" + "".join(ch if ch.isalnum() else "-" for ch in name) + ".json")).write_text(json.dumps({"engine": name, "ram": ram, "rows": rows}), encoding="utf-8")
