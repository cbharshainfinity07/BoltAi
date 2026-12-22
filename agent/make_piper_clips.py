r"""Makes wake-word training clips in hundreds of voices with Piper (libritts_r, 904 speakers, CC BY 4.0).

    python make_piper_clips.py <voice.onnx> <out folder> <part> <parts>

GitHub runs it (.github/workflows/wake-clips.yml, started by hand). The 150 speakers the hard voice test uses
(tests/voice/hard_test.py) are never used here, so that test stays fair. Writes FLAC, 16 kHz mono:
  positive/  "Hey Bolt" in many ways, some running straight into the next word
  negative/  look-alikes, half phrases and ordinary sentences: not the wake word
  talk/      longer sentences, mixed together later as "other people talking"
"""
import random, sys
from pathlib import Path

import numpy as np
import soundfile
from piper import PiperVoice, SynthesisConfig
from scipy.signal import resample_poly

POSITIVE = [("Hey Bolt!", 5), ("Hey Bolt.", 5), ("Hey, Bolt.", 3), ("Hey Bolt?", 1), ("[[ hˈeɪ bˈoːlt ]]", 3), ("[[ hˈɛ bˈoʊlt ]]", 2),
            ("[[ hˈeɪ bˈɔlt ]]", 3), ("[[ hˈeɪ bˈɔːt ]]", 3), ("[[ hˈeɪ bˈɔːɹt ]]", 3), ("[[ hˈeɪ bˈɜːt ]]", 1), ("[[ həbˈoʊlt ]]", 2)]
RUN_ON = ["what", "open", "set", "play", "close", "turn", "make", "tell", "how", "put", "find", "take"]
NEGATIVE = ["Hey.", "Hey, what?", "Hey there.", "Hey Bob.", "Hey Paul.", "Hey buddy.", "Hey baby.", "Hey, but why?", "Hey, be quiet.", "Hey Siri.", "Hey Google.",
            "Hey Alexa.", "Hey Beth.", "Hey Brad.", "Hey, both of you.", "Bolt.", "Usain Bolt.", "A nut and a bolt.", "He bolted.", "About.", "A bit.", "A boy.", "A ball.", "A bowl.",
            "He built it.", "He will.", "They were.", "They bowed.", "Maybe.", "Obey.", "Baby boat.", "A big boat.", "Eight bolts.", "They both.", "Play ball.", "Say both.",
            "Good bye.", "The grave.", "Her card.", "Her eyes.", "In the lock.", "Heaven be praised.", "Hey, wait.", "Hay bale.", "Payable.", "Able.", "Hello world.", "Cobalt.", "Rebel."]
TALK = ["I went to the shop this morning, but they had already run out of bread, so I bought some rice instead.",
        "She said the meeting moved to Thursday, and nobody had told the other team about it.",
        "If you take the second road on the left you will see a big blue gate, and the house is behind it.",
        "They played cricket until it was too dark to see the ball, then walked home together.",
        "He bought a phone last year and the battery is already bad, so he wants to replace it.",
        "Can you believe the price of tickets now? We paid almost double what we paid before.",
        "The doctor told her to rest for a week, but she was back at work after two days.",
        "We should leave by eight, because the traffic near the bridge is terrible on Mondays.",
        "My sister is learning to drive, and yesterday she reversed into a flower pot.",
        "The film was fine, but the book was much better, and the ending made more sense."]


def main():
    voice, out, part, parts = PiperVoice.load(sys.argv[1]), Path(sys.argv[2]), int(sys.argv[3]), int(sys.argv[4])
    test = set(np.random.default_rng(5).permutation(voice.config.num_speakers)[:150].tolist())     # the same line as in hard_test.py
    speakers = [s for s in range(voice.config.num_speakers) if s not in test][part::parts]
    rng = random.Random(100 + part)
    ways = [t for t, w in POSITIVE for _ in range(w)]
    for d in ("positive", "negative", "talk"):
        (out / d).mkdir(parents=True, exist_ok=True)

    def save(kind, i, sp, text, speed):
        pitch = rng.uniform(1.12, 1.35) if rng.random() < 0.12 else 1.0      # some higher, childlike voices
        cfg = SynthesisConfig(speaker_id=sp, length_scale=speed * pitch, noise_scale=rng.uniform(0.5, 0.9), noise_w_scale=rng.uniform(0.6, 1.0))
        chunks = list(voice.synthesize(text, syn_config=cfg))
        a = np.concatenate([c.audio_int16_array for c in chunks]).astype(np.float64)
        a = resample_poly(a, int(round(1600 / pitch)), int(round(chunks[0].sample_rate / 10)))
        k = np.flatnonzero(np.abs(a) > 0.02 * np.abs(a).max())
        a = a[max(0, k[0] - 960): k[-1] + 960]
        soundfile.write(out / kind / f"p{part}_{sp:03d}_{i:02d}.flac", (a / np.abs(a).max() * 0.9 * 32767).astype(np.int16), 16000)

    for n, sp in enumerate(speakers):
        for i in range(14):
            fast = rng.random() < 0.35
            text = rng.choice(ways)
            if i >= 10:                                                     # one breath: "Hey Bolt what..."
                text, fast = f"Hey Bolt {rng.choice(RUN_ON)}", True
            save("positive", i, sp, text, rng.uniform(0.55, 0.85) if fast else rng.uniform(0.85, 1.5))
        for i in range(9):
            save("negative", i, sp, rng.choice(NEGATIVE), rng.uniform(0.6, 1.3))
        save("talk", 0, sp, rng.choice(TALK), rng.uniform(0.8, 1.1))
        if n % 40 == 39:
            print(f"{n + 1}/{len(speakers)} voices", flush=True)


if __name__ == "__main__":
    main()
