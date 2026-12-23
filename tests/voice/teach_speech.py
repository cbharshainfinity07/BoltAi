r"""Makes speech to teach Bolt's speech model with: requests in computer voices, and real people reading.

    python -I tests/voice/teach_speech.py say <part> <out> <how many>       Piper voices that are not in the hard voice test
    python -I tests/voice/teach_speech.py read <LibriSpeech train .parquet> <out> <name>      CC BY 4.0, training speakers only

.github/workflows/teach-speech.yml runs it on GitHub's free PCs. None of the sentences of the hard voice test or of stt_race.py are
used. Noise and other people are mixed in later, while teaching.
"""
import io, json, random, re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "agent"), str(ROOT / "tests/voice")]
import numpy as np
import soundfile

ONES = "zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".split()
TENS = "x x twenty thirty forty fifty sixty seventy eighty ninety".split()
APPS = """Chrome;Edge;Firefox;Word;Excel;PowerPoint;Outlook;Teams;Zoom;WhatsApp;Telegram;Discord;Slack;Spotify;VLC;Notepad;Paint;Calculator;Calendar;Settings;Photos;
Camera;File Explorer;Task Manager;Visual Studio Code;Steam;Notion;Photoshop;Canva;the terminal;the clock;Maps;the browser;my browser;the control panel;Instagram;Netflix;OneNote""".replace("\n", "").split(";")
SITES = "YouTube;Gmail;Google;Amazon;Flipkart;Netflix;Reddit;LinkedIn;GitHub;Wikipedia;Twitter;Instagram;Facebook;Google Drive;Google Maps;IRCTC;Cricbuzz;ChatGPT".split(";")
PEOPLE = "Priya Rahul Anita Kiran Suresh Meena Arjun Divya Ravi Pooja Vikram Sneha Ali Fatima John Sarah David Emma Michael Lakshmi Ganesh Deepa Manoj Neha Sanjay mom dad grandma".split()
FOLDERS = "taxes;holiday photos;work;project files;invoices;music;recipes;exam papers;client documents;old videos;wedding pictures;semester five;lab reports;resumes;bank statements;games;notes;travel plans;school;family".split(";")
FILES = "budget;presentation;assignment;report;invoice;resume;timetable;letter;marks card;logo;contract;syllabus;meeting notes;shopping list;lab record;ticket;certificate".split(";")
PLACES = "documents;downloads;the desktop;pictures;my pictures folder;the D drive;videos;the work folder".split(";")
MUSIC = """Arijit Singh;old Kannada songs;lofi beats;jazz;Taylor Swift;workout music;Shape of You;devotional songs;AR Rahman;classical music;Coldplay;rain sounds;romantic songs;
nineties hits;the Beatles;my liked songs;a podcast;Telugu songs;party music;Imagine Dragons;piano music;Punjabi songs;the news;Believer""".replace("\n", "").split(";")
TOPICS = """how to tie a tie;python tutorials;the best phones under 20000;news about elections;cheap flights to Goa;chicken curry;how black holes work;used bikes near me;exam results;
data structures;yoga for beginners;how to remove a stain;the live score;a birthday gift for my sister;movie trailers;cooking pasta;machine learning;home workouts;drawing lessons;car reviews""".replace("\n", "").split(";")
TASKS = "drink water;buy milk;call the bank;submit the assignment;take my medicine;check the oven;send the email;water the plants;join the meeting;charge my phone;go for a walk;book the tickets;pay the electricity bill;pick up the kids;stretch;feed the dog".split(";")
FACTS = """who is the prime minister of India;how far is the moon;what is the capital of Australia;who wrote Hamlet;how many bones are in the human body;what does photosynthesis mean;how old is the Taj Mahal;
who invented the telephone;what is the population of Japan;why is the sky blue;how do you spell necessary;what is the meaning of gratitude;when is Diwali this year;who won the last world cup;how deep is the ocean;
what is the speed of light;how many countries are in Africa;what is the tallest building in the world;who painted the Mona Lisa;what is today's gold price;is a tomato a fruit;when did the war end""".replace("\n", "").split(";")
PLAIN = """mute;unmute;pause;play;stop;louder;quieter;next song;previous song;go back;close this;minimize this;maximize the window;take a screenshot;lock the PC;lock my laptop;good morning;thank you;never mind;
cancel that;undo that;yes;no;yes please;no thanks;read it out;read my notifications;what's the time;what's the date today;what day is it today;what time is it right now;tell me the time;what is the time;how is my battery;
how much battery is left;show my notes;show the clipboard;open the last download;show the desktop;refresh the page;open a new tab;close the tab;reopen the closed tab;go to the next tab;scroll down;scroll up;
turn on dark mode;turn on light mode;switch to light mode;turn on do not disturb;turn off notifications;turn on wifi;turn off wifi;turn on Bluetooth;connect my headphones;empty the recycle bin;put the laptop to sleep;
don't restart the laptop;don't close that;shut down the PC;restart the PC;start a stopwatch;stop the stopwatch;cancel the timer;stop the timer;pause the video;skip this video;full screen;tell me a joke;how are you;
what can you do;what's on my screen;what does this error mean;explain this page;summarize this article;what am I looking at;click the blue button;press enter;copy this;paste it here;select everything;save this file;
print this page;is it going to rain;what's the news;repeat that;say that again;stop watching;what are you watching;forget that;who are you;switch windows;show all windows;close all windows;what did I just download""".replace("\n", "").split(";")


def number(n):
    if n < 20:
        return ONES[n]
    if n < 100:
        return TENS[n // 10] + ("" if n % 10 == 0 else " " + ONES[n % 10])
    if n < 1000:
        return ONES[n // 100] + " hundred" + ("" if n % 100 == 0 else " " + number(n % 100))
    return number(n // 1000) + " thousand" + ("" if n % 1000 == 0 else " " + number(n % 1000))


def places():
    return [p.strip() for line in (ROOT / "agent/places.txt").read_text(encoding="utf-8").splitlines() if not line.startswith("#") for p in line.split(",") if p.strip()]


CITIES = places()


def request(r):
    """(as spoken, as written): "forty five percent", "45%"."""
    c, two = r.choice, lambda a: (a, a)
    def num(lo, hi): n = r.randint(lo, hi); return number(n), str(n)
    def clock():
        h, m = r.randint(1, 12), c([0, 0, 5, 10, 15, 20, 25, 30, 40, 45, 50, 55])
        t = c(["", " in the morning", " in the evening", " tomorrow", " AM", " PM"])
        return (ONES[h] + ("" if m == 0 else " oh five" if m == 5 else " " + number(m)) + (t.replace("AM", "A M").replace("PM", "P M")), (str(h) if m == 0 else f"{h}:{m:02d}") + t)
    def fill(pattern, **slots):
        return tuple(re.sub(r"\{(\w+)\}", lambda m: slots[m[1]][k], pattern) for k in (0, 1))
    k = r.random()
    app, app2, site, who, city, music, topic, task = map(two, (c(APPS), c(APPS), c(SITES), c(PEOPLE), c(CITIES), c(MUSIC), c(TOPICS), c(TASKS)))
    folder, file, place, n = two(c(FOLDERS)), two(c(FILES)), two(c(PLACES)), num(1, 60)
    if k < .16:
        return two(c(PLAIN))
    if k < .27:
        return fill(c(["open {a}", "open {a}", "close {a}", "launch {a}", "start {a}", "switch to {a}", "minimize {a}", "maximize {a}", "is {a} running", "restart {a}", "open {a} and {b}", "put {a} on the left", "put {a} on the right side",
                       "put {a} on the left and {b} on the right", "move {a} to the other screen", "close {a} and open {b}", "quit {a}"]), a=app, b=app2)
    if k < .37:
        p = num(1, 20)[0] and r.choice([5, 10, 15, 20, 25, 30, 35, 40, 50, 55, 65, 70, 75, 80, 85, 90, 95, 100])
        return fill(c(["set the volume to {p}", "set the brightness to {p}", "volume {p}", "brightness {p}", "turn the volume down to {p}", "turn the brightness up to {p}", "tell me when my battery is below {p}", "warn me when the battery reaches {p}",
                       "let me know when the battery hits {p}", "increase the volume by {p}", "reduce the brightness by {p}"]), p=(number(p) + " percent", f"{p}%"))
    if k < .47:
        unit = two(c(["minutes", "minutes", "seconds", "hours"]))
        return fill(c(["set a timer for {n} {u}", "start a {n} minute timer", "timer for {n} {u}", "remind me in {n} {u} to {t}", "remind me to {t} in {n} {u}", "shut down in {n} {u}", "add {n} minutes to the timer", "pause the music in {n} {u}"]), n=n, u=unit, t=task)
    if k < .54:
        return fill(c(["set an alarm for {c}", "wake me up at {c}", "remind me to {t} at {c}", "remind me at {c} to {t}", "what do I have at {c}"]), c=clock(), t=task)
    if k < .64:
        return fill(c(["what's the weather in {c}", "what is the weather in {c} today", "what's the weather like in {c} this weekend", "will it rain in {c} tomorrow", "is it raining in {c}", "how hot is it in {c}", "what's the temperature in {c} now",
                       "what is the time in {c}", "what time is it in {c} now", "how far is {c}", "show me {c} on the map", "is it cold in {c} tonight", "weather in {c}", "find hotels in {c}"]), c=city)
    if k < .74:
        return fill(c(["create a folder called {f}", "make a new folder called {f} in {p}", "make a folder named {f} on the desktop", "open the {f} folder", "delete the {f} folder", "rename the {f} folder to {g}", "find my {x} file", "open the {x}",
                       "where is my {x}", "move the {x} to {p}", "copy the {x} into {p}", "delete the {x}", "rename the {x} to {y}", "find the {x} I edited last week", "open {p}", "show me the {x} from Monday", "send the {x} to {w}"]),
                    f=folder, g=two(c(FOLDERS)), p=place, x=file, y=two(c(FILES)), w=who)
    if k < .82:
        return fill(c(["play {m}", "play {m}", "play {m} on YouTube", "play {m} on Spotify", "search YouTube for {t}", "search for {t}", "google {t}", "look up {t}", "open {s}", "go to {s}", "open {s} and search for {t}", "find videos about {t}", "queue {m}"]), m=music, t=topic, s=site)
    if k < .88:
        a, b = num(2, 99), num(2, 99)
        big = r.choice([100, 200, 250, 300, 500, 750, 900, 1200, 1500, 2000, 3600, 5000, 8000])
        return fill(c(["what is {a} plus {b}", "what is {a} times {b}", "what's {a} minus {b}", "what is {a} divided by {b}", "what is {p} of {g}", "how much is {p} of {g}", "convert {a} dollars to rupees", "how many kilometers is {a} miles", "convert {a} kilos to pounds"]),
                    a=a, b=b, p=(a[0] + " percent", a[1] + "%"), g=(number(big), str(big)))
    if k < .94:
        return two(c(FACTS))
    return fill(c(["tell {w} I'm running late", "message {w} that I reached", "call {w}", "remind me to call {w}", "remind me to call {w} tomorrow", "tell me when {w} messages me", "tell me when my download finishes", "translate {t} to Hindi", "write an email to {w}",
                   "add {t} to my notes", "note that {w} is coming at {c}", "when the download finishes, {z}", "tell me if {w} replies", "remember that my {x} is in {p}", "what did {w} say", "open {a} and {t}"]),
                w=who, t=task, c=clock(), z=two(c(["shut down the PC", "tell me", "play some music", "open the folder"])), x=file, p=place, a=app)


def used():
    import ast
    out = set()
    for f in ("hard_test.py", "stt_race.py"):
        for node in ast.walk(ast.parse((ROOT / "tests/voice" / f).read_text(encoding="utf-8"))):
            if isinstance(node, ast.Constant) and isinstance(node.value, str) and 1 < len(node.value) < 90:
                out.add(re.sub(r"[^a-z0-9]", "", node.value.lower()))
    return out


def say(part, out, count):
    import hard_test as H
    voices, r, taken = H.Voices(), random.Random(1000 + part), used()
    speakers = [int(s) for s in np.random.default_rng(5).permutation(voices.count)[250:]]         # the first 150 are the hard test's, the next 100 for checks
    rows, clean = [], lambda t: re.sub(r"[^a-z0-9]", "", t.lower())
    while len(rows) < count:
        spoken, written = request(r)
        if clean(spoken) in taken or clean(written) in taken:
            continue
        please = r.random()
        if please < .04: spoken, written = "please " + spoken, "please " + written
        elif please < .08: spoken, written = spoken + " please", written + " please"
        elif please < .11: spoken, written = "can you " + spoken, "can you " + written
        sp, speed, pitch = r.choice(speakers), r.uniform(.68, 1.3), r.choice([1, 1, 1, r.uniform(.88, 1.3)])
        question = bool(re.match(r"(what|who|how|is|will|when|why|where|can|show me when)\b", spoken)) and "please" not in spoken
        end = "?" if question else "."
        if r.random() < .4:
            a = voices.say(f"Hey Bolt{r.choice(['', ','])} {spoken}{end}", sp, speed, pitch)
        else:
            a = np.concatenate([voices.say(r.choice(["Hey Bolt!", "Hey Bolt.", "Hey Bolt?"]), sp, speed, pitch), np.zeros(int(r.uniform(.05, .6) * 16000)), voices.say(spoken + end, sp, speed, pitch)])
        name = f"say-{part}-{len(rows):05d}.flac"
        soundfile.write(out / name, np.clip(a / np.abs(a).max() * .7, -1, 1), 16000)
        rows.append({"f": name, "text": "Hey Bolt, " + written + end, "who": f"piper{sp}"})
    (out / f"say-{part}.json").write_text(json.dumps(rows), encoding="utf-8")
    print(len(rows), "requests,", len({x["text"] for x in rows}), "different; for example", [x["text"] for x in rows[:12]])


def read(parquet, out, name, short=1100, long=500):
    """Whole short sentences to learn from, and 10 s pieces to be the other people in the room."""
    import pyarrow.parquet as pq
    rows, n = [], [0, 0]
    for b in pq.ParquetFile(parquet).iter_batches(batch_size=64):
        for x in b.to_pylist():
            a, sr = soundfile.read(io.BytesIO(x["audio"]["bytes"]), dtype="float32")
            kind = 0 if 1.5 < len(a) / sr < 9 else 1
            if n[kind] >= (short, long)[kind]:
                continue
            f = f"read-{name}-{'s' if kind == 0 else 'l'}{n[kind]:04d}.flac"
            soundfile.write(out / f, a[: 10 * sr], sr)
            rows.append({"f": f, "text": x["text"].capitalize() + "." if kind == 0 else "", "who": f"libri{x['speaker_id']}"})
            n[kind] += 1
    (out / f"read-{name}.json").write_text(json.dumps(rows), encoding="utf-8")
    print(n, "clips from", len({x["who"] for x in rows}), "people")


if __name__ == "__main__":
    kind, what, out = sys.argv[1], sys.argv[2], Path(sys.argv[3])
    out.mkdir(parents=True, exist_ok=True)
    say(int(what), out, int(sys.argv[4])) if kind == "say" else read(what, out, sys.argv[4])
