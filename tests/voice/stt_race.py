r"""Which speech model understands Bolt's users best? Same sounds for all, new sentences, and voices that are not in the hard voice test.

    python -I tests/voice/stt_race.py <engine> <out> [clips for each condition]
    python -I tests/voice/stt_race.py record:<condition> <out> [clips]      only saves what Bolt records, to work on elsewhere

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
    only = name[7:] if name.startswith("record:") else None
    say = (lambda pcm: "") if only else engine(name) or ag.transcribe
    ag.transcribe, ag.known_command = lambda pcm: (got.append(pcm), "x")[1], lambda pcm, text: text
    speakers, rows = np.random.default_rng(5).permutation(voices.count)[150:], []
    for c, cond in enumerate(CONDS):
        if only not in (None, cond):
            continue
        for i in range(count):
            text, sp = SAY[(i + 5 * c) % len(SAY)], int(speakers[c * count + i])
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
            if only and got:
                import soundfile
                soundfile.write(out / f"{cond}-{i:03d}.flac", np.clip(got[0], -1, 1), 16000)
            heard = B.without_wake(raw)
            rows.append({"cond": cond, "say": text, "raw": raw, "heard": heard, "score": heard_score(text, heard) if heard else 0.0, "s": round(took, 2), "audio": round(len(got[0]) / 16000, 1) if got else 0, "woke": hit is not None})
        some = [r for r in rows if r["cond"] == cond]
        print(f"{name} {cond}: right {sum(r['score'] >= 0.85 for r in some) / len(some):.0%}, words {np.mean([r['score'] for r in some]):.0%}, {np.median([r['s'] for r in some]):.2f} s each", flush=True)
    ram = (psutil.Process().memory_info().rss - before) / 1e6
    print(f"{name}: right {sum(r['score'] >= 0.85 for r in rows) / len(rows):.0%} of {len(rows)}; about {ram:.0f} MB more memory", flush=True)
    (out / ("race-" + "".join(ch if ch.isalnum() else "-" for ch in name) + ".json")).write_text(json.dumps({"engine": name, "ram": ram, "rows": rows}), encoding="utf-8")
