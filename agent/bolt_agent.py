r"""Bolt Voice agent: microphone, wake word, speech to text, and playing spoken replies, all on this PC.

Replies are either made here by the natural voice (natural_voice.py, Kokoro), or made by Bolt with a Windows
voice and sent here as WAV audio.

Started by Bolt (the island) with stdin/stdout redirected; it talks JSON lines and nothing else on stdout.
Nothing leaves the machine: no network access is used after setup_models.py has run.

Shell -> agent                          Agent -> shell
  {"t":"listen"}                          {"t":"ready","wake":bool,"voices":[...]}  natural voices installed
  {"t":"cancel"}                          {"t":"wake"}                      wake word heard
  {"t":"say","wav":"<base64>"}           {"t":"state","s":"listening"|"understanding"|"speaking"|"idle"}
  {"t":"match","id":n,"texts":[...]}     {"t":"matched","id":n,"results":[{"phrase":"..."|"","score":x}]}
  {"t":"say","text":"...","voice":"af_heart"}   natural voice (natural_voice.py, Kokoro)
  {"t":"hints","words":[...],"names":[...]} (no reply) artists the user plays, people the user taught Bolt
  {"t":"quit"}                            {"t":"level","v":0.0-1.0}         mic or voice loudness, ~12 per second
                                          {"t":"heard","text":"...","ms":n} final transcript ("" = nothing heard); "maybe": ["..."] other versions, if it was close
                                          {"t":"spoken"}                    reply finished (or was cut off)
                                          {"t":"spoken","failed":true}      nothing was said: natural voice not
                                                                            available, so Bolt uses a Windows voice
                                          {"t":"mic","ok":bool}             there's a microphone / there's none (microphone.py)
                                          {"t":"error","msg":"..."}
"""
import base64, collections, io, json, os, queue, re, sys, threading, time, traceback, wave
from pathlib import Path

import numpy as np
import sounddevice as sd

# Whisper's threads otherwise keep spinning for 200 ms after each piece of work. The ear works every 160 ms while Bolt waits, so they never
# rested: 6.5 processor cores for nothing on an i5-13450HX, 0.4 like this, and the speech is written down as fast (2026-12-24).
os.environ.setdefault("KMP_BLOCKTIME", "0")

ROOT = Path(__file__).resolve().parent
MODELS = ROOT / "models"
RATE = 16000
FRAME = 1280                      # 80 ms, what openWakeWord expects
PRE_ROLL = 19                     # frames kept from before the wake (1.5 s): "Hey Bolt" and words said straight after it
VAD_FRAMES = 12                   # the voice detector looks at the last 0.96 s, so it has some context
UNSURE = -0.4                     # Whisper alone, less sure of its words than this: against -0.5 it stops 200 more wrong ones and 38 right ones of 2,634 requests by real people (2026-12-27)
DOUBT = -4.0                      # a wake with ear + strict check below this may not have been "Hey Bolt" at all: see _meant_for_me
MORE_THAN_WAKE = 0.9              # seconds of talk that are more than "Hey Bolt" alone
QUIET_S = 0.7                     # this much silence means the user has finished
NOISY_DB = 28.0                   # "Hey Bolt" less than this much louder than the room: follow the user's voice (follow.py)
NOISY_QUIET_S = 0.65              # the same in a noisy room, where only the user's own voice counts
SAME_VOICE = 0.25                 # how sure the follower must be that it's still the user (0.3 cut off 11% of sentences early, this 7%)
NOISY_LEAD = 8                    # frames kept before the user's first word there
GO_ON = True                      # nothing understood there: somebody else's words, so go on listening for the user's
NOISY_LONGEST_S = 16.0            # but not longer than this in all
KEEP_AFTER = 8                    # frames kept after the user's last word
CLOSER = 4, 3                     # the same two for a second try, when nothing was understood: less of the others (None: no second try)
END_OF_BOLT = 12                  # frames of talk after waking that may be just the rest of "Bolt" (1 s, for slow voices and echo)
# what the speech models write for a scrap of sound; nobody says "Hey Bolt" and then only this
SCRAP = re.compile(r"(yeah|yes|okay|ok|thank you|thanks|hm+|m|oh|no|you|bye|so|and|uh|um|right|well|hello|hey|hi|i|a|the)?[ .!?,]*", re.I)


def _make_chime() -> np.ndarray:
    """Two soft rising notes (~0.17 s): "I'm listening". Faded in and out so it doesn't click."""
    parts = []
    for hz, dur in ((880, 0.07), (1320, 0.10)):
        t = np.arange(int(RATE * dur)) / RATE
        env = np.minimum(1, np.minimum(t, dur - t) / 0.012)
        parts.append(np.sin(2 * np.pi * hz * t) * env * 0.22)
    return (np.concatenate(parts) * 32767).astype(np.int16)


CHIME = _make_chime()


# "Hey Bolt, open the calculator" written as "We won't open the calculator", "They both put..." or "Revolt. Close...": only right
# before a word that gives an order, so "he bought a boat" stays as it is
ORDER = r"(?:open|close|play|pause|stop|start|set|turn|make|create|put|move|rename|copy|delete|remove|find|show|tell|remind|take|lock|mute|unmute|skip|switch|minimi[sz]e|maximi[sz]e|shut|restart|launch)"
ODD_WAKE = re.compile(r"\W*(?:(?:we|he|hey|hay|they|he'll)\W+(?:won't|bolts?|bought|boats?|both|bold|bald|vote|bowled|bowl|bulb)|revolt|behold|he ?bold|hay ?bolt|hi ?bold|ha ?bold)\b\W*(?="
                      + ORDER + r"\b(?!ed|ing))", re.I)


ONLY_WAKE = re.compile(r"\W*(?:(?:hey|hi|he|a|hay)\W+)?(?:bolt[sz]?|bot|bold|boat|bowl|both|bald|vault|volt)?\W*", re.I)       # "Hey Bolt," and nothing after it


def without_wake(text: str) -> str:
    """The recording starts with "Hey Bolt", which speech to text sometimes writes as "Open the Bolt." or "To see Bolt,".
    Everything up to the first "Bolt" goes, if it's near the start and a request follows. So does a short "Hey bot." or
    "He bought." at the very start: a soft "l" is often written that way."""
    m = (re.match(r"\W*(?:[\w']+\W+){0,6}?bolt\b\W*(?=\w)", text, re.I)
         or re.match(r"\W*(?:tables?|people)\b\W*(?=\w)", text, re.I)         # "Hey Bolt" in noise
         or re.match(r"\W*(?:hey|he|hi|high|hay|heh)\b\W+\w+\s*[.,!?]+\s*(?=\w+\W+\w)", text, re.I))
    m = m or ODD_WAKE.match(text)
    return text[m.end():] if m else text


_out_lock = threading.Lock()
_stdout = sys.stdout
sys.stdout = sys.stderr           # stray prints from libraries must never corrupt the protocol


def send(**msg):
    line = json.dumps(msg, separators=(",", ":"))
    with _out_lock:
        _stdout.write(line + "\n")
        _stdout.flush()


def log(*a):
    print(time.strftime("%H:%M:%S"), *a, file=sys.stderr, flush=True)



sys.path.insert(0, str(ROOT))          # -I leaves the script folder off the path
from pc import ROOMY_GB, memory_gb, words  # noqa: E402

REST_AFTER = 120     # seconds


class Agent:
    def __init__(self, wake_path: Path | None):
        self.mode = "wake" if wake_path else "idle"     # idle | wake | listen | busy
        self.frames: "queue.Queue[np.ndarray]" = queue.Queue(maxsize=200)     # mic -> audio loop
        self.heard_q: "queue.Queue[np.ndarray]" = queue.Queue(maxsize=400)    # audio loop -> listener
        self.cancel = threading.Event()
        self.speaking = threading.Event()
        self.lock = threading.Lock()
        self.words = threading.Lock()                  # one sentence is written down at a time: the microphone's or a phone's

        t0 = time.perf_counter()
        sys.path.insert(0, str(ROOT))                  # -I leaves the script folder off the path
        import hearing
        self.whisper = hearing.load(MODELS / "whisper-small.en", max(2, (os.cpu_count() or 4) // 2))
        log(f"whisper loaded in {time.perf_counter() - t0:.1f}s")

        from faster_whisper.vad import get_vad_model
        self.vad = get_vad_model()                                             # Silero, part of faster-whisper
        if wake_path:
            import ear as ears
            from follow import Follower
            from wake_check import WakeCheck, Waker, load_judge
            self.checker = WakeCheck.load(MODELS, max(2, (os.cpu_count() or 4) // 2))
            ear = ears.load(self.checker.w, MODELS)
            self.waker, self.follower = Waker(ear), Follower(ear, MODELS / "hey_bolt_follow.onnx")
            self.judge = load_judge(self.whisper, MODELS)
            self.waker.judged = self.judge is not None
            if self.judge:                                         # once for nothing: is this a slow PC? (and the slow first time is over)
                self.judge.scores([np.zeros(32000, np.float32)])
                t0 = time.perf_counter()
                self.judge.scores([np.zeros(32000, np.float32)])
                self.waker.took((time.perf_counter() - t0) * 1000, 2)
            self.waker.vad = self.vad
        self.load_cleaner()
        self.recent: "collections.deque[np.ndarray]" = collections.deque(maxlen=25)      # 2 s

        self.oww = None
        if wake_path:
            from openwakeword.model import Model
            self.oww = Model(wakeword_models=[str(wake_path)], inference_framework="onnx",
                             melspec_model_path=str(MODELS / "oww" / "melspectrogram.onnx"),
                             embedding_model_path=str(MODELS / "oww" / "embedding_model.onnx"))
            log("wake word model loaded:", wake_path.name)

        from microphone import Microphone
        self.mic = Microphone(RATE, FRAME, self._on_audio, lambda there: send(t="mic", ok=there), log)
        self.mic.open()                                # none there: it waits for one
        threading.Thread(target=self.mic.watch, daemon=True).start()

    # ------------------------------------------------------------------ audio in
    _test_until = 0.0

    def test_mic(self, folder: Path):
        """Dev only (Bolt sets BOLT_TEST_MIC while its tests are on): a voice-test.wav dropped in the folder is heard
        as if it came from the microphone, in real time. The real microphone is ignored until 40 s after the last one,
        so the room can't change a test. tests/voice/run_voice_tests.py --spoken writes these files."""
        src, rng = folder / "voice-test.wav", np.random.default_rng(1)
        while True:
            time.sleep(0.05)
            if not src.exists():
                continue
            nxt = time.monotonic()
            while nxt < self._test_until or src.exists():
                if src.exists():
                    try:
                        with wave.open(str(src)) as w:
                            assert (w.getframerate(), w.getnchannels(), w.getsampwidth()) == (RATE, 1, 2), "need 16 kHz mono 16-bit"
                            pcm = np.frombuffer(w.readframes(w.getnframes()), np.int16)
                        log(f"TEST MIC: playing {len(pcm) / RATE:.1f}s")
                    except Exception as e:  # noqa: BLE001
                        log("TEST MIC: bad file:", e); pcm = np.zeros(0, np.int16)
                    src.unlink(missing_ok=True)
                    self._test_until = time.monotonic() + len(pcm) / RATE + 40
                else:
                    pcm = rng.normal(0, 12, FRAME).astype(np.int16)      # a silent room between tests
                for i in range(0, len(pcm), FRAME):
                    f = pcm[i:i + FRAME]
                    self._push(np.pad(f, (0, FRAME - len(f))))
                    nxt = max(nxt + FRAME / RATE, time.monotonic() - 0.5)
                    time.sleep(max(0, nxt - time.monotonic()))
            log("TEST MIC: back to the real microphone")

    def _on_audio(self, block):
        if time.monotonic() >= self._test_until:
            self._push(block)

    def _push(self, f):
        if self.mode in ("wake", "listen"):
            try:
                self.frames.put_nowait(f)
            except queue.Full:
                pass

    def audio_loop(self):
        while True:
            f = self.frames.get()
            if f is None:
                return
            if self.mode == "listen":
                try: self.heard_q.put_nowait(f)
                except queue.Full: pass
            elif self.mode == "wake" and self.oww is not None:
                try:
                    top = float(max(self.oww.predict(f).values(), default=0))
                    self._diag(f)
                    self._wake_frame(f, top)
                except Exception:  # noqa: BLE001 - without this loop Bolt is deaf until it's restarted
                    log("listening for the wake word failed, starting it afresh:", traceback.format_exc())
                    self.maybe = None
                    self.recent.clear()

    def _wake_frame(self, f, top):
        """One frame while waiting for "Hey Bolt". A "maybe" is checked quietly while the sound since then is kept."""
        self.recent.append(f)
        if self.maybe:
            self.maybe["after"].append((f, top))
            if "ok" not in self.maybe["answer"]:
                return
            was, self.maybe = self.maybe, None
            if was["answer"]["ok"]:
                self._wake(was["before"], [x for x, _ in was["after"]], was["answer"].get("total", 0) < DOUBT)
                return
            self.recent = collections.deque(was["recent"], maxlen=self.recent.maxlen)
            for x, t in was["after"]:                  # it wasn't, but it may have been said since
                if self.mode == "wake":
                    self._wake_frame(x, t)
                else:
                    self.heard_q.put_nowait(x)
            return
        fired, ear = self.waker.feed(top, lambda: np.concatenate(self.recent).astype(np.float32) / 32768)
        if not fired:
            return
        from wake_check import person_heard, room_level
        sound = np.concatenate(self.recent).astype(np.float32) / 32768
        room, person = room_level(sound), person_heard(self.vad, sound)
        if fired == "sure" and not self.waker.surely(ear, room):
            fired = "maybe"                            # a very quiet room: the strict check has to agree
            self.waker.turned_down()
        log(f"wake word: {fired} (ear {ear:.1f}, first listener {top:.3f}, room {room:.4f}, person {person:.2f})")
        if person < self.waker.PERSON:
            self.waker.turned_down()                   # nobody is talking
            return
        before = list(self.recent)[-PRE_ROLL:]
        if fired == "sure":
            self._wake(before)
        else:
            self.maybe = {"before": before, "recent": list(self.recent), "after": [], "answer": {}}
            threading.Thread(target=self._check, args=(self.waker.moments(sound), ear, self.maybe["answer"], room, sound), daemon=True).start()

    maybe = None                         # the wake being checked right now

    def _wake(self, before, after=(), doubt=False):
        self.oww.reset()
        self.waker.reset()
        if self.speaking.is_set():
            self.cancel.set()                          # "Hey Bolt" while it talks: stop talking
        send(t="wake")
        self.start_listening(before, after, doubt)
        self.recent.clear()

    _d_t, _d_rms = 0.0, 0.0

    def _diag(self, f):
        """Diagnostics only: a once-a-minute mic level, so a wake word that never fires can be told apart from a microphone
        that sends nothing."""
        now = time.monotonic()
        self._d_rms = max(self._d_rms, float(np.sqrt(np.mean((f.astype(np.float32) / 32768) ** 2))))
        if now - self._d_t >= 60:
            if self._d_t:
                log(f"wake check: listening, loudest mic level in last minute {self._d_rms:.3f}")
            self._d_t, self._d_rms = now, 0.0

    # ------------------------------------------------------------------ listening
    doubt = False                        # the wake that started this was doubtful

    def start_listening(self, before=(), after=(), doubt=False):
        """before: the sound just before the wake word fired, so "Hey Bolt what time is it" in one breath is whole.
        after: what was said since, while a quiet check ran."""
        with self.lock:
            if self.mode == "listen":
                return
            self._drain()                              # before the mode changes, or the first words are thrown away
            for f in after:
                self.heard_q.put_nowait(f)
            self.mode, self.maybe, self.doubt = "listen", None, doubt
        self.cancel.clear()
        self.used = time.monotonic()
        self.warm_up()
        threading.Thread(target=self._listen, args=(before,), daemon=True).start()

    def _drain(self):
        while not self.heard_q.empty():
            try: self.heard_q.get_nowait()
            except queue.Empty: break

    def _is_speech(self, frames) -> bool:
        """Silero on the last second of sound; true when someone was talking in the newest ~0.1 s."""
        x = np.concatenate(frames[-VAD_FRAMES:])
        x = np.pad(x, (max(0, VAD_FRAMES * FRAME - len(x)), 0))
        return float(self.vad(x)[-3:].max()) >= 0.5

    @staticmethod
    def _meant_for_me(raw: str, text: str) -> bool:
        """After a doubtful wake: is "Bolt" in what was said, or does it start the way requests do? "Perfect.", said to somebody else in the
        room, once woke Bolt and got an answer (2026-12-23). Of 3,249 wakes in two exams, 1 right request would be lost to this."""
        from two_minds import is_command, starts_well
        return not text.strip() or bool(re.search(r"\bbolt", raw, re.I)) or starts_well(text) or is_command(text)

    def _said_already(self, heard) -> str:
        """The request, if it was over before Bolt woke. A slow PC wakes up to 0.6 s late, and a fast "Hey Bolt turn off Bluetooth" was
        then taken for a "Hey Bolt" with nothing after it (6 of 150 fast speakers, 2026-12-23)."""
        x = np.concatenate(heard)
        x = np.pad(x, (-len(x) % 512, 0))
        voiced = float((self.vad(x) >= 0.5).sum()) * 512 / RATE
        if voiced < MORE_THAN_WAKE:
            return ""
        text = self.transcribe(x)
        rest = without_wake(text)
        log(f"said before waking? {voiced:.1f}s of talk: {words(text)}")
        return rest if rest != text and not SCRAP.fullmatch(rest.strip()) else ""

    noisy_db = NOISY_DB
    follower = waker = judge = None                                    # Follower: tells the user's voice from others' (follow.py)
    def _check(self, sounds, ear, answer, room, whole):
        """The judge and the strict check of a "maybe", on its own thread. Fills `answer`."""
        try:
            t0 = time.perf_counter()
            score = -99.0
            if self.judge:
                judge, said = self.judge.scores([whole])
                self.waker.took((time.perf_counter() - t0) * 1000)
                asked = []                                     # what the plain speech model said, if it was asked
                margin = self.waker.margin(ear, judge, said, room, lambda: asked.append(self.checker.plain(whole)) or asked[0])
                answer["total"], answer["ok"], why = DOUBT + margin - self.waker.UNSURE, margin >= 0, f"judge {judge:.1f}, words {said:.1f}"
                why += f", plain {asked[0]:.1f}" if asked else ""
            else:
                for sound in sounds:
                    score = max(score, self.checker.score(sound))
                    if self.waker.passes(ear, score, room):
                        break
                answer["total"], answer["ok"], why = ear + score, self.waker.passes(ear, score, room), f"{score:.1f}"
            log(f"wake check: {why} with ear {ear:.1f}: {'yes' if answer['ok'] else 'no'}, in {int((time.perf_counter() - t0) * 1000)} ms")
        except Exception as e:  # noqa: BLE001 - a broken check must never make Bolt deaf
            log("wake check failed:", e)
            answer["ok"] = True

    def _listen(self, before=()):
        """Waits up to 6 s for speech, then stops after QUIET_S without any (max 12 s). A chime says it's listening.

        Speech is found by a voice detector, not loudness. Until 2026-12-22 the first sound after the wake word was
        taken as the room's noise level; someone still talking ("Hey Bolt what time is it") was then the noise, and
        20 of 24 such requests were lost."""
        send(t="state", s="listening")
        log("listening")
        from microphone import speaker
        try:
            with self.mic.sound:
                sd.play(CHIME, RATE, device=speaker())
        except Exception as e:  # noqa: BLE001
            log("chime failed:", e)
        dt = FRAME / RATE
        audio = [f.astype(np.float32) / 32768 for f in before]
        talked, speech, quiet, waited = 0, False, 0.0, 0.0
        has_wake = bool(audio)                         # is "Hey Bolt" still at the start of the recording?
        heard = list(audio)                            # everything, for the voice detector; `audio` loses the quiet parts
        early = ""                                     # a request that was already over when Bolt woke
        ready = None                                   # what was said, if it had to be written down to know whether that was all
        follow, end, same = None, 0, True                          # end: how much of `audio` the user had said when last heard
        if self.follower and has_wake and self.follower.start(np.concatenate(audio)) < NOISY_DB:
            follow, audio = self.follower, audio[-11:]      # a noisy room: keep "Hey Bolt" itself, not what others said before it
        nothing, lead = 0, 0                           # lead: frames kept before the user's first word
        while not self.cancel.is_set():
            try:
                f = self.heard_q.get(timeout=0.5)
                nothing = 0
            except queue.Empty:
                nothing += 1
                if nothing >= 6:                       # 3 s without any sound at all: the microphone was unplugged
                    log("no sound comes in any more")
                    break
                continue
            x = f.astype(np.float32) / 32768
            audio.append(x); heard.append(x)
            rms = float(np.sqrt(np.mean(x * x)) + 1e-7)
            talking = self._is_speech(heard)
            if follow and talking:
                if len(heard) % (self.waker.every if self.waker else 1) == 0:             # on a slow PC, not for every frame
                    same = follow.talking(np.concatenate(heard[-25:])) >= SAME_VOICE
                talking = same
            send(t="level", v=round(min(1.0, rms * 12), 3) if talking else 0.0)
            if talking:
                talked, quiet, end = talked + 1, 0.0, len(audio)
                speech = speech or talked >= 3         # 0.24 s: longer than the end of "Bolt" itself
            else:
                quiet += dt
                if not speech:
                    waited += dt
                    if quiet >= 0.4 and has_wake and (follow is None or follow.quiet_now(np.concatenate(heard[-4:])) >= NOISY_DB) \
                            and (early := self._said_already(heard)):
                        audio, follow = heard, None    # (all talk and no pause before the wake looks like a noisy room, too)
                        break
                    if quiet >= 0.4:                   # a real pause: "Hey Bolt" is over, keep a short lead-in only
                        lead = 4 if follow is None else max(4, min(NOISY_LEAD, int(quiet / dt)))
                        talked, audio, has_wake = 0, audio[-lead:], False      # all quiet, no "Bolt" left in it
            if speech and quiet >= (QUIET_S if follow is None else NOISY_QUIET_S):
                go_on = GO_ON and follow is not None and len(heard) * dt < NOISY_LONGEST_S
                if has_wake and talked <= END_OF_BOLT or go_on:
                    # Bolt often wakes before "Bolt" is over, and people wait a moment after "Hey Bolt". Was that all so far? The microphone
                    # goes on filling heard_q meanwhile, so nothing is lost (until 2026-12-27 it ended here with "Hey Bolt,")
                    try:
                        with self.words:
                            ready = self.transcribe(np.concatenate(audio)) if follow is None else self._in_a_crowd(audio, end, lead)
                    except Exception:  # noqa: BLE001 - below it is tried again, and there it is reported
                        break
                    if ONLY_WAKE.fullmatch(ready) or go_on and SCRAP.fullmatch(ready.strip()):
                        log("only the wake word so far" if has_wake else "nothing for me so far")
                        lead = 4 if follow is None else NOISY_LEAD
                        ready, speech, talked, audio, has_wake = None, False, 0, audio[-lead:], False
                        continue
                break
            if not speech and waited >= 6.0:
                break
            if len(audio) * dt >= 13.5:
                break
        send(t="level", v=0)
        with self.lock:
            self.mode = "busy"
        if self.cancel.is_set():
            self._rest()
            return
        if not speech and not early:
            send(t="notme") if self.doubt else send(t="heard", text="", ms=0)
            self._rest()
            return
        send(t="state", s="understanding")
        t0 = time.perf_counter()
        if follow and speech:
            whole, audio = audio, audio[: end + KEEP_AFTER]     # others may still be talking
        pcm = np.concatenate(audio)
        self.words.acquire()
        try:
            text = raw = early or (ready if ready is not None else self._in_a_crowd(whole, end, lead) if follow else self.transcribe(pcm))
            if has_wake and not early:
                text = without_wake(text)
            if follow and SCRAP.fullmatch(text.strip()):
                # it lost the user's voice. Not a second try with the whole recording: that wrote down what somebody else said (2026-12-23)
                log(f"only {words(text)} from {len(audio) * dt:.1f}s in a noisy room: not heard")
                text = ""
            guess, text = text, self.known_command(pcm, text) if text.strip() else ""
            if self.unsure and text == guess and text:               # better "I didn't catch that" than doing something nobody asked for
                log(f"too unsure of {words(text)}: not heard")
                text = ""
            if self.doubt and not early and not self._meant_for_me(raw, text):
                log(f"a doubtful wake, then {words(text)}: that wasn't for me")
                send(t="notme")
                self._rest()
                return
        except Exception as e:  # noqa: BLE001
            send(t="error", msg=f"speech to text failed: {e}")
            self._rest()
            return
        finally:
            self.words.release()
        ms = int((time.perf_counter() - t0) * 1000)
        log(f"heard in {ms} ms ({len(pcm) / RATE:.1f}s audio): {words(text)}")
        if not self.cancel.is_set():
            maybe = self.versions if text == guess and text.strip() else []      # a command Bolt knows needs no second opinion
            send(t="heard", text=text, ms=ms, **({"maybe": maybe} if maybe else {}))
        self._rest()

    def _in_a_crowd(self, audio, end: int, lead: int) -> str:
        """What the user said while others were talking, "" if that can't be told. end: how much of `audio` it is, lead: the frames before it.
        First with a little more sound around it, then with less. Each finds requests that the other one doesn't (tests/voice/noisy_test.py)."""
        for start, after in ((0, KEEP_AFTER), *([(max(0, lead - CLOSER[0]), CLOSER[1])] if CLOSER else [])):
            pcm = np.concatenate(audio[start: end + after])
            text = self.transcribe(pcm)
            if text.strip() and ONLY_WAKE.fullmatch(text):
                return text
            if not SCRAP.fullmatch(text.strip()) and not (self.unsure and self.known_command(pcm, text) == text):
                return text
        self.unsure = False
        return ""

    hints: list[str] = []
    place = ""                           # the user's saved city

    def prompt(self) -> str:
        """Example commands for Whisper to expect. Names the user has played on this PC (sent by Bolt from Windows'
        media info, never from the internet) are added, because a spoken name like "Justin Bieber" was heard as
        "adjusting vapors" without them (2026-12-07)."""
        base = "Hey Bolt, what time is it? Set a timer for 5 minutes. Open Spotify. Close the tab. Go to my YouTube profile. Volume up."
        if self.place:
            base += f" What's the weather in {self.place}?"
        if not self.hints:
            return base
        return base + " Play " + ", ".join(self.hints[:12]) + " on Spotify."

    parakeet = None                      # the second speech model (parakeet.py), only on PCs with enough memory

    def load_parakeet(self):
        """About 700 MB of memory. Without it, Whisper listens alone."""
        try:
            from parakeet import Parakeet
            t0 = time.perf_counter()
            p = Parakeet(MODELS / "parakeet", min(4, max(2, (os.cpu_count() or 4) // 4)))
            if not p.works():                                      # also gets the slow first time over with
                return log(f"second speech model off: it wrote {p.said!r} for the test sentence")
            self.parakeet = p
            log(f"second speech model loaded in {time.perf_counter() - t0:.1f}s")
        except Exception as e:  # noqa: BLE001 - only an extra
            log("second speech model off:", e)

    cleaner = None                       # takes other voices and noise out in a loud room (clean.py)

    def load_cleaner(self):
        if (MODELS / "hush.onnx").exists():
            try:
                from clean import Cleaner
                self.cleaner = Cleaner(MODELS / "hush.onnx")
            except Exception as e:  # noqa: BLE001
                log("other voices stay in:", e)

    names: list[str] = []                # people the user taught Bolt (names.py)

    def transcribe(self, pcm: np.ndarray) -> str:
        """What was said, with the names Bolt was taught."""
        text = self._transcribe(pcm)
        if text and self.names:
            try:
                from names import put_names
                t0 = time.perf_counter()
                if (better := put_names(self.whisper, pcm, text, self.names)) != text:
                    log(f"a taught name: {words(text)} became {words(better)}, in {(time.perf_counter() - t0) * 1000:.0f} ms")
                    return better
            except Exception as e:  # noqa: BLE001 - only an extra: what was heard still counts
                log("names failed:", e)
        return text

    def _transcribe(self, pcm: np.ndarray) -> str:
        """What was said: by both speech models together if there are two, else by Whisper."""
        self.unsure = loud = False
        self.versions = []
        if self.cleaner:
            try:
                if loud := self.cleaner.noisy(pcm):
                    t0 = time.perf_counter()
                    pcm = self.cleaner(pcm)
                    log(f"a loud room: cleaned in {(time.perf_counter() - t0) * 1000:.0f} ms")
            except Exception as e:  # noqa: BLE001
                log("cleaning failed:", e)
        if self.parakeet:
            try:
                from two_minds import understand
                text, how = understand(self.whisper, self.parakeet, pcm, self.prompt(), loud, maybe=self.versions)
                log("two models:", how)
                return text
            except Exception as e:  # noqa: BLE001
                log("second speech model failed:", e)
        return self.whisper_alone(pcm)

    versions: list[str] = []             # other versions of what was said, when the choice was close (two_minds.others)
    unsure = False                       # whisper_alone's words were a guess
    sure, guesses = 0.0, []              # how sure it was of them, and its other guesses, for the exams that choose the limits

    def whisper_alone(self, pcm: np.ndarray) -> str:
        """One greedy-ish pass (no temperature retries), capped length, and Silero VAD so room noise gives "" instead
        of a hallucinated "Bye. Bye." (measured: noise took 21 s and produced exactly that without these)."""
        if getattr(self.whisper, "short", False):                               # the same steps, on just the request
            from two_minds import Whisper, speech_only
            w, x = Whisper(self.whisper), speech_only(pcm)
            if not len(x):
                return ""
            w.listen(x, self.prompt())
            texts = w.write()
            self.sure, self.guesses = w.sure, list(zip(texts, w.scores))
            self.unsure = bool(texts) and w.sure < UNSURE
            return texts[0] if texts else ""
        segs, _ = self.whisper.transcribe(
            pcm, language="en", beam_size=3, temperature=0.0, condition_on_previous_text=False,
            without_timestamps=True, max_new_tokens=48, vad_filter=True,
            vad_parameters={"min_silence_duration_ms": 300, "speech_pad_ms": 200},
            no_speech_threshold=0.6, log_prob_threshold=-1.0,
            initial_prompt=self.prompt())
        segs = [s for s in segs if s.no_speech_prob < 0.6]
        self.unsure = bool(segs) and min(s.avg_logprob for s in segs) < UNSURE
        parts = [s.text.strip() for s in segs]
        return " ".join(parts).strip()

    def known_command(self, pcm: np.ndarray, text: str) -> str:
        """The text without speech to text's usual slips ("But I miss it" for "What time is it"), and with the right city."""
        try:
            from second_guess import second_guess
            better = second_guess(self.whisper, pcm, text, cities=self.parakeet is None)      # with two models, understand() did the cities
            if better != text:
                log(f"second look: {words(text)} was more likely {words(better)}")
            return better
        except Exception as e:  # noqa: BLE001 - only an extra: what was heard still counts
            log("second look failed:", e)
            return text

    def _rest(self):
        with self.lock:
            self.mode = "wake" if self.oww is not None else "idle"
        if self.oww is not None:
            self.oww.reset()
        send(t="state", s="idle")

    # ------------------------------------------------------------------ speaking
    natural = None                       # NaturalVoice once loaded (natural_voice.py)
    natural_loaded = threading.Event()   # set when loading finished, worked or not
    natural_ok = False                   # its files are there
    natural_wanted = True                # False once Bolt sends replies made with a Windows voice
    # An ARM laptop, which has to translate Bolt's code, was silent for 12 s and more before each answer (2027-01-02). Where the natural voice
    # hasn't made a sound after PATIENCE, a Windows voice speaks; after two such answers it does so at once, and half an hour later it's tried again
    PATIENCE, PER_WORD, VOICE_REST = 4.0, 0.25, 1800
    voice_slow, voice_tried = 0, 0.0

    def voice_too_slow(self) -> bool:
        return self.voice_slow >= 2 and time.monotonic() - self.voice_tried < self.VOICE_REST

    natural_lock = threading.Lock()
    used = 0.0                           # when the parts below were last needed

    def warm_up(self):
        """Loads the natural voice in the background if it isn't loaded: when the user starts talking, so it's ready for the reply."""
        self.used = time.monotonic()
        if self.natural_ok and self.natural_wanted and self.natural is None and not self.voice_too_slow() and self.natural_lock.acquire(blocking=False):
            self.natural_loaded.clear()
            threading.Thread(target=self.load_natural, daemon=True).start()

    def tidy_up(self):
        """On a PC with little memory: lets go of the natural voice and the command matcher when Bolt has only been listening
        for "Hey Bolt" for a while. Both come back when they're needed (about 2 s, while the user talks, and 0.2 s)."""
        import gc
        while True:
            time.sleep(15)
            if self.mode not in ("wake", "idle") or self.speaking.is_set() or time.monotonic() - self.used < REST_AFTER:
                continue
            if (self.natural or self.matcher) and self.natural_lock.acquire(blocking=False):
                try:
                    if time.monotonic() - self.used >= REST_AFTER:
                        self.natural = self.matcher = None
                        gc.collect()
                        log("resting: natural voice and command matcher unloaded")
                finally:
                    self.natural_lock.release()

    matcher = None

    def match(self, text: str) -> dict:
        self.used = time.monotonic()
        m = self.matcher
        if m is None and (MODELS / "minilm" / "onnx" / "model.onnx").exists():
            try:
                sys.path.insert(0, str(ROOT))  # -I leaves the script folder off the path
                from command_match import Matcher
                m = self.matcher = Matcher(MODELS / "minilm")
            except Exception as e:  # noqa: BLE001  - commands still work by exact wording
                send(t="error", msg=f"meaning matcher off: {e}")
        return m.match(text) if m else {"phrase": "", "score": 0.0}

    def load_natural(self):
        """Loads Kokoro and says one word silently, so the first real reply isn't slow."""
        try:
            sys.path.insert(0, str(ROOT))
            from natural_voice import NaturalVoice
            t0 = time.perf_counter()
            v = NaturalVoice(MODELS / "kokoro")
            v.speak("Ready.")
            self.natural = v
            log(f"natural voice loaded in {time.perf_counter() - t0:.1f}s")
        except Exception as e:  # noqa: BLE001 - Bolt falls back to a Windows voice
            send(t="error", msg=f"natural voice off: {e}")
            self.natural_ok = False
        finally:
            self.natural_lock.release()
            self.natural_loaded.set()

    def say(self, wav: bytes | None = None, text: str = "", voice: str = ""):
        threading.Thread(target=self._say, args=(wav, text, voice), daemon=True).start()

    def _chunks(self, text: str, voice: str, q: "queue.Queue", stop: threading.Event):
        """Makes the reply one sentence at a time (natural voice) while the one before plays."""
        try:
            for s in self.natural.sentences(text):
                if self.cancel.is_set() or stop.is_set():
                    break
                q.put(self.natural.speak(s, voice))
        except Exception as e:  # noqa: BLE001
            q.put(e)
        q.put(None)

    def _say(self, wav: bytes | None, text: str, voice: str):
        """Plays a reply, sending its loudness ~12x a second. Either a WAV Bolt made with a Windows voice, or text
        for the natural voice. If the natural voice can't speak, says so ("spoken" with failed) before any sound,
        so Bolt can use a Windows voice instead."""
        self.cancel.clear()
        self.speaking.set()
        self.natural_wanted = wav is None
        self.warm_up()
        failed = False
        try:
            q: "queue.Queue" = queue.Queue()
            if wav is not None:
                with wave.open(io.BytesIO(wav)) as w:
                    rate, width, ch = w.getframerate(), w.getsampwidth(), w.getnchannels()
                    a = np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16)
                if width != 2:
                    raise ValueError(f"{width * 8}-bit audio")
                if ch > 1:
                    a = a.reshape(-1, ch)[:, 0].copy()
                q.put(a); q.put(None)
            else:
                if self.voice_too_slow() or not self.natural_loaded.wait(12) or self.natural is None:
                    failed = True
                    return
                from natural_voice import RATE as rate
                t0, stop = time.perf_counter(), threading.Event()
                threading.Thread(target=self._chunks, args=(text, voice, q, stop), daemon=True).start()
                try:
                    first = q.get(timeout=self.PATIENCE + self.PER_WORD * len(self.natural.sentences(text)[0].split()) if text.strip() else 1)
                except queue.Empty:
                    stop.set()
                    self.voice_slow, self.voice_tried, failed = self.voice_slow + 1, time.monotonic(), True
                    log("the natural voice is too slow here: a Windows voice speaks instead")
                    return
                self.voice_slow = 0
                log(f"speaks after {(time.perf_counter() - t0) * 1000:.0f} ms")
            if wav is not None:
                first = q.get()
            if isinstance(first, Exception) or first is None:
                failed = True
                if isinstance(first, Exception):
                    send(t="error", msg=f"natural voice failed: {first}")
                return
            send(t="state", s="speaking")
            from microphone import speaker
            with self.mic.sound, sd.OutputStream(samplerate=rate, channels=1, dtype="int16", device=speaker()) as out:
                a, step = first, rate // 12
                while a is not None and not isinstance(a, Exception):
                    for i in range(0, len(a), step):
                        if self.cancel.is_set():
                            break
                        block = a[i:i + step]
                        lvl = float(np.sqrt(np.mean((block.astype(np.float32) / 32768) ** 2))) if len(block) else 0.0
                        send(t="level", v=round(min(1.0, lvl * 5), 3))
                        out.write(block)
                    if self.cancel.is_set():
                        break
                    a = q.get()
                if isinstance(a, Exception):
                    send(t="error", msg=f"natural voice failed: {a}")
        except Exception as e:  # noqa: BLE001
            send(t="error", msg=f"speaking failed: {e}")
        finally:
            self.used = time.monotonic()
            self.speaking.clear()
            send(t="level", v=0)
            send(t="spoken", failed=failed) if failed else send(t="spoken")

    def close(self):
        self.cancel.set()
        self.frames.put(None)
        self.mic.close()


def main():
    wake = MODELS / "hey_bolt.onnx"
    use_wake = "--wake" in sys.argv and wake.exists()
    try:
        agent = Agent(wake if use_wake else None)
    except Exception as e:  # noqa: BLE001
        send(t="error", msg=f"could not start: {e}")
        return 1
    threading.Thread(target=agent.audio_loop, daemon=True).start()
    if os.environ.get("BOLT_TEST_MIC"):
        log("TEST MIC on: voice-test.wav is heard as the microphone")
        threading.Thread(target=agent.test_mic, args=(Path(os.environ["BOLT_TEST_MIC"]),), daemon=True).start()
    natural = (MODELS / "kokoro" / "model_quantized.onnx").exists()
    if natural:
        sys.path.insert(0, str(ROOT))  # -I leaves the script folder off the path
        from natural_voice import available, voices
        natural = available(MODELS / "kokoro")
    send(t="ready", wake=agent.oww is not None, voices=voices(MODELS / "kokoro") if natural else [])
    agent.natural_ok = natural
    if not natural:
        agent.natural_loaded.set()
    gb = memory_gb()
    if gb < ROOMY_GB:
        log(f"{gb:.0f} GB of memory: parts are loaded only while they're needed")
        threading.Thread(target=agent.tidy_up, daemon=True).start()
    else:
        agent.warm_up()
        agent.match("ready")
        if (MODELS / "parakeet" / "encoder-model.int8.onnx").exists():
            threading.Thread(target=agent.load_parakeet, daemon=True).start()

    from phone_voice import PhoneVoice
    phone = PhoneVoice(agent, send, log, without_wake)
    for line in sys.stdin:
        try:
            msg = json.loads(line)
        except ValueError:
            continue
        t = msg.get("t") or ""
        if t.startswith("phone_"):                     # a phone's voice (phone_voice.py)
            try:
                phone.message(msg)
            except Exception as e:  # noqa: BLE001
                log("phone voice: a bad message:", e)
            continue
        if t == "listen":
            agent.start_listening()
        elif t == "cancel":
            agent.cancel.set()
        elif t == "say":
            if msg.get("text"):
                agent.say(text=str(msg["text"])[:600], voice=str(msg.get("voice", "")))
            else:
                try:
                    agent.say(wav=base64.b64decode(msg.get("wav", "")))
                except ValueError:
                    send(t="spoken", failed=True)
        elif t == "match":
            texts = [str(x)[:200] for x in msg.get("texts", [])][:8]
            res = []
            for x in texts:
                r = agent.match(x)
                res.append({"phrase": r["phrase"], "score": r["score"]})
            send(t="matched", id=msg.get("id", 0), results=res)
        elif t == "hints":
            agent.hints = [str(x)[:60] for x in msg.get("words", [])][:12]
            agent.place = str(msg.get("place") or "")[:40]
            agent.names = [str(x)[:40] for x in msg.get("names") or []][:20]
        elif t == "quit":
            break
    agent.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
