r"""Bolt's offline command layer, part 2: understand a command by meaning, not exact wording.

"get rid of this tab", "shut the tab", "kill this tab" -> "close tab". The island's pattern parser
(VoiceCommands.cs) tries first; only sentences it doesn't know come here. Each catalogue entry's first
phrase is the canonical wording that parser understands; the others are ways people say it.

Model: all-MiniLM-L6-v2 (ONNX, ~90 MB, CPU), mean pooling + L2 norm - the standard sentence-transformers
recipe. Nothing leaves this PC.
"""
from __future__ import annotations

import hashlib, json, re
from pathlib import Path

import numpy as np

# canonical phrase (must parse in VoiceCommands.cs)  ->  other ways of saying it
CATALOG: dict[str, list[str]] = {
    # browser tabs (keys sent to the browser in front)
    "close tab": ["close this tab", "close the tab", "shut this tab", "get rid of this tab", "close current tab",
                  "kill this tab", "remove this tab", "close this page", "exit this tab", "close the current page"],
    "new tab": ["open a new tab", "open another tab", "give me a new tab", "start a new tab", "add a tab", "blank tab"],
    "reopen tab": ["reopen the tab I closed", "bring back the closed tab", "undo close tab", "restore the last tab",
                   "open the last closed tab", "I closed a tab by mistake", "get that tab back"],
    "next tab": ["go to the next tab", "switch to the next tab", "move one tab right", "tab to the right"],
    "previous tab": ["go to the previous tab", "go back a tab", "switch to the previous tab", "tab to the left",
                     "move one tab left"],
    "reload page": ["refresh the page", "reload this page", "refresh this", "refresh", "reload the website",
                    "the page is stuck, refresh it"],
    # media
    "next song": ["skip this song", "next track", "play the next song", "change the song", "skip it",
                  "play something else", "I don't like this song"],
    "previous song": ["go back a song", "play the last song again", "replay the previous track", "previous track"],
    "pause": ["pause the music", "stop the music", "hold the music", "pause this", "stop playing", "pause the video"],
    "play": ["resume the music", "play music", "continue playing", "unpause", "start the music", "resume playback"],
    # volume
    "mute": ["mute the sound", "turn off the sound", "mute audio", "silence the speakers", "kill the sound"],
    "unmute": ["turn the sound back on", "sound on", "unmute the audio", "bring the sound back"],
    "volume up": ["louder", "turn it up", "increase the volume", "raise the volume", "I can't hear it",
                  "make it louder", "pump up the volume"],
    "volume down": ["quieter", "turn it down", "lower the volume", "it's too loud", "reduce the volume",
                    "make it softer"],
    # focus
    "do not disturb": ["turn on do not disturb", "focus mode", "silence notifications", "no notifications please",
                       "mute notifications", "don't show me notifications"],
    "turn off do not disturb": ["allow notifications again", "turn notifications back on", "end focus mode",
                                "I'm done focusing"],
    # island screens
    "show clipboard": ["what did I copy", "clipboard history", "show what I copied", "open my clipboard"],
    "show notes": ["show my notes", "open my notes", "what are my notes", "read my notes"],
    "show system monitor": ["how is my pc doing", "cpu usage", "show performance", "is my computer busy",
                            "how much memory is used", "why is my laptop slow"],
    "show apps": ["open the app launcher", "show my apps", "list my apps"],
    "show shelf": ["open the file shelf", "show my shelf", "show the files I dropped"],
    # other
    "take a screenshot": ["capture the screen", "screen grab", "snap the screen", "print screen",
                          "take a picture of my screen", "screenshot this"],
    "what time is it": ["tell me the time", "current time", "what's the time now", "time please", "do you know the time"],
    "what's the date": ["what day is it", "today's date", "which day is today", "what's today's date"],
    "start a stopwatch": ["time me", "start timing", "begin a stopwatch"],
    "stop the stopwatch": ["reset the stopwatch", "end the stopwatch", "stop timing"],
    "cancel the timer": ["stop the timer", "kill the timer", "remove the timer", "I don't need the timer"],
    # sites
    "open youtube": ["go to youtube", "youtube please", "launch youtube", "take me to youtube"],
    "open my youtube page": ["my youtube profile", "my youtube channel", "go to my youtube profile",
                             "my youtube account", "open my channel", "show my youtube page"],
    "open youtube subscriptions": ["my subscriptions", "show my subscribed channels", "youtube subscriptions"],
    "open youtube history": ["my watch history", "what did I watch on youtube", "youtube watch history"],
    "open youtube watch later": ["my watch later list", "watch later videos", "show watch later"],
    "open youtube liked videos": ["videos I liked", "my liked videos", "show liked videos"],
    "open gmail": ["check my email", "open my mail", "open my inbox", "show my emails", "go to gmail"],
    "open google": ["go to google", "google homepage", "take me to google"],
}

MIN_SCORE = 0.62     # chosen on tests/test_match.py, checked on tests/heldout_match.py and tests/fresh_match.py
MIN_MARGIN = 0.04    # best must beat the best *different* command by this much


# Sentence models put opposites close together ("too quiet" ~ "too loud", "keep playing" ~ "stop playing";
# measured 2026-12-07: 6 of 38 test phrases went to the opposite command). For these pairs a keyword has
# to settle it: exactly one side's words must appear, otherwise the sentence is passed on, not guessed.
OPPOSITES = [
    ("volume up", r"\b(louder|up|raise|increase|boost|can'?t hear|cannot hear|too (quiet|low|soft))\b",
     "volume down", r"\b(quieter|softer|down|lower|reduce|decrease|too loud)\b"),
    ("play", r"\b(play|playing|resume|continue|unpause|keep|start)\b",
     "pause", r"\b(pause|stop|hold|halt|freeze)\b"),
    ("next song", r"\b(next|skip|change|another|else)\b",
     "previous song", r"\b(previous|before|back|last|again|replay)\b"),
    ("do not disturb", r"\b(focus|busy|silence|no notifications|stop notifications|mute notifications|don'?t show|turn on do not disturb)\b",
     "turn off do not disturb", r"\b(allow|notifications back|back on|end|done|off)\b"),
    ("mute", r"\b(mute|silence|off|kill)\b", "unmute", r"\b(unmute|back on|sound on|bring)\b"),
]
# Commands that act on something specific must name it ("close the window" is not "close tab").
REQUIRE = {
    "close tab": r"\b(tab|page)\b", "new tab": r"\btab\b", "reopen tab": r"\btab\b",
    "next tab": r"\btab", "previous tab": r"\btab", "reload page": r"^(?!.*\bmemory\b).*\b(reload|refresh)",
    "show clipboard": r"\b(clipboard|copied|copy)\b", "show shelf": r"\b(shelf|dropped)\b",
    "open gmail": r"\b(mail|email|emails|inbox|gmail)\b", "open google": r"\bgoogle\b",
    "volume up": r"\b(volume|louder|sound|hear|quiet|up|raise|increase|boost|low|soft)\b",
    "volume down": r"\b(volume|quieter|softer|sound|loud|down|lower|reduce|decrease)\b",
}
YOUTUBE_PAGES = [  # "open youtube" said with one of these words means a specific page
    (r"\b(profile|channel|account|my page)\b", "open my youtube page"),
    (r"\bsubscri", "open youtube subscriptions"), (r"\bhistory|watched\b", "open youtube history"),
    (r"\bwatch later\b", "open youtube watch later"), (r"\bliked\b", "open youtube liked videos"),
]


# A command sentence talks about Bolt's world: tabs, pages, songs, sound, notifications, the island.
# A word from outside it ("refresh my memory", "turn up the heat", "mute rahul in the group") means the
# sentence is about something else, so it is passed on (AI layer or "didn't catch that"), never guessed.
# The vocabulary is every word of the catalogue and keyword lists, plus the words below.
FILLER = set("""a an the this that these those it its it's i i'm me my mine you your we our us all everything
please pls now right just can could would will you'd i'd want wanna like to for of on in at with and or so
do does did is are was be am go get got make put let let's turn switch hey bolt ok okay hi yeah yes some
bit little more much too very again up down off one current open show take give tell what what's whats
which how check see need hit jump move bring way really barely kinda super thing there here new any""".split())
DOMAIN = set("""browser window tab tabs page site website song songs music track tracks audio sound sounds video
videos playback player media volume speaker speakers mode notification notifications alert alerts
focus quiet silent cpu ram usage processor computer pc laptop screen list home mail email inbox""".split())


def _words(text: str) -> set[str]:
    return set(re.findall(r"[a-z']+", text.lower()))


def _stem(w: str) -> str:
    for suf in ("ing", "ed", "es", "s"):
        if w.endswith(suf) and len(w) - len(suf) >= 3:
            return w[: -len(suf)]
    return w


def _vocab() -> set[str]:
    rx = [r for _, ra, _, rb in OPPOSITES for r in (ra, rb)] + list(REQUIRE.values())
    text = " ".join([*CATALOG, *(p for alts in CATALOG.values() for p in alts),
                     *(re.sub(r"\b|[()?|'*.]", " ", r) for r in rx)])
    return {_stem(w) for w in _words(text) | FILLER | DOMAIN}


def _stray(text: str) -> bool:
    return any(_stem(w) not in VOCAB for w in _words(text))


def _guard(canon: str, text: str) -> str:
    t = text.lower()
    g = _guard_kw(canon, t)
    return "" if not g or _stray(t) else g


def _guard_kw(canon: str, t: str) -> str:
    for a, ra, b, rb in OPPOSITES:
        if canon in (a, b):
            ha, hb = bool(re.search(ra, t)), bool(re.search(rb, t))
            return a if ha and not hb else b if hb and not ha else ""
    if canon.startswith("open youtube"):
        for rx, page in YOUTUBE_PAGES:
            if re.search(rx, t):
                return page
        return canon if re.search(r"\byoutube\b", t) else ""
    if canon in REQUIRE and not re.search(REQUIRE[canon], t):
        return ""
    return canon


VOCAB = _vocab()


class Matcher:
    def __init__(self, model_dir: Path):
        import onnxruntime as ort
        from tokenizers import Tokenizer
        self.tok = Tokenizer.from_file(str(model_dir / "tokenizer.json"))
        self.tok.enable_truncation(64)
        self.tok.enable_padding(pad_id=0, pad_token="[PAD]")
        so = ort.SessionOptions(); so.intra_op_num_threads = 2
        self.sess = ort.InferenceSession(str(model_dir / "onnx" / "model.onnx"), so, providers=["CPUExecutionProvider"])
        self.inputs = {i.name for i in self.sess.get_inputs()}
        self.labels, phrases = [], []
        for canon, alts in CATALOG.items():
            for p in [canon, *alts]:
                self.labels.append(canon); phrases.append(p)
        self.vecs = self._cached(model_dir, phrases)

    def embed(self, texts: list[str]) -> np.ndarray:
        enc = self.tok.encode_batch([t.lower() for t in texts])
        ids = np.array([e.ids for e in enc], dtype=np.int64)
        mask = np.array([e.attention_mask for e in enc], dtype=np.int64)
        feed = {"input_ids": ids, "attention_mask": mask}
        if "token_type_ids" in self.inputs:
            feed["token_type_ids"] = np.zeros_like(ids)
        out = self.sess.run(None, feed)[0]                       # tokens x 384
        m = mask[..., None].astype(np.float32)
        v = (out * m).sum(1) / np.clip(m.sum(1), 1e-9, None)
        return v / np.linalg.norm(v, axis=1, keepdims=True)

    def _cached(self, model_dir: Path, phrases: list[str]) -> np.ndarray:
        key = hashlib.sha1(json.dumps(phrases).encode()).hexdigest()[:12]
        f = model_dir / f"catalog-{key}.npy"
        if f.exists():
            return np.load(f)
        v = self.embed(phrases)
        for old in model_dir.glob("catalog-*.npy"):
            old.unlink(missing_ok=True)
        np.save(f, v)
        return v

    def match(self, text: str) -> dict:
        """{"phrase": canonical or "", "score": best, "second": best other command}."""
        sims = self.vecs @ self.embed([text])[0]
        best = int(sims.argmax()); canon = self.labels[best]; score = float(sims[best])
        second = max((float(s) for s, l in zip(sims, self.labels) if l != canon), default=0.0)
        guarded = _guard(canon, text) if score >= MIN_SCORE else ""
        # the margin only matters when the guard kept the model's own pick; a keyword-settled opposite stands
        ok = guarded and (guarded != canon or score - second >= MIN_MARGIN or self._pair(canon))
        return {"phrase": guarded if ok else "", "best": canon, "score": round(score, 3), "second": round(second, 3)}

    @staticmethod
    def _pair(canon: str) -> bool:
        """Opposite pairs are settled by keywords, so their near-tie with each other isn't a reason to refuse."""
        return any(canon in (a, b) for a, _, b, _ in OPPOSITES)
