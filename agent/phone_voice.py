"""Voice from a phone (docs/phone.md). Its sound comes in pieces through Bolt and is written down by the same models as the microphone's;
the answer goes back as sound instead of out of this PC's speakers. The microphone keeps waiting for "Hey Bolt" meanwhile.

Sound travels as 8-bit mu-law, the way telephones do it: half the data of 16-bit sound.

Shell -> agent                                       Agent -> shell
  {"t":"phone_audio","id":n,"b":"<base64>"}            {"t":"phone_stop","id":n}                   that was the end of the sentence
  {"t":"phone_end","id":n}     the user tapped stop    {"t":"phone_heard","id":n,"text":"...","ms":n}
  {"t":"phone_cancel","id":n}  also stops speaking     {"t":"phone_sound","id":n,"rate":n,"b":"<base64>","last":bool}
  {"t":"phone_say","id":n,"text":"...","voice":"..."}  or "wav" instead of a text, as for "say"
"""
import base64, collections, copy, io, queue, re, threading, time, wave

import numpy as np

from pc import words

RATE, FRAME = 16000, 1280
QUIET_S = 0.9            # a little longer than at the PC: nobody sees a chime or the island, and phones cut quiet sounds
WAIT_S, LONGEST_S = 6.0, 13.5
# In steady loud noise the voice detector keeps hearing "talk", and the end never came (4 of 8 sentences, 2026-12-26). There the user's own
# voice counts (follow.py): when it was in at most OWN_MOST of the last OWN_LAST pieces (2.4 s), the sentence is over.
OWN_FROM, OWN_LAST, OWN_MOST, OWN_VOICE = 10, 30, 6, 0.15
GONE_S = 8.0             # nothing came for this long: the phone is gone
PIECE = 16000            # bytes of sound per message to the phone

_u = ~np.arange(256, dtype=np.int32) & 0xFF
_m = ((((_u & 15) << 3) + 0x84) << ((_u >> 4) & 7)) - 0x84
FROM_ULAW = np.where(_u & 0x80, -_m, _m).astype(np.int16)


def from_ulaw(b: bytes) -> np.ndarray:
    return FROM_ULAW[np.frombuffer(b, np.uint8)]


def to_ulaw(x: np.ndarray) -> bytes:
    x = x.astype(np.int32)
    sign, mag = np.where(x < 0, 0x80, 0), np.minimum(np.abs(x), 32635) + 0x84
    exp = np.floor(np.log2(mag)).astype(np.int32) - 7
    return (~(sign | exp << 4 | (mag >> (exp + 3)) & 15) & 0xFF).astype(np.uint8).tobytes()


class PhoneVoice:
    def __init__(self, agent, send, log, without_wake):
        self.agent, self.send, self.log, self.without_wake = agent, send, log, without_wake
        self.talks: dict[int, queue.Queue] = {}
        self.stopped: set[int] = set()

    def message(self, m: dict):
        t, n = m["t"], int(m.get("id", 0))
        if t == "phone_audio":
            if n not in self.talks:
                if n in self.stopped or len(self.talks) >= 3:
                    return
                self.talks[n] = queue.Queue(maxsize=400)
                threading.Thread(target=self._listen, args=(n, self.talks[n]), daemon=True).start()
            self._put(n, base64.b64decode(m.get("b", "")))
        elif t == "phone_end":
            self._put(n, "end")
        elif t == "phone_cancel":
            self.stopped.add(n)
            self._put(n, "cancel")
        elif t == "phone_say":
            self.stopped.discard(n)
            threading.Thread(target=self._say, args=(n, str(m.get("text", ""))[:600], str(m.get("voice", "")), m.get("wav")), daemon=True).start()

    def _put(self, n, what):
        if q := self.talks.get(n):
            try: q.put_nowait(what)
            except queue.Full: pass

    def _listen(self, n: int, q: queue.Queue):
        try:
            self._hear(n, q)
        except Exception as e:  # noqa: BLE001 - never leaves the phone waiting
            self.log("phone voice failed:", e)
            self.send(t="phone_heard", id=n, text="", ms=0)
        finally:
            self.stopped.add(n)
            self.talks.pop(n, None)

    def _hear(self, n: int, q: queue.Queue):
        a, dt = self.agent, FRAME / RATE
        a.warm_up()                                      # the voice for the answer, if it isn't loaded
        rest, audio = np.zeros(0, np.int16), []
        talked, speech, quiet, waited, over = 0, False, 0.0, 0.0, False
        follow, own, same = None, collections.deque(maxlen=OWN_LAST), True
        while not over:
            try:
                piece = q.get(timeout=GONE_S)
            except queue.Empty:
                self.log("phone voice: the phone is gone")      # half a sentence must not be carried out
                return
            if piece == "cancel":
                return
            if piece == "end":
                speech = speech or talked >= 2
                break
            rest = np.concatenate([rest, from_ulaw(piece)])
            while len(rest) >= FRAME and not over:
                audio.append(rest[:FRAME].astype(np.float32) / 32768)
                rest = rest[FRAME:]
                talking = a._is_speech(audio)
                if follow:
                    if talking and len(audio) % (a.waker.every if a.waker else 1) == 0:       # on a slow PC, not for every piece
                        same = follow.talking(np.concatenate(audio[-25:])) >= OWN_VOICE
                    own.append(talking and same)
                elif talking and talked + 1 == OWN_FROM and a.follower:
                    follow = copy.copy(a.follower)          # its own copy: the microphone may be following somebody too
                    if follow.start(np.concatenate(audio)) >= a.noisy_db:
                        follow = None                       # a quiet place: silence is enough
                if talking:
                    talked, quiet = talked + 1, 0.0
                    speech = speech or talked >= 3
                else:
                    quiet += dt
                    if not speech:
                        waited += dt
                        if quiet >= 0.4:
                            talked, audio = 0, audio[-6:]
                over = (speech and quiet >= QUIET_S) or (not speech and waited >= WAIT_S) or len(audio) * dt >= LONGEST_S \
                    or (len(own) == OWN_LAST and sum(own) <= OWN_MOST)
        self.send(t="phone_stop", id=n)
        text, t0 = "", time.perf_counter()
        if speech and audio:
            with a.words:                                # one sentence at a time, the microphone's or the phone's
                pcm = np.concatenate(audio)
                text = a.transcribe(pcm)
                unsure = a.unsure
                if re.search(r"\bbolt\b", text[:24], re.I) or re.match(r"\W*(hey|hay)\b", text, re.I):
                    text = self.without_wake(text)       # some say "Hey Bolt" to the phone too, and the taught Whisper likes to write it
                guess = text
                text = a.known_command(pcm, text) if text.strip() else ""
                if unsure and text == guess and text:
                    self.log(f"phone voice: too unsure of {words(text)}")
                    text = ""
        ms = int((time.perf_counter() - t0) * 1000)
        self.log(f"phone voice: {len(audio) * dt:.1f}s written down in {ms} ms: {words(text)}")
        if n not in self.stopped:
            self.send(t="phone_heard", id=n, text=text, ms=ms)

    # ------------------------------------------------------------------ the answer, as sound

    def _say(self, n: int, text: str, voice: str, wav: str | None):
        a = self.agent
        try:
            if wav:
                with wave.open(io.BytesIO(base64.b64decode(wav))) as w:
                    x = np.frombuffer(w.readframes(w.getnframes()), np.int16).reshape(-1, w.getnchannels())[:, 0]
                    self._sound(n, x, w.getframerate())
            else:
                a.warm_up()
                a.natural_loaded.wait(30)
                if a.natural:
                    from scipy.signal import resample_poly
                    for s in a.natural.sentences(text):
                        if n in self.stopped:
                            return
                        x = resample_poly(a.natural.speak(s, voice).astype(np.float32), 2, 3)      # 24 to 16 kHz: a third less data for the phone
                        self._sound(n, np.clip(x, -32768, 32767).astype(np.int16), RATE)
        except Exception as e:  # noqa: BLE001 - the words are on the phone's screen anyway
            self.log("phone voice: couldn't say it:", e)
        a.used = time.monotonic()
        if n not in self.stopped:
            self.send(t="phone_sound", id=n, rate=0, b="", last=True)

    def _sound(self, n: int, x: np.ndarray, rate: int):
        b = to_ulaw(x)
        for i in range(0, len(b), PIECE):
            if n in self.stopped:
                return
            self.send(t="phone_sound", id=n, rate=rate, b=base64.b64encode(b[i:i + PIECE]).decode(), last=False)
