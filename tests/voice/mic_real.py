r"""A real microphone that comes and goes, on GitHub's throwaway PCs only (they have no sound card, and this installs and switches off a virtual one).

    python -I tests/voice/mic_real.py <folder of LABSN/sound-ci-helpers> <out folder>

Starts Bolt's voice without a microphone, plugs one in, says "Hey Bolt, what time is it" into it, pulls it out, plugs it in and asks again.
.github/workflows/microphone.yml runs it. mic_test.py checks the same steps anywhere, with a pretend sound library.
"""
import json, os, queue, subprocess, sys, threading, time, winsound
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
AGENT = HERE.parents[1] / "agent"
SAY = "what time is it"


def ps(command: str, secs=240) -> str:
    r = subprocess.run(["pwsh", "-NoProfile", "-c", command], capture_output=True, text=True, timeout=secs)
    return (r.stdout + r.stderr).strip()


def main(helper: Path, out: Path) -> int:
    if not os.environ.get("GITHUB_ACTIONS"):
        sys.exit("Only for GitHub's test PCs: this installs a sound card and switches it off.")
    from run_voice_tests import heard_score
    from spoken import OTHERS, VOICES, Speaker
    out.mkdir(parents=True, exist_ok=True)
    wavs, sp = [], Speaker()
    for i in range(3):
        wavs.append(out / f"ask-{i}.wav")
        sp.make(wavs[-1], SAY, "clear", i, wake=True, voice=VOICES.get("clear", OTHERS)[i])
    del sp
    rows, log = [], open(out / "agent.log", "w", encoding="utf-8")

    def check(what, ok, note=""):
        rows.append(bool(ok))
        print("PASS " if ok else "FAIL ", what, note, flush=True)

    p = subprocess.Popen([sys.executable, "-I", "-u", str(AGENT / "bolt_agent.py"), "--wake"], env=os.environ | {"PYTHONIOENCODING": "utf-8", "HF_HUB_OFFLINE": "1"},
                         cwd=AGENT, text=True, encoding="utf-8", stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log)
    q: "queue.Queue[dict]" = queue.Queue()

    def read():
        for line in p.stdout:
            if (m := json.loads(line))["t"] in ("ready", "wake", "heard", "error", "mic"):
                q.put(m)

    threading.Thread(target=read, daemon=True).start()

    def wait(kind, secs, **want):
        end = time.monotonic() + secs
        while (left := end - time.monotonic()) > 0 and p.poll() is None:
            try:
                m = q.get(timeout=min(left, 1))
            except queue.Empty:
                continue
            if m["t"] == "error":
                print("agent:", m["msg"], flush=True)
            if m["t"] == kind and all(m.get(k) == v for k, v in want.items()):
                return m
        return None

    def ask(what):
        for wav in wavs:
            while not q.empty():
                q.get_nowait()
            try:
                winsound.PlaySound(str(wav), winsound.SND_FILENAME)      # out of the virtual speaker, into the virtual microphone
            except RuntimeError as e:
                print("Windows:", e, flush=True)
                time.sleep(3)
                continue
            if wait("wake", 3) and (m := wait("heard", 30)):
                if heard_score(SAY, m["text"]) >= .85:
                    return check(what, True, repr(m["text"]))
                print("heard", repr(m["text"]), flush=True)
        check(what, False)

    def timed(what, secs, **want):
        t0 = time.monotonic()
        check(what, wait("mic", secs, **want), f"after {time.monotonic() - t0:.0f} s")

    check("No microphone at the start: Bolt says so", wait("mic", 120, ok=False))
    check("... and its voice starts all the same", (m := wait("ready", 120)) and m["wake"])
    print(ps(f"& '{helper / 'windows' / 'setup_sound.ps1'}'")[-900:], flush=True)
    import ctypes
    if not ctypes.windll.winmm.waveInGetNumDevs():
        p.kill()
        sys.exit("The virtual sound card didn't install, so this says nothing about Bolt")
    timed("Plugged in: Bolt notices", 40, ok=True)
    time.sleep(12)                                            # its reply voice loads meanwhile
    ask("It hears a request through it")
    # Windows won't switch the card itself off while it's in use. Its microphone can go, as when a headset is unplugged; or the whole sound service
    there = ctypes.windll.winmm.waveInGetNumDevs
    ends = "Get-PnpDevice -Class AudioEndpoint | ? { $_.FriendlyName -match 'CABLE' -and $_.InstanceId -match '0\\.0\\.1\\.' }"
    ways = [("its microphone", f"{ends} | Disable-PnpDevice -Confirm:$false; ({ends}).Status", f"{ends} | Enable-PnpDevice -Confirm:$false; ({ends}).Status"),
            ("Windows' sound", "Stop-Service AudioSrv -Force; (Get-Service AudioSrv).Status", "Start-Service AudioSrv; (Get-Service AudioSrv).Status")]
    pulled = 0
    for name, off, on in ways:
        while not q.empty():
            q.get_nowait()
        print(name, "off:", ps(off), flush=True)
        time.sleep(1)
        if there():
            print(name, "is still there for Windows, so this way says nothing about Bolt:", ps(on), flush=True)
            continue
        pulled += 1
        timed(f"Pulled out while Bolt runs ({name}): it notices", 40, ok=False)
        check("... and goes on running", p.poll() is None)
        print(name, "on:", ps(on), flush=True)
        timed(f"Back in ({name}): it notices", 60, ok=True)
        time.sleep(2)
        ask(f"It hears a request again ({name})")
    check("The microphone could be pulled out at all", pulled)
    print(ps("Restart-Service AudioSrv -Force; (Get-Service AudioSrv).Status"), flush=True)      # what a driver update does
    time.sleep(20)
    ask("It hears a request after Windows' sound was restarted")
    try:
        p.stdin.write('{"t":"quit"}\n'); p.stdin.flush(); p.wait(10)
    except (subprocess.TimeoutExpired, OSError):
        p.kill()
    log.close()
    print("--- agent log"); print((out / "agent.log").read_text(encoding="utf-8")[-3500:])
    print(f"{sum(rows)} of {len(rows)} passed")
    return int(not all(rows))


if __name__ == "__main__":
    sys.exit(main(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()))
