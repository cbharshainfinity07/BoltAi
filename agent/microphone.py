"""The microphone, which may not be there yet, or may be pulled out: Bolt waits and carries on when there's one again.

Until 2026-12-28 the whole voice part ended when a PC had no microphone at the start, and "Hey Bolt" was silently dead once a headset with the
microphone in use was unplugged. The sound library (PortAudio) only knows the devices there were when it started, so it is started again when
one is needed. Looking whether Windows has one costs 0.01 ms.
"""
import ctypes
import threading
import time

import sounddevice as sd

LOOK = 3.0           # seconds between two looks
SILENT = 2           # this many looks without a single block of sound (a quiet room still gives blocks): it's gone


def microphones() -> int:
    try:
        return ctypes.windll.winmm.waveInGetNumDevs()
    except Exception:  # noqa: BLE001 - not Windows
        return 1


def speakers() -> int:
    try:
        return ctypes.windll.winmm.waveOutGetNumDevs()
    except Exception:  # noqa: BLE001
        return 1


def speaker():
    """Windows' "Sound Mapper": whatever is the default when a reply starts. PortAudio's own default is the one from when Bolt started, so replies
    came out of the laptop although headphones had been connected since. None: let PortAudio choose."""
    try:
        mme = sd.query_hostapis(0)                      # there the Sound Mapper is always the first one
        return next(i for i in mme["devices"] if sd.query_devices(i)["max_output_channels"] > 0) if mme["name"] == "MME" else None
    except Exception:  # noqa: BLE001
        return None


class Microphone:
    def __init__(self, rate: int, frame: int, heard, changed, log):
        """heard(block): called for every block of sound; changed(there): when it's gone or back."""
        self.rate, self.frame, self.heard, self.changed, self.log = rate, frame, heard, changed, log
        self.stream, self.there, self.blocks, self.no_speaker = None, None, 0, False
        self.sound = threading.RLock()          # held by whatever plays a sound: starting the library again would end it
        self.over = threading.Event()

    def _block(self, data, frames, t, status):
        self.blocks += 1
        self.heard(data[:, 0].copy())

    def open(self, again=False) -> bool:
        with self.sound:
            if again:
                self._close()
                try:
                    sd.stop()
                    sd._terminate()
                except Exception as e:  # noqa: BLE001
                    self.log("sound library:", e)
                sd._initialize()
            try:
                stream = sd.InputStream(samplerate=self.rate, channels=1, dtype="int16", blocksize=self.frame, callback=self._block)
                stream.start()
                self.stream = stream
            except Exception as e:  # noqa: BLE001 - none there, blocked in Windows' settings, or taken by another app
                self.stream = None
                if self.there is not False:
                    self.log("no microphone:", e)
            try:
                self.no_speaker = not any(d["max_output_channels"] > 0 for d in sd.query_devices())
            except Exception:  # noqa: BLE001
                self.no_speaker = False
        self._tell(self.stream is not None)
        return self.stream is not None

    def _tell(self, there: bool):
        if there != self.there:
            if there and self.there is False:
                self.log("the microphone is there again")
            self.there = there
            self.changed(there)

    def _close(self):
        stream, self.stream = self.stream, None
        if stream is not None:
            try:
                stream.abort()
                stream.close()
            except Exception as e:  # noqa: BLE001 - it's gone anyway
                self.log("closing the microphone:", e)

    def look(self):
        """One look: still working? If not, is there one to open?"""
        if self.stream is not None:
            self.still = self.still + 1 if self.blocks == self.seen else 0
            self.seen = self.blocks
            if self.still < SILENT and not (self.no_speaker and speakers()):
                return
            if self.still >= SILENT:
                self.log("the microphone went silent")
        if self.stream is None and not microphones() and not (self.no_speaker and speakers()):
            return
        if time.monotonic() < self.next_try:
            return
        self.still, self.seen = 0, -1
        if self.open(again=True):
            self.failed = 0
        else:
            self.failed += 1                    # there is one, but it won't open: don't try for ever at full speed
            self.next_try = time.monotonic() + min(60, LOOK * 2 ** self.failed)

    still, seen, failed, next_try = 0, -1, 0, 0.0

    def watch(self):
        while not self.over.wait(LOOK):
            try:
                self.look()
            except Exception as e:  # noqa: BLE001 - the next look may work
                self.log("microphone:", e)

    def close(self):
        self.over.set()
        self._close()
