r"""Tests Bolt's voice agent on its own: does it wake, and does it hear right? No Bolt app, microphone or person needed.

    agent\.venv\Scripts\python.exe -I tests\voice\agent_test.py run <clear|indian|fast|quiet|far|noise|music> <out folder> [how many, for a quick try]
    agent\.venv\Scripts\python.exe -I tests\voice\agent_test.py report <folder with every out folder>

GitHub runs this on every push (.github/workflows/tests.yml), one free PC per kind of sound. It starts the real
bolt_agent.py and talks to it exactly as Bolt does, with sounds going into its pretend microphone.
"""
import json, os, queue, subprocess, sys, tempfile, threading, time, wave
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
AGENT = Path(os.environ.get("BOLT_AGENT_DIR") or HERE.parents[1] / "agent")      # BOLT_AGENT_DIR: an installed Bolt

SAY = ["what time is it", "open downloads", "set the brightness to sixty percent", "close calculator", "turn on bluetooth",
       "play some relaxing music on youtube", "make a folder called taxes in documents", "shut down the laptop",
       "tell me when my battery drops to fifteen percent", "what is the weather in hyderabad today",
       "put chrome on the left and notepad on the right", "set a timer for ten minutes"]
IGNORE = ["I told Bob to open the downloads folder and play some music", "a word about the report, he bought a boat and a bowl yesterday",
          "hey there, hold on, we were about to leave", "the airport is about an hour away, let me know when you get there"]


BUSY = 1.0      # processor cores in use while only waiting for "Hey Bolt" with talk in the room; more is a bug (it once was 6: docs/DEVLOG.md)


def cpu_seconds(pid: int) -> float:
    """Processor time so far of a program and what it started (a venv's python.exe only starts the real one)."""
    ps = (f"$a=@({pid}); $all=Get-CimInstance Win32_Process; do {{ $n=$a.Count; $a=@($all | ? {{ $a -contains $_.ProcessId -or $a -contains $_.ParentProcessId }} | % ProcessId) }} "
          "while ($a.Count -gt $n); ($all | ? { $a -contains $_.ProcessId } | % { $_.KernelModeTime + $_.UserModeTime } | measure -Sum).Sum")
    return float(subprocess.run(["powershell", "-NoProfile", "-c", ps], capture_output=True, text=True).stdout.strip()) / 1e7


def run(sound: str, out: Path, limit=99) -> int:
    from run_voice_tests import heard_score
    from spoken import OTHERS, VOICES, Speaker
    out.mkdir(parents=True, exist_ok=True)
    sp, voices, jobs = Speaker(), VOICES.get(sound, OTHERS), []
    for i, text in enumerate((SAY * 2 + IGNORE) if limit >= 28 else SAY[:limit] + IGNORE[:1]):
        wake, wav = text not in IGNORE, out / f"{sound}-{i:02d}.wav"
        jobs.append((text, wake, wav, sp.make(wav, text, sound, i, wake=wake, voice=voices[i % len(voices)])))
    del sp
    mic = Path(tempfile.mkdtemp())
    env = os.environ | {"BOLT_TEST_MIC": str(mic), "PYTHONIOENCODING": "utf-8", "HF_HUB_OFFLINE": "1"}
    log = open(out / f"{sound}-agent.log", "w", encoding="utf-8")
    p = subprocess.Popen([sys.executable, "-I", "-u", str(AGENT / "bolt_agent.py"), "--wake"], env=env, cwd=AGENT, text=True, encoding="utf-8",
                         stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log)
    q: "queue.Queue[dict]" = queue.Queue()

    def read():
        for line in p.stdout:
            m = json.loads(line)
            if m["t"] in ("ready", "wake", "heard", "error"):
                q.put(m)
        q.put({"t": "exit"})

    threading.Thread(target=read, daemon=True).start()

    def wait(kinds, secs):
        end = time.monotonic() + secs
        while (left := end - time.monotonic()) > 0:
            try:
                m = q.get(timeout=left)
            except queue.Empty:
                return None
            if m["t"] == "error":
                print("agent:", m["msg"], flush=True)
            if m["t"] == "exit":
                sys.exit("the voice agent stopped; see the agent log")
            if m["t"] in kinds:
                return m
        return None

    def play(wav):
        tmp = mic / "next.tmp"
        tmp.write_bytes(wav.read_bytes())
        os.replace(tmp, mic / "voice-test.wav")

    ready = wait({"ready"}, 180)
    if not ready or not ready["wake"]:
        sys.exit(f"the voice agent didn't start with the wake word on: {ready}")
    time.sleep(12)                                    # the reply voice loads in the background; don't test over it
    # talk without a pause that isn't for Bolt: that is when it listens hardest
    talk = out / "talk.wav"
    with wave.open(str(next(wav for _, wake, wav, _ in jobs if not wake))) as a, wave.open(str(talk), "wb") as b:
        b.setparams(a.getparams())
        once, times = a.getnframes() / a.getframerate(), 1 + int(14 * a.getframerate() / a.getnframes())
        b.writeframes(a.readframes(a.getnframes()) * times)
    play(talk)
    over = time.monotonic() + once * times + 1.5
    time.sleep(2)
    t0, before = time.monotonic(), cpu_seconds(p.pid)
    time.sleep(8)
    waiting = (cpu_seconds(p.pid) - before) / (time.monotonic() - t0)
    print(f"::notice title=Waiting ({sound})::{waiting:.2f} processor cores in use while waiting for Hey Bolt (at most {BUSY})", flush=True)
    time.sleep(max(0, over - time.monotonic()))
    while not q.empty():
        q.get_nowait()
    results = []
    for text, wake, wav, voice in jobs:
        with wave.open(str(wav)) as w:
            secs = w.getnframes() / w.getframerate()
        woke, heard = 0, None
        for attempt in (1, 2) if wake else (1,):
            t0 = time.monotonic()
            play(wav)
            if wait({"wake"}, secs + 1.5):
                heard, woke = wait({"heard"}, 40), attempt
                time.sleep(max(0, secs - (time.monotonic() - t0)) + 0.5)
                while not q.empty():                  # a second wake inside the same sound
                    q.get_nowait()
                if woke:
                    break
                heard = None
        said = (heard or {}).get("text", "")
        score = heard_score(text, said) if wake and woke else None
        ok = (woke and score >= 0.85) if wake else not woke
        results.append({"sound": sound, "voice": voice, "wav": wav.name, "say": text, "ignored": not wake, "woke": woke, "heard": said, "heard_score": score,
                        "pass": bool(ok), "problems": [] if ok else ["woke up"] if not wake else ["didn't wake"] if not woke else ["heard it wrong"],
                        "answer": "", "total_ms": None, "stt_ms": (heard or {}).get("ms")})
        print("PASS" if ok else "FAIL", f"woke={woke}", f"[{voice}]", text, "->", said, flush=True)
    p.stdin.write('{"t":"quit"}\n'); p.stdin.flush()
    try:
        p.wait(10)
    except subprocess.TimeoutExpired:
        p.kill()
    (out / f"{sound}.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")
    return 1 if waiting > BUSY else 0


def report(root: Path) -> int:
    from spoken import CONDITIONS
    from spoken_report import write_report
    results = []
    for name in CONDITIONS:
        for f in root.rglob(f"{name}.json"):
            for r in json.loads(f.read_text(encoding="utf-8")):
                results.append(r | {"wav": str(f.parent / r["wav"])})
    if not results:
        sys.exit("no results found")
    page = write_report(results, root, name="results", app=False)
    lines = ["## Bolt voice tests", "", "| Sound | Woke first time | Woke in two tries | Heard right, once awake | Ignored other talk |", "|---|---|---|---|---|"]
    totals = [[0, 0] for _ in range(4)]
    for name in [*dict.fromkeys(r["sound"] for r in results)]:
        t = [r for r in results if r["sound"] == name and not r["ignored"]]
        i, w = [r for r in results if r["sound"] == name and r["ignored"]], [r for r in t if r["woke"]]
        cells = [(sum(r["woke"] == 1 for r in t), len(t)), (len(w), len(t)), (sum(r["heard_score"] >= 0.85 for r in w), len(w)), (sum(not r["woke"] for r in i), len(i))]
        for k, (a, b) in enumerate(cells):
            totals[k][0] += a; totals[k][1] += b
        lines.append(f"| {CONDITIONS[name][0]} | " + " | ".join(f"{a} / {b}" for a, b in cells) + " |")
        print(f"::notice title={CONDITIONS[name][0]}::woke first time {cells[0][0]}/{cells[0][1]}, in two tries {cells[1][0]}/{cells[1][1]}, heard right {cells[2][0]}/{cells[2][1]}, ignored other talk {cells[3][0]}/{cells[3][1]}")
    lines.append("| **All** | " + " | ".join(f"**{a} / {b}**" for a, b in totals) + " |")
    wrong = [r for r in results if not r["pass"]]
    if wrong:
        lines += ["", f"<details><summary>{len(wrong)} that went wrong</summary>", "", "| Sound | Voice | Said | Heard | Problem |", "|---|---|---|---|---|"]
        lines += [f"| {r['sound']} | {r['voice']} | {r['say']} | {r['heard'].replace('|', '/')} | {'; '.join(r['problems'])} |" for r in wrong] + ["", "</details>"]
    text = "\n".join(lines) + "\n"
    print(text)
    if s := os.environ.get("GITHUB_STEP_SUMMARY"):
        Path(s).write_text(text, encoding="utf-8")
    print("results page:", page)
    return 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.exit(run(sys.argv[2], Path(sys.argv[3]).resolve(), *map(int, sys.argv[4:5])) if sys.argv[1] == "run" else report(Path(sys.argv[2]).resolve()))
