r"""Runs voice test cases through the running Bolt and grades them from Bolt's log.

    python -I tests\voice\run_voice_tests.py tests\voice\m2_cases.json

Needs: Bolt started after an empty file voice-tests.on was made in %LOCALAPPDATA%\Bolt (it counts for 12 hours; delete it and restart Bolt when
done: until then Bolt only pretends to shut down, lock, call, mail...). Each case's text
is written to voice-test.txt, which Bolt treats as if it had been spoken (no microphone, no keys pressed). Writes a
Markdown and a JSON report to tests\voice\results\. Real actions happen: windows move, files and videos open.

A case's "expect" can hold:
  status        "done" or "failed"           how the island ended
  ai            true / false                  whether the request went to the AI (Groq) at all
  tools_all     [names]                       tools that must run (quick commands or AI)
  tools_any     [names]                       at least one of these must run
  ai_tools_all / ai_tools_any / ai_tools_none the same, for tools the AI chose
  min_ai_calls / max_ai_calls                 how many tools the AI called
  answer_rx / answer_not_rx                   regex (case-insensitive) on the final answer
  asked         true / false                  whether Bolt asked "yes or no?" first (M3)
  status "asked back"                         Bolt asked a follow-up question and kept listening; the runner then says "cancel"
  (case) "reply"                              typed as the answer when Bolt asks a follow-up question
  files_exist / files_gone  [paths]           checked after the case; ~ is the user's home folder
  theme         "dark" / "light"              Windows apps theme after the case (M4)
  brightness    0-100                         laptop screen brightness after the case (M4)
  brightness_below / brightness_above          brightness after the case is below / above this

Spoken mode: the whole path, no person needed. Computer voices say "Hey Bolt, ..." into a pretend microphone, and each
case gets three marks: did it wake, did it hear right, did it do the right thing. Run it with the agent's Python:

    agent\.venv\Scripts\python.exe -I tests\voice\run_voice_tests.py --spoken [--sounds clear,indian,far | all] tests\voice\spoken_cases.json

Without --sounds each case gets the next sound in turn (see CONDITIONS in spoken.py). Extra case fields: "gap" (seconds
of silence after "Hey Bolt"), "wake": false (said without "Hey Bolt") and expect "ignored": true (Bolt must stay quiet).
Writes an HTML results page with every sound playable.

A case's "answer" (M3) is typed as the reply when Bolt asks a yes/no question; "(silence)" sends nothing.
"""
import json
import os
import re
import subprocess
import sys
import time
from datetime import datetime
from pathlib import Path

DATA = Path(os.environ["LOCALAPPDATA"]) / "Bolt"
END = re.compile(r"\[INF\] Voice: (done|failed|cancelled|declined)\b(?: — (.*)| \(.*\))?$")   # "cancelled (click)"


def log_file() -> Path:
    return DATA / "logs" / f"bolt-{datetime.now():%Y%m%d}.log"


def read_from(pos: int) -> tuple[list[str], int]:
    with open(log_file(), "r", encoding="utf-8", errors="replace") as f:
        f.seek(pos)
        text = f.read()
        return text.splitlines(), f.tell()


def say(text: str) -> None:
    tmp = DATA / "voice-test.tmp"
    tmp.write_text(text, encoding="utf-8")
    os.replace(tmp, DATA / "voice-test.txt")


def play(wav: Path) -> None:
    """Hands a WAV to the agent's pretend microphone (BOLT_TEST_MIC in bolt_agent.py)."""
    import shutil
    shutil.copyfile(wav, DATA / "voice-test.wav.tmp")
    os.replace(DATA / "voice-test.wav.tmp", DATA / "voice-test.wav")


def agent_log() -> str:
    return (DATA / "logs" / "voice-agent.log").read_text(encoding="utf-8", errors="replace")


def wait_listening(count: int, limit=25.0) -> bool:
    """Waits until the agent has started listening more than `count` times: a spoken answer before that isn't heard."""
    t = time.time()
    while time.time() - t < limit:
        if agent_log().count(" listening\n") > count:
            time.sleep(0.4)
            return True
        time.sleep(0.2)
    return False


def words(s: str) -> list[str]:
    from num2words import num2words
    s = re.sub(r"^\W*(hey|hi|a)?\W*(bolt|bold|bort|burt|bert|vault|volt|boat|bot|board)\b", "", s.lower())
    s = re.sub(r"\b(\d+)(?:st|nd|rd|th)\b", lambda m: num2words(int(m[1]), to="ordinal"), s)          # "22nd" is "twenty second"
    s = re.sub(r"\d+", lambda m: " " + num2words(int(m[0])) + " ", s.replace("%", " percent").replace(",", ""))
    return re.findall(r"[a-z']+", s.replace("-", " "))


SPELLED = {"favourite": "favorite", "favourites": "favorites", "colour": "color", "colours": "colors", "neighbour": "neighbor", "neighbours": "neighbors", "centre": "center",
           "theatre": "theater", "programme": "program", "grey": "gray", "cancelled": "canceled", "organise": "organize", "okay": "ok", "alright": "all right"}


def same_words(said: str, heard: str) -> tuple[list[str], list[str]]:
    """Both as words, where writing the same thing another way counts as the same: what's = what is, co worker = coworker, favourite = favorite, 7:00 a.m. = 7 am.
    For what real people said, which somebody else wrote down."""
    def plain(s):
        s = re.sub(r"\b([ap])\.? ?m\b\.?", r"\1m", re.sub(r"\bolly\b", "bolt", s.lower().replace("\u2019", "'").replace(":00", "")))
        s = re.sub(r"\b(what|where|who|how|when|it|that|there|here|he|she)'s\b", r"\1 is", re.sub(r"\bwhats\b", "what is", s))
        s = re.sub(r"\b(can|won|shan)'?t\b", lambda m: {"can": "can not", "won": "will not", "shan": "shall not"}[m[1]], s).replace("cannot", "can not")
        s = re.sub(r"\b(do|did|does|is|are|was|were|could|should|would|have|has|had)n'?t\b", r"\1 not", re.sub(r"\bi'm\b", "i am", s))
        s = re.sub(r"'(re|ve|ll)\b", lambda m: {"re": " are", "ve": " have", "ll": " will"}[m[1]], s)
        return " ".join(SPELLED.get(w, w) for w in (w.replace("'", "") for w in words(s)) if w).split()
    a, b = plain(said), plain(heard)
    for x, y in ((a, b), (b, a)):                                # "up beat" in one of them, "upbeat" in the other
        for i in range(len(x) - 2, -1, -1):
            if x[i] + x[i + 1] in y and x[i] + x[i + 1] not in x:
                x[i:i + 2] = [x[i] + x[i + 1]]
    return a, b


def real_score(said: str, heard: str) -> float:
    return heard_score(said, heard, same_words)


def heard_score(said: str, heard: str, as_words=lambda a, b: (words(a), words(b))) -> float:
    """1.0 = every word right (1 minus the word error rate)."""
    a, b = as_words(said, heard)
    d = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        prev, d[0] = d[0], i
        for j, y in enumerate(b, 1):
            prev, d[j] = d[j], min(d[j] + 1, d[j - 1] + 1, prev + (x != y))
    return max(0.0, 1 - d[-1] / max(1, len(a)))


def run_case(case: dict) -> dict:
    home = os.path.expanduser("~")
    made = False
    for p in case.get("make_files", []):   # test files the case needs (made only if missing)
        path = Path(p.replace("~", home, 1))
        if not path.exists():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("Bolt voice test file\n", encoding="utf-8")
            made = True
    for cmd in case.get("run_before", []):   # an app to close, e.g. "charmap"
        subprocess.Popen(cmd, shell=True)
        made = True
    if made:
        time.sleep(5)   # Windows Search indexes a new file within a few seconds; apps need a moment to show
    # e.g. an alarm set by the case before: wait until the log says that it rings
    if rx := case.get("after_log"):
        t = time.time()
        while time.time() - t < case.get("after_limit", 100) and not re.search(rx, log_file().read_text(encoding="utf-8", errors="replace")[case["_from"]:]):
            time.sleep(0.3)
        time.sleep(case.get("after_wait", 2))
    start = log_file().stat().st_size
    watch = "say" not in case   # a Bolt Watch case: set the event off, then grade what the watch did
    if watch:
        for cmd in case.get("trigger", []):
            subprocess.run(cmd, shell=True)
    elif "_wav" in case:
        play(case["_wav"])
    else:
        say(case["say"])
    spoken, tries, played = "_wav" in case, 1, time.time()
    lines: list[str] = []
    pos, t0, began = start, time.time(), False
    status, title = "timeout", ""
    answered = "answer" not in case or case["answer"] == "(silence)"
    while time.time() - t0 < case.get("timeout", 75):
        time.sleep(0.5)
        new, pos = read_from(pos)
        lines += new
        began = began or any(("Voice: watch " if watch else "Voice: wake word" if spoken else "DEV TEST transcript") in l for l in lines)
        if spoken and not began and time.time() - played > case["_seconds"] + 2:
            if tries == 1 and not case["expect"].get("ignored"):
                tries, played = 2, time.time()          # like a person, say it once more
                play(case["_wav"])
                continue
            status = "not woken"
            break
        if spoken and any("not Hey Bolt after all" in l for l in new):
            began, lines = False, [l for l in lines if "Voice: wake word" not in l]      # sent away: the same as not waking
        if not answered and any("Voice: asking" in l for l in lines):
            if spoken:
                wait_listening(case["_listens"] + 1)
                play(case["_answer"])
            else:
                time.sleep(1.0)
                say(case["answer"])
            answered = True
        if not spoken and not began and time.time() - t0 > case.get("start_within", 8):
            status = "not started"
            break
        # Bolt asked a follow-up question ("which one?"): type the case's "reply", or end it with "cancel"
        if any("listening for the reply" in l for l in new):
            if case.get("reply") and not case.get("_replied"):
                time.sleep(1.0)
                say(case["reply"])
                case["_replied"] = True
                continue
            status = "asked back"
            title = next((re.search(r"answered after .*?: (.*)$", l).group(1) for l in reversed(lines) if "answered after" in l), "")
            if spoken:
                wait_listening(case["_listens"] + 1)
                play(case["_cancel"])
            else:
                time.sleep(1.0)
                say("cancel")
            for _ in range(20):
                time.sleep(0.5)
                more, pos = read_from(pos)
                if any(END.search(l) for l in more):
                    break
            break
        ends = [END.search(l) for l in new]
        if any(ends):
            m = [e for e in ends if e][-1]
            status, title = m.group(1), (m.group(2) or "")
            break
    time.sleep(1.0)   # trailing lines (e.g. the planner's last log) and the island closing
    more, pos = read_from(pos)
    lines += more

    calls, ai_calls, ai, answer, planner_ms, total_ms = [], [], False, "", None, None
    asked = any("Voice: asking" in l for l in lines)
    for l in lines:
        if "Planner: Groq" in l:
            ai = True
        name = None
        if m := re.search(r"\] Tool (\w+) ", l):
            name = m.group(1)
        elif "Planner: quick command" in l:
            name = "quick_command"
        elif "Planner: web answer" in l:
            name = "web_answer"
        if name:
            calls.append(name)
            if ai:
                ai_calls.append(name)
        if m := re.search(r"Planner: (?:answered|done) after \d+ step\(s\) in (\d+) ms(?:, no second one needed)?: (.*)$", l):
            planner_ms, answer = int(m.group(1)), m.group(2)
        if m := re.search(r"\((\d+) ms from start\)$", l):
            total_ms = int(m.group(1))
    if not answer:
        answer = re.sub(r"\s*\(\d+ ms from start\)$", "", title)

    e, problems = case["expect"], []
    if e.get("ignored"):
        if status != "not woken":
            problems.append("woke up, but nobody said Hey Bolt")
    elif status == "not woken":
        problems.append("didn't wake, said twice")
    elif status in ("not started", "timeout") and e.get("status") != status:   # a watch case may expect nothing to happen
        problems.append(f"test {status}")
    elif "status" in e and status != e["status"]:
        problems.append(f"ended {status}, expected {e['status']}")
    if "ai" in e and ai != e["ai"]:
        problems.append("went to the AI" if ai else "didn't go to the AI")
    for key, pool in (("tools_all", calls), ("ai_tools_all", ai_calls)):
        for t in e.get(key, []):
            if t not in pool:
                problems.append(f"{t} not called")
    for key, pool in (("tools_any", calls), ("ai_tools_any", ai_calls)):
        if key in e and not set(e[key]) & set(pool):
            problems.append(f"none of {', '.join(e[key])} called")
    for t in e.get("ai_tools_none", []):
        if t in ai_calls:
            problems.append(f"{t} called (shouldn't be)")
    if "min_ai_calls" in e and len(ai_calls) < e["min_ai_calls"]:
        problems.append(f"{len(ai_calls)} AI tool calls, expected at least {e['min_ai_calls']}")
    if "max_ai_calls" in e and len(ai_calls) > e["max_ai_calls"]:
        problems.append(f"{len(ai_calls)} AI tool calls ({', '.join(ai_calls)}), expected at most {e['max_ai_calls']}")
    if "asked" in e and asked != e["asked"]:
        problems.append("asked yes/no" if asked else "didn't ask yes/no")
    home = os.path.expanduser("~")
    for p in e.get("files_exist", []):
        if not os.path.exists(p.replace("~", home, 1)):
            problems.append(f"{p} is missing")
    for p in e.get("files_gone", []):
        if os.path.exists(p.replace("~", home, 1)):
            problems.append(f"{p} still exists")
    if "theme" in e:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize") as k:
            now = "light" if winreg.QueryValueEx(k, "AppsUseLightTheme")[0] else "dark"
        if now != e["theme"]:
            problems.append(f"theme is {now}, expected {e['theme']}")
    if "brightness_below" in e or "brightness_above" in e:
        out = subprocess.run(["powershell", "-NoProfile", "-c", "(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness).CurrentBrightness"],
                             capture_output=True, text=True).stdout.strip()
        b = int(out) if out.isdigit() else -1
        if "brightness_below" in e and not 0 <= b < e["brightness_below"]:
            problems.append(f"brightness is {b}, expected below {e['brightness_below']}")
        if "brightness_above" in e and not b > e["brightness_above"]:
            problems.append(f"brightness is {b}, expected above {e['brightness_above']}")
    if "brightness" in e:
        out = subprocess.run(["powershell", "-NoProfile", "-c", "(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness).CurrentBrightness"],
                             capture_output=True, text=True).stdout.strip()
        if out != str(e["brightness"]):
            problems.append(f"brightness is {out or '?'}, expected {e['brightness']}")
    for rx in e.get("log_rx", []):
        if not any(re.search(rx, l) for l in lines):
            problems.append(f"no log line matches /{rx}/")
    for rx in e.get("log_not_rx", []):
        if any(re.search(rx, l) for l in lines):
            problems.append(f"a log line matches /{rx}/")
    if "answer_rx" in e and not re.search(e["answer_rx"], answer, re.I):
        problems.append(f"answer doesn't match /{e['answer_rx']}/")
    if "answer_not_rx" in e and re.search(e["answer_not_rx"], answer, re.I):
        problems.append(f"answer matches /{e['answer_not_rx']}/")

    extra = {}
    if spoken:
        first = next((m[1] for l in lines if (m := re.search(r"Voice: heard (.*) \(speech to text", l))), "")
        extra = {"sound": case["_sound"], "voice": case["_voice"], "wav": str(case["_wav"]), "woke": 0 if status == "not woken" else tries,
                 "heard": first, "heard_score": heard_score(case["say"], first) if first else None, "ignored": bool(e.get("ignored"))}
    return extra | {"id": case["id"], "group": case["group"], "say": case.get("say", "(watch) " + " & ".join(case.get("trigger", []))), "pass": not problems, "problems": problems,
            "status": status, "ai": ai, "calls": calls, "answer": answer, "planner_ms": planner_ms, "total_ms": total_ms}


def make_spoken(cases: list[dict], sounds: str) -> list[dict]:
    """Every WAV is made first, so making them doesn't slow Bolt down during the tests."""
    import wave
    sys.path.insert(0, str(Path(__file__).parent))
    from spoken import CONDITIONS, Speaker
    names = list(CONDITIONS) if sounds in ("", "all") else sounds.split(",")
    sp, d, out = Speaker(), Path(__file__).parent / "results" / f"spoken-{datetime.now():%Y%m%d-%H%M}", []
    for r, name in enumerate(names if sounds else [""]):
        for i, c in enumerate(cases):
            c = json.loads(json.dumps(c))
            cond, seed = name or names[i % len(names)], 1000 * r + i
            c["_sound"], c["_wav"] = cond, d / f"{c['id']}-{cond}.wav"
            c["_voice"] = sp.make(c["_wav"], c["say"], cond, seed, wake=c.get("wake", True), gap=c.get("gap"))
            with wave.open(str(c["_wav"])) as w:
                c["_seconds"] = w.getnframes() / w.getframerate()
            for key, text in (("_answer", c.get("answer", "")), ("_cancel", "cancel")):
                if text and text != "(silence)":
                    c[key] = d / f"{c['id']}-{cond}{key}.wav"
                    sp.make(c[key], text, cond, seed, wake=False, voice=c["_voice"])
            out.append(c)
    print(f"{len(out)} spoken tests ready", flush=True)
    return out


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")   # answers hold °C, ₹ and zero-width spaces
    args = sys.argv[1:]
    spoken = "--spoken" in args
    if spoken:
        args.remove("--spoken")
    sounds = ""
    if "--sounds" in args:
        i = args.index("--sounds")
        sounds = args[i + 1]
        del args[i:i + 2]
    cases_path = Path(args[0])
    only = set(args[1:])
    # "{+1d day}" = tomorrow's day of the month, "{+10d weekday}", "{year-2004}": so that a case doesn't go stale
    from datetime import date, timedelta
    text = re.sub(r"\{\+(\d+)d (day|weekday)\}", lambda m: (lambda d: str(d.day) if m[2] == "day" else d.strftime("%A"))(date.today() + timedelta(int(m[1]))),
                  cases_path.read_text(encoding="utf-8"))
    left = (date(date.today().year + 1, 1, 1) - date.today()).days
    text = text.replace("{days to new year}", f"{left}|{dict(enumerate('zero one two three four five six seven eight nine ten eleven twelve'.split())).get(left, left)}")
    text = re.sub(r"\{year-(\d+)\}", lambda m: str(date.today().year - int(m[1])), text)
    cases = [c for c in json.loads(text) if not only or c["id"] in only]
    on = DATA / "voice-tests.on"
    if not on.exists() or time.time() - on.stat().st_mtime > 11 * 3600:
        sys.exit(f"The tests are off, so Bolt would really shut down or call. Make an empty file {on}, restart Bolt, and delete it afterwards.")
    if not log_file().exists():
        sys.exit(f"No Bolt log for today at {log_file()} — is Bolt running?")
    if spoken:
        cases = make_spoken(cases, sounds)
    results = []
    begun = log_file().stat().st_size if log_file().exists() else 0
    for n, case in enumerate(cases, 1):
        if spoken:
            case["_listens"] = agent_log().count(" listening\n")
        case["_from"] = begun
        r = run_case(case)
        results.append(r)
        mark = "PASS" if r["pass"] else "FAIL"
        said = f" [{r['sound']}, {'ignored' if not r['woke'] else 'woke' if r['woke'] == 1 else 'woke on 2nd try'}, heard {r['heard'][:60]!r}]" if spoken else ""
        print(f"[{n}/{len(cases)}] {mark} {r['id']}{said}: {r['answer'][:90]}" + ("" if r["pass"] else f"  <- {'; '.join(r['problems'])}"), flush=True)
        # the island stays ~2 s after a reply and 4 s after a failure; a test sent before that is ignored
        time.sleep(5.5 if r["status"] == "failed" else 3.0)

    passed = sum(r["pass"] for r in results)
    out = Path(__file__).parent / "results"
    out.mkdir(exist_ok=True)
    if spoken:
        from spoken_report import write_report
        print(f"\n{passed}/{len(results)} passed. Results page: {write_report(results, out)}")
        return
    stamp = f"{datetime.now():%Y%m%d-%H%M}"
    name = cases_path.stem.replace("_cases", "")
    (out / f"{name}-{stamp}.json").write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
    rows = [f"# {name} voice tests, {datetime.now():%Y-%m-%d %H:%M}", "",
            f"**{passed} of {len(results)} passed.** Typed through the dev test hook (not spoken). Times: AI = time in the planner, total = from hearing to the end of the spoken reply.", "",
            "| # | Result | Group | Said | Tools run | Answer | AI | Total |", "|---|---|---|---|---|---|---|---|"]
    for n, r in enumerate(results, 1):
        res = "pass" if r["pass"] else "**FAIL**: " + "; ".join(r["problems"])
        ms = lambda v: f"{v / 1000:.1f} s" if v else "—"
        ans = r["answer"].replace("|", "/")[:110]
        rows.append(f"| {n} | {res} | {r['group']} | {r['say']} | {', '.join(r['calls']) or '—'} | {ans} | {ms(r['planner_ms'])} | {ms(r['total_ms'])} |")
    (out / f"{name}-{stamp}.md").write_text("\n".join(rows) + "\n", encoding="utf-8")
    print(f"\n{passed}/{len(results)} passed. Report: {out / f'{name}-{stamp}.md'}")


if __name__ == "__main__":
    main()
