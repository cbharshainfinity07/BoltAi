# Third-party software and models used by Bolt

Bolt's own code is GPL-3.0-only (`LICENSE`). The "Hey Bolt" models, `agent/models/hey_bolt*.onnx`
(the first listener, the second ear, the judge of doubtful wakes and the voice follower), are not: they are shared under CC BY-NC-SA 4.0 because of their training data (last table). Everything below keeps its own licence.

The code and models Bolt ships with are permissively licensed. Some data used to *train* the wake word is
non-commercial; see the last table.
GPL parts were avoided on purpose: **Piper** (`piper-tts`, GPL-3.0) was removed, and **espeak-ng** (GPL-3.0) is not used.
Check this list before adding anything new.

## Models (downloaded by `agent/setup_models.py`)

| Model | Used for | Licence | Source |
|---|---|---|---|
| Kokoro-82M v1.0 (int8 ONNX) and its voices | natural spoken replies | Apache-2.0 | hexgrad/Kokoro-82M, onnx-community/Kokoro-82M-v1.0-ONNX |
| g2p_en checkpoint20 (weights only) | guessing how names are pronounced | Apache-2.0 | Kyubyong/g2p (Kyubyong Park, Jongseok Kim) |
| Whisper small.en (changed: taught to follow one voice in noise and crowds, on short pieces of sound and with real people's requests, then made smaller; `bolt-speech-2`) | speech to text | MIT, like Whisper; some of the recordings it learned from may only be used non-commercially (below), so please don't use it commercially | openai/whisper-small.en; what it learned from: "Data used only to teach the speech model" |
| Whisper base (faster-whisper conversion) | hearing "Hey Bolt" through noise, and the strict last check on it | MIT | openai/whisper, Systran/faster-whisper-base |
| Parakeet TDT 0.6B v2 (int8 ONNX conversion, unmodified) | a second speech to text opinion, on PCs with 12 GB of memory or more | CC BY 4.0 | NVIDIA, nvidia/parakeet-tdt-0.6b-v2; istupakov/parakeet-tdt-0.6b-v2-onnx |
| Hush (`agent/models/hush.onnx`, included with Bolt; changed: made into one ONNX file by `training/hush/export.py`) | taking other voices and noise out in a loud room | Apache-2.0, `agent/models/hush-LICENSE.txt` | weya-ai/hush, pulp-vision/Hush; built on DeepFilterNet (Hendrik Schröter and others, MIT/Apache-2.0) |
| all-MiniLM-L6-v2 | matching commands by meaning | Apache-2.0 | sentence-transformers |
| openWakeWord melspectrogram and embedding models | "Hey Bolt" wake word features | Apache-2.0 | dscripka/openWakeWord |
| spaCy en_core_web_sm 3.8 | sentence grammar for pronunciation | MIT | explosion/spacy-models |

`agent/natural_voice.py` contains a small re-implementation of g2p_en's inference code (Apache-2.0); the
ARPAbet → misaki symbol table is Bolt's own.

`training/hey_bolt/scripts/train_local.py` is openWakeWord's training script (Apache-2.0, David Scripka), changed to run locally
on Windows.

The teaser video uses the **Inter** font (SIL Open Font License 1.1). The teaser is made with HyperFrames
and GSAP, with music and sound effects generated in `docs/marketing/bolt-teaser-video/tools/`.

## Python packages (`agent/requirements.txt`)

| Package | Licence |
|---|---|
| faster-whisper, ctranslate2, onnxruntime, sounddevice, onnx-asr | MIT |
| openwakeword, tokenizers, huggingface_hub, misaki | Apache-2.0 |
| spacy and its helpers (thinc, srsly, cymem, preshed, …) | MIT |
| numpy, scipy, scikit-learn | BSD |
| num2words | LGPL-2.1, used unmodified as a separate, replaceable package |
| certifi, tqdm (dependencies) | MPL-2.0, unmodified |

## Added by the installer (`installer/`)

| Part | Licence |
|---|---|
| Python 3.12 (embeddable package from python.org) | PSF License 2.0; its `LICENSE.txt` is in `agent\python` |
| .NET 10 runtime | MIT |
| Microsoft Visual C++ runtime files | Microsoft's Visual Studio licence, as redistributable files |
| Inno Setup (makes the installer) | Inno Setup License |

## .NET packages (`src/Bolt.Shell`)

| Package | Licence |
|---|---|
| Vortice.Direct2D1 / Direct3D11 / DirectComposition / DXGI | MIT |
| Serilog, Serilog.Sinks.File | Apache-2.0 |
| System.Management | MIT |
| libdatachannel 0.25.1 (`src/Bolt.Shell/Native/datachannel.dll`, unmodified): the direct connection to a phone | MPL-2.0, source: github.com/paullouisageneau/libdatachannel. Inside it: libjuice (MPL-2.0), usrsctp and libsrtp (BSD-3-Clause), OpenSSL (Apache-2.0). Texts in `datachannel-licenses.txt` |

## Windows features

Windows text-to-speech voices (Zira, David, …) are part of Windows and are used through its public API;
they are not shipped with Bolt.

## Online services Bolt calls

| Service | Used for | Terms | Notes |
|---|---|---|---|
| Open-Meteo (open-meteo.com) | weather, sunrise and sunset, air quality (`Tools/WeatherTools.cs`) | free for non-commercial use, no key; data CC BY 4.0, credit: "Weather data by Open-Meteo.com" | only the place name and its coordinates are sent |
| Frankfurter (frankfurter.dev) | exchange rates (`Tools/EverydayTools.cs`) | free, no key, also for commercial use; rates of central banks | only the two currency codes are sent, not the amount |
| The user's own calendar link (Google, Outlook, iCloud) | reading their calendar (`Sense/CalendarLink.cs`) | the user's own account | only if the user pastes the link; read only, straight to this PC |
| Bolt's relay (go.mybolt.workers.dev, on Cloudflare; its code is `phone/worker.js`) or the user's own | connecting the user's phone with this PC | run by Bolt's author on Cloudflare's free plan, as it is | only with phone control switched on; passes on messages it can't read, keeps none; sees internet addresses, times and sizes |
| Cloudflare's STUN server (stun.cloudflare.com) | the direct connection to a phone (`Remote/DirectLink.cs`) | free, no account | only while a phone controls the screen; sees the internet addresses of both |
| Groq (the user's own key) | the AI planner, web answers, vision | the user's own Groq account | see docs/architecture-pc-control.md for what is sent |

## Data used only to train the "Hey Bolt" wake word (not shipped)

These were used on this PC to train `agent/models/hey_bolt*.onnx`; none of the data is included with Bolt. Several
are **non-commercial** licences. That is fine for Bolt as a free, non-commercial open-source project (the owner's
decision, 2026-12-08); a commercial release would need the wake word retrained without them.

| Data | Used for | Licence | Source |
|---|---|---|---|
| Kokoro-82M voices | spoken "Hey Bolt" and look-alike clips | Apache-2.0 | hexgrad/Kokoro-82M |
| Piper voice `en_US-libritts_r-medium` (754 of its speakers) | more spoken clips, and crowds talking in the background | trained on LibriTTS-R, CC BY 4.0; Piper itself is GPL-3.0, used only as a tool | rhasspy/piper-voices |
| Windows voices (Zira, David, Mark, Heera, Ravi) | more spoken clips | part of Windows | this PC |
| ACAV100M features (first 1,000,000 rows) and the false-wake validation set | "not the wake word" background speech | CC BY-NC-SA 4.0 | davidscripka/openwakeword_features |
| LibriSpeech train-clean-100 and train-other-500 (parts) | real talk that sounded like "Hey Bolt" to an earlier version (second ear only) | CC BY 4.0 | openslr.org/12, openslr/librispeech_asr |
| AMI Meeting Corpus, training meetings (one microphone on the table) | real people chatting that sounded like "Hey Bolt" to an earlier version (second ear only) | CC BY 4.0 | groups.inf.ed.ac.uk/ami, diarizers-community/ami |
| VoxConverse, development part (debates, talk shows, news) | real talk that sounded like "Hey Bolt" to Bolt (judge of doubtful wakes only); its test part is used for exams | CC BY 4.0 | robots.ox.ac.uk/~vgg/data/voxconverse, diarizers-community/voxconverse |
| Earnings-22 (companies' phone conferences, English from many countries) | no model learned from it: used to count false wakes, and part of it to choose the limits | CC BY-SA 4.0 | github.com/revdotcom/speech-datasets |
| The People's Speech, its dirty and test parts | no model learned from it: used to count false wakes, and part of it to choose the limits | CC BY 4.0 | huggingface.co/datasets/MLCommons/peoples_speech |
| Multilingual Spoken Words Corpus, English (cut from Mozilla Common Voice) | real people saying "hey", "bolt" and words like them (first ear and always-on listener) | CC BY 4.0 | MLCommons/ml_spoken_words |
| LibriSpeech with the place of every sound | real readers saying "bolt", and half a minute each of about 2,000 readers, whose voices were borrowed for "Hey Bolt" | CC BY 4.0 | gilkeyio/librispeech-alignments |
| kNN-VC and WavLM-Large | the tool that borrowed those voices; not shipped | MIT | bshall/knn-vc, microsoft/unilm |
| ESC-50 | background sounds mixed into clips | CC BY-NC 3.0 | karolpiczak/ESC-50 |
| MIT impulse responses (270 rooms) | room echo mixed into clips | not stated on the mirror; from the MIT IR Survey (McDermott lab) | davidscripka/MIT_environmental_impulse_responses |
| 1,000 music clips (Free Music Archive tracks) | background music mixed into clips | not stated on the mirror; FMA tracks carry their own Creative Commons licences, some non-commercial | lewtun/music_genres_small |

## Data used only to teach the speech model (not shipped)

`bolt-speech-2` learned from these as well as from the LibriSpeech readings and background sounds listed above.

| Data | Used for | Licence | Source |
|---|---|---|---|
| Piper voices `en_US-libritts_r-medium` and `en_GB-vctk-medium` | requests to Bolt in hundreds of voices | trained on LibriTTS-R and VCTK, both CC BY 4.0 | rhasspy/piper-voices |
| Kokoro-82M voices | more requests | Apache-2.0 | hexgrad/Kokoro-82M |
| SLURP | real people giving commands, near and far from the microphone | words CC BY 4.0, recordings **CC BY-NC 4.0** (non-commercial) | pswietojanski/slurp, zenodo.org/records/4274930 |
| Timers and Such | real people asking for timers, alarms and sums | CC0 | zenodo.org/records/4623772 |

The full licence texts come with each package (pip `*.dist-info` folders, NuGet packages) and on each model's page.
Apache-2.0 requires keeping these attributions when Bolt is distributed.
