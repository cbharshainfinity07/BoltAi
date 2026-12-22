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
  {"t":"hints","words":[...]}             (no reply) names to expect, e.g. artists the user plays
  {"t":"quit"}                            {"t":"level","v":0.0-1.0}         mic or voice loudness, ~12 per second
                                          {"t":"heard","text":"...","ms":n} final transcript ("" = nothing heard)
                                          {"t":"spoken"}                    reply finished (or was cut off)
                                          {"t":"spoken","failed":true}      nothing was said: natural voice not
                                                                            available, so Bolt uses a Windows voice
                                          {"t":"error","msg":"..."}
"""
import base64, io, json, os, queue, sys, threading, time, wave
from pathlib import Path

import numpy as np
import sounddevice as sd

ROOT = Path(__file__).resolve().parent
MODELS = ROOT / "models"
RATE = 16000
FRAME = 1280                      # 80 ms, what openWakeWord expects
CHIME_S = 0.3                     # the chime plus its echo: not counted as the user speaking


def _make_chime() -> np.ndarray:
    """Two soft rising notes (~0.17 s): "I'm listening". Faded in and out so it doesn't click."""
    parts = []
    for hz, dur in ((880, 0.07), (1320, 0.10)):
        t = np.arange(int(RATE * dur)) / RATE
        env = np.minimum(1, np.minimum(t, dur - t) / 0.012)
        parts.append(np.sin(2 * np.pi * hz * t) * env * 0.22)
    return (np.concatenate(parts) * 32767).astype(np.int16)


CHIME = _make_chime()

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



class Agent:
    def __init__(self, wake_path: Path | None, wake_threshold: float):
        self.mode = "wake" if wake_path else "idle"     # idle | wake | listen | busy
        self.frames: "queue.Queue[np.ndarray]" = queue.Queue(maxsize=200)     # mic -> audio loop
        self.heard_q: "queue.Queue[np.ndarray]" = queue.Queue(maxsize=400)    # audio loop -> listener
        self.cancel = threading.Event()
        self.speaking = threading.Event()
        self.lock = threading.Lock()
        self.wake_threshold = wake_threshold

        t0 = time.perf_counter()
        from faster_whisper import WhisperModel
        self.whisper = WhisperModel(str(MODELS / "whisper-small.en"), device="cpu", compute_type="int8",
                                    cpu_threads=max(2, (os.cpu_count() or 4) // 2))
        log(f"whisper loaded in {time.perf_counter() - t0:.1f}s")

        self.oww = None
        if wake_path:
            from openwakeword.model import Model
            self.oww = Model(wakeword_models=[str(wake_path)], inference_framework="onnx",
                             melspec_model_path=str(MODELS / "oww" / "melspectrogram.onnx"),
                             embedding_model_path=str(MODELS / "oww" / "embedding_model.onnx"))
            log("wake word model loaded:", wake_path.name)

        try:
            self.stream = sd.InputStream(samplerate=RATE, channels=1, dtype="int16", blocksize=FRAME,
                                         callback=self._on_audio)
            self.stream.start()
        except Exception as e:  # noqa: BLE001
            if not os.environ.get("BOLT_TEST_MIC"):
                raise
            log("no microphone; using the test one only:", e)      # the cloud test PCs have no sound card

    # ------------------------------------------------------------------ audio in
    _test_until = 0.0

    def test_mic(self, folder: Path):
        """Dev only (Bolt sets BOLT_TEST_MIC when DevVoiceTests is on): a voice-test.wav dropped in the folder is heard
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

    def _on_audio(self, data, frames, t, status):
        if time.monotonic() >= self._test_until:
            self._push(data[:, 0].copy())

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
                scores = self.oww.predict(f)
                top = float(max(scores.values(), default=0))
                self._diag(f, top)
                if top >= self.wake_threshold:
                    log("wake word", {k: round(float(v), 2) for k, v in scores.items()})
                    self.oww.reset()
                    if self.speaking.is_set():
                        self.cancel.set()          # "Hey Bolt" while it talks: stop talking
                    send(t="wake")
                    self.start_listening()

    _d_t, _d_rms, _d_near, _d_near_t = 0.0, 0.0, 0.0, 0.0

    def _diag(self, f, top):
        """Diagnostics only: near misses (score 0.03+) and a once-a-minute mic level, so a wake word
        that never fires can be told apart from a microphone that sends nothing."""
        now = time.monotonic()
        rms = float(np.sqrt(np.mean((f.astype(np.float32) / 32768) ** 2)))
        self._d_rms = max(self._d_rms, rms)
        if top >= 0.03:
            self._d_near = max(self._d_near, top); self._d_near_t = now
        elif self._d_near and now - self._d_near_t > 1.0:
            if self._d_near < self.wake_threshold:
                log(f"wake near miss: peak score {self._d_near:.2f} (needs {self.wake_threshold})")
            self._d_near = 0.0
        if now - self._d_t >= 60:
            if self._d_t:
                log(f"wake check: listening, loudest mic level in last minute {self._d_rms:.3f}")
            self._d_t, self._d_rms = now, 0.0

    # ------------------------------------------------------------------ listening
    def start_listening(self):
        with self.lock:
            if self.mode == "listen":
                return
            self.mode = "listen"
        self.cancel.clear()
        threading.Thread(target=self._listen, daemon=True).start()

    def _drain(self):
        while not self.heard_q.empty():
            try: self.heard_q.get_nowait()
            except queue.Empty: break

    def _listen(self):
        """Energy endpointing: wait up to 6 s for speech, then stop after 0.6 s of quiet (max 12 s).
        A chime says it's listening; the first CHIME_S of sound is kept (words said straight after
        "Hey Bolt" still reach speech to text) but can't start or end the recording."""
        send(t="state", s="listening")
        log("listening")
        self._drain()
        try:
            sd.play(CHIME, RATE)
        except Exception as e:  # noqa: BLE001
            log("chime failed:", e)
        audio, floor, speech, quiet, waited, t = [], None, False, 0.0, 0.0, 0.0
        while not self.cancel.is_set():
            try:
                f = self.heard_q.get(timeout=0.5)
            except queue.Empty:
                continue
            x = f.astype(np.float32) / 32768
            t += FRAME / RATE
            if t <= CHIME_S:
                audio.append(x)
                continue
            rms = float(np.sqrt(np.mean(x * x)) + 1e-7)
            if floor is None:
                floor = rms
            elif not speech:
                floor = floor * 0.9 + min(rms, floor * 2) * 0.1      # room noise, slow to rise
            thresh = max(floor * 3.0, 0.006)
            send(t="level", v=round(min(1.0, rms / max(thresh * 4, 0.02)), 3))
            audio.append(x)
            dt = FRAME / RATE
            if rms > thresh:
                speech, quiet = True, 0.0
            elif speech:
                quiet += dt
            else:
                waited += dt
                if len(audio) > 4:
                    audio = audio[-4:]                 # keep 320 ms of lead-in only
            if speech and quiet >= 0.6:
                break
            if not speech and waited >= 6.0:
                break
            if len(audio) * dt >= 12.0:
                break
        send(t="level", v=0)
        with self.lock:
            self.mode = "busy"
        if self.cancel.is_set():
            self._rest()
            return
        if not speech:
            send(t="heard", text="", ms=0)
            self._rest()
            return
        send(t="state", s="understanding")
        t0 = time.perf_counter()
        pcm = np.concatenate(audio)
        try:
            text = self.transcribe(pcm)
        except Exception as e:  # noqa: BLE001
            send(t="error", msg=f"speech to text failed: {e}")
            self._rest()
            return
        ms = int((time.perf_counter() - t0) * 1000)
        log(f"heard in {ms} ms ({len(pcm) / RATE:.1f}s audio): {text!r}")
        if not self.cancel.is_set():
            send(t="heard", text=text, ms=ms)
        self._rest()

    hints: list[str] = []

    def prompt(self) -> str:
        """Example commands for Whisper to expect. Names the user has played on this PC (sent by Bolt from Windows'
        media info, never from the internet) are added, because a spoken name like "Justin Bieber" was heard as
        "adjusting vapors" without them (2026-12-07)."""
        base = "Bolt, set a timer for 5 minutes. Open Spotify. Close the tab. Go to my YouTube profile. Volume up."
        if not self.hints:
            return base
        return base + " Play " + ", ".join(self.hints[:12]) + " on Spotify."

    def transcribe(self, pcm: np.ndarray) -> str:
        """One greedy-ish pass (no temperature retries), capped length, and Silero VAD so room noise gives "" instead
        of a hallucinated "Bye. Bye." (measured: noise took 21 s and produced exactly that without these)."""
        segs, _ = self.whisper.transcribe(
            pcm, language="en", beam_size=3, temperature=0.0, condition_on_previous_text=False,
            without_timestamps=True, max_new_tokens=48, vad_filter=True,
            vad_parameters={"min_silence_duration_ms": 300, "speech_pad_ms": 200},
            no_speech_threshold=0.6, log_prob_threshold=-1.0,
            initial_prompt=self.prompt())
        parts = [s.text.strip() for s in segs if s.no_speech_prob < 0.6]
        return " ".join(parts).strip()

    def _rest(self):
        with self.lock:
            self.mode = "wake" if self.oww is not None else "idle"
        if self.oww is not None:
            self.oww.reset()
        send(t="state", s="idle")

    # ------------------------------------------------------------------ speaking
    natural = None                       # NaturalVoice once loaded (natural_voice.py)
    natural_loaded = threading.Event()   # set when loading finished, worked or not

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
        finally:
            self.natural_loaded.set()

    def say(self, wav: bytes | None = None, text: str = "", voice: str = ""):
        threading.Thread(target=self._say, args=(wav, text, voice), daemon=True).start()

    def _chunks(self, text: str, voice: str, q: "queue.Queue"):
        """Makes the reply one sentence at a time (natural voice) while the one before plays."""
        try:
            for s in self.natural.sentences(text):
                if self.cancel.is_set():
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
                self.natural_loaded.wait(30)
                if self.natural is None:
                    failed = True
                    return
                from natural_voice import RATE as rate
                threading.Thread(target=self._chunks, args=(text, voice, q), daemon=True).start()
            first = q.get()
            if isinstance(first, Exception) or first is None:
                failed = True
                if isinstance(first, Exception):
                    send(t="error", msg=f"natural voice failed: {first}")
                return
            send(t="state", s="speaking")
            with sd.OutputStream(samplerate=rate, channels=1, dtype="int16") as out:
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
            self.speaking.clear()
            send(t="level", v=0)
            send(t="spoken", failed=failed) if failed else send(t="spoken")

    def close(self):
        self.cancel.set()
        self.frames.put(None)
        try: self.stream.stop(); self.stream.close()
        except Exception: pass


def main():
    wake = MODELS / "hey_bolt.onnx"
    use_wake = "--wake" in sys.argv and wake.exists()
    thr = 0.2
    if "--threshold" in sys.argv:
        thr = float(sys.argv[sys.argv.index("--threshold") + 1])
    try:
        agent = Agent(wake if use_wake else None, thr)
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
    if natural:
        threading.Thread(target=agent.load_natural, daemon=True).start()
    else:
        agent.natural_loaded.set()
    matcher = None
    match_dir = MODELS / "minilm"
    if (match_dir / "onnx" / "model.onnx").exists():
        try:
            sys.path.insert(0, str(ROOT))  # -I leaves the script folder off the path
            from command_match import Matcher
            matcher = Matcher(match_dir)
        except Exception as e:  # noqa: BLE001  - commands still work by exact wording
            send(t="error", msg=f"meaning matcher off: {e}")

    for line in sys.stdin:
        try:
            msg = json.loads(line)
        except ValueError:
            continue
        t = msg.get("t")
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
                r = matcher.match(x) if matcher else {"phrase": "", "score": 0.0}
                res.append({"phrase": r["phrase"], "score": r["score"]})
            send(t="matched", id=msg.get("id", 0), results=res)
        elif t == "hints":
            agent.hints = [str(x)[:60] for x in msg.get("words", [])][:12]
        elif t == "quit":
            break
    agent.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
