r"""When Whisper and Parakeet write different things, which one is right? Writes down all that the choice in two_minds.py could use.

    python -I tests/voice/pick_test.py <condition> <out> <count>

Voices, sentences and background talk are not those of the hard voice test: the rule is chosen here and then tested there, once.
.github/workflows/pick-test.yml runs it.
"""
import functools, json, os, sys, time
from pathlib import Path

import numpy as np

sys.path[:0] = [str(Path(__file__).resolve().parent)]
import hard_test as H

ASK = """could you open the spreadsheet from last month;how long until my next meeting;put my headphones on silent;is there anything new in my inbox;show me every picture from august
start a countdown of forty seconds;what should I wear in chennai tonight;bring back the window I just closed;stop the video and lock the screen;turn the brightness all the way down
tell me if somebody writes to me;which song is playing right now;make the text on this page larger;read me the last message from karthik;don't let the computer sleep
how many grams are in two pounds;remove the third line from my shopping list;open the browser in private mode;send this picture to the printer;is the camera in use
wake me at quarter to seven;how do I get to the airport;call the folder private and move it to the desktop;find out who sang this;what did my sister send me
is it colder in delhi or in shimla;put the two windows next to each other;how much space is left on the disk;look for a cheap laptop bag;close everything except the browser
type good morning everyone;skip to the last chapter;turn the wifi back on in ten minutes;when does the library close;save a copy of this in downloads
tell me something about the solar system;swap the two screens;make it a bit quieter;what is seventeen times twenty three;don't open that link
remind everyone about friday's party;which apps use the most memory;take me back to the start page;translate where is the station into hindi;let me know once the upload is done
zoom out a little;empty the downloads folder;what was the last thing I asked you;put on something calm;how late is it in london
what's the weather in mysore this evening;will it rain in pune on sunday;how hot is it in jaipur;is it raining in kochi right now;what's the weather like in nagpur tomorrow
set a timer for fifteen minutes;set an alarm for ten past six;remind me at half past four to water the plants;how much is fourteen percent of nine hundred;turn the volume to thirty five
close this window;open the calculator;pause the video;mute the sound;take a picture of the screen""".replace("\n", ";").split(";")
CHAT = ["I told her that the doctor can only see us on Thursday, because the clinic is closed for the holidays, and she wasn't happy about it.",
        "They painted the whole house green last summer, and now the neighbours want the same colour, can you believe that?",
        "If you take the second road after the bridge you save ten minutes, but only when the school bus isn't there.",
        "My cousin started a new job in a bakery, he gets up at four every day and brings us bread on Sundays.",
        "No, the match was cancelled because of the rain, so we stayed at home and cooked rice with vegetables instead."]


def background(kind, size, g, voices):
    if kind != "people":
        return H_background(kind, size, g, voices)
    a = np.zeros(size)
    for line in g.choice(CHAT, 3, replace=False):
        s = voices.say(str(line), g.integers(voices.count))
        s = np.roll(np.resize(s, size), g.integers(size))
        a += s / (s.std() + 1e-9)
    return a


H_background, H.background = H.background, background


def main(cond, out, count, first=0):
    """first > 0: other people and other noise than the usual 200, and only the sounds are made (for lock_clean.py)."""
    import bolt_agent as B
    from run_voice_tests import heard_score
    import soundfile, two_minds as T
    out.mkdir(parents=True, exist_ok=True)
    assert not set(ASK) & set(H.SAY)
    hear, voices, rows, given = H.listener(), H.Voices(), [], []
    B.GO_ON, B.CLOSER = False, None                                                         # nothing is written down here, so it would never be done
    ag = hear.agent
    hear.follow(H.Listener(os.cpu_count() or 4).waker.ear)
    ag.transcribe = lambda pcm: (given.append(pcm), "")[1]
    ag.known_command = lambda pcm, text: text
    speakers = np.random.default_rng(5).permutation(H.SPEAKERS)[150:]           # the exam has the first 150
    for i in range(first, first + count):
        text = ASK[i % len(ASK)]
        a = H.make(voices, cond, text, int(speakers[i]), 90000 + i)
        given.clear()
        hear(H.frames(a), int(2.3 * H.SR / H.FRAME))
        if not given:
            rows.append({"say": text, "nothing": True})
            continue
        pcm = given[-1]
        if first:
            soundfile.write(out / f"pick-{cond}-{i:03d}.flac", pcm, H.SR)
            continue
        as_heard, row = pcm, {"say": text, "loud": bool(ag.cleaner and ag.cleaner.noisy(pcm))}
        if row["loud"]:                                                     # as Bolt does before it writes anything down
            pcm = ag.cleaner(pcm)
        t0 = time.perf_counter()
        row["alone"] = ag.whisper_alone(pcm)
        t1 = time.perf_counter()
        row["vote"] = {}
        row["now"], row["how"] = T.understand(ag.whisper, ag.parakeet, pcm, ag.prompt(), row["loud"], row["vote"])
        row["ms"] = [round((t1 - t0) * 1000), round((time.perf_counter() - t1) * 1000)]
        x = T.speech_only(pcm)
        if len(x):
            e, w = ag.parakeet.listen(pcm), T.Whisper(ag.whisper)
            w.listen(x, ag.prompt())
            r = w.w.model.generate(w.view(w.e), [w.start], beam_size=3, num_hypotheses=3, max_length=len(w.start) + 48, return_scores=True, return_no_speech_prob=True)[0]
            row["no speech"], row["score"] = round(r.no_speech_prob, 3), round(r.scores[0], 3)
            slow = [s for s in (w.tk.decode(s).strip() for s in r.sequences_ids) if s]
            fast = [t for t, _ in ag.parakeet.write(e, 5)]
            texts = list(dict.fromkeys([t for t in [*slow, *fast[:3]] if t] + [T.digits(t) for t in [*slow[:1], *fast[:1]] if t]))
            if texts:
                row["texts"] = [[t, t in slow, t in fast, round(float(p), 2), round(float(q), 2)] for t, p, q in zip(texts, ag.parakeet.likely(e, texts), w.likely(texts))]
            row["slow"], row["fast"] = slow[:1], fast[:1]
        for k in ("alone", "now"):
            row[k + " right"] = heard_score(text, B.without_wake(row[k])) if row[k] else 0
        rows.append(row)
        soundfile.write(out / f"pick-{cond}-{i:03d}.flac", as_heard, H.SR)
        if i % 25 == 24:
            print(f"{i + 1}: alone {sum(r.get('alone right', 0) >= .85 for r in rows)}, both {sum(r.get('now right', 0) >= .85 for r in rows)}", flush=True)
    (out / f"pick-{cond}.json").write_text(json.dumps(rows), encoding="utf-8")


if __name__ == "__main__":
    main(sys.argv[1], Path(sys.argv[2]), int(sys.argv[3]), int((sys.argv[4:] or [0])[0]))
