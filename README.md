<div align="center">

<img src="docs/assets/hero.png" alt="Bolt. The Dynamic Island for Windows that listens, acts and keeps watch." width="100%">

<br><br>

![Windows 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0D0D0F?style=for-the-badge&labelColor=FFD60A)
![.NET 10](https://img.shields.io/badge/.NET-10-0D0D0F?style=for-the-badge&labelColor=E9E3FF)
![Python 3.12](https://img.shields.io/badge/Python-3.12-0D0D0F?style=for-the-badge&labelColor=D6EAFF)
![No GPU needed](https://img.shields.io/badge/GPU-not%20needed-0D0D0F?style=for-the-badge&labelColor=B8ECC9)
[![Tests](https://img.shields.io/github/actions/workflow/status/cbharshainfinity07/BoltAi/tests.yml?branch=main&style=for-the-badge&label=Tests&labelColor=D6EAFF)](https://github.com/cbharshainfinity07/BoltAi/actions/workflows/tests.yml)
![Licence: GPL-3.0](https://img.shields.io/badge/Licence-GPL--3.0-0D0D0F?style=for-the-badge&labelColor=FFE4CF)
![Telemetry: none](https://img.shields.io/badge/Telemetry-none-0D0D0F?style=for-the-badge&labelColor=FFD9DF)

**[Watch the teaser](#-see-it)** · **[What you can say](#-what-you-can-say)** · **[Bolt Watch](#-bolt-watch)** · **[Install](#-install)** · **[Privacy](#-privacy)**

</div>

<br>

Bolt puts a small black island at the top of your Windows screen. It shows your music, messages and timers, and when you say **"Hey Bolt"** it does things on your PC: opens files, arranges windows, changes settings, works inside apps, and waits for things to happen so you don't have to.

<br>

## 🎬 See it

<div align="center">

<a href="docs/assets/bolt-teaser.mp4?raw=true"><img src="docs/assets/bolt-teaser.gif" alt="Bolt teaser: the island wakes up, then shows music, a focus timer, Hey Bolt and a message" width="400"></a>

**[⬇ Get the video with sound](docs/assets/bolt-teaser.mp4?raw=true)** (MP4, 15 seconds, 1 MB)

</div>

<br>

## ✨ What it does

<table>
<tr>
<td width="50%"><img src="docs/assets/voice.png" alt="Just say it: apps, files, windows, settings and the web, by voice"></td>
<td width="50%"><img src="docs/assets/watch.png" alt="Bolt Watch: when a PDF finishes downloading, move it to Documents"></td>
</tr>
<tr>
<td><img src="docs/assets/media.png" alt="Now playing: Spotify, YouTube and VLC with a live waveform"></td>
<td><img src="docs/assets/safe.png" alt="Asks before it acts: risky actions wait for your yes"></td>
</tr>
<tr>
<td><img src="docs/assets/alerts.png" alt="Alerts: messages, battery, Wi-Fi, Bluetooth, downloads, calendar"></td>
<td><img src="docs/assets/focus.png" alt="Everyday tools: timers, notes, clipboard history, file shelf, system monitor"></td>
</tr>
</table>

<div align="center"><sub>Illustrations in the app's style, not screenshots.</sub></div>

<br>

## 🗣 What you can say

| | Try |
|---|---|
| 🎵 **Media** | "play Tum Hi Ho on YouTube" · "play some music" · "pause the music" · "volume 40" |
| 📁 **Files** | "open my resume" · "rename notes to class notes" · "undo" |
| 🪟 **Windows** | "put Chrome on the left and Notepad on the right" · "show desktop" |
| ⚙️ **Settings** | "dark mode" · "turn on Bluetooth" · "ugh, the screen is way too bright" |
| 🧮 **Inside apps** | "open Calculator, work out 125 divided by 5 and tell me the answer" |
| ⏰ **Reminders** | "wake me up at 7" (it rings until you say stop or snooze) · "set a pasta timer for 8 minutes" · "remind me every Monday at 9 to send the report" · "remind me to drink water every hour" · "remind me when I'm back to call the bank" |
| 📅 **Your day** | "good morning" (weather, calendar, reminders) · "what's on my calendar tomorrow" · "add a meeting with Ravi on Friday from 3 to 4" (you press Save) · "add milk and eggs to my shopping list" · "read my messages" |
| 💬 **People** | "tell mom I'm on my way" · "email Priya about the trip saying we leave at 6" · "call Ravi": Bolt gets it ready, you press Send |
| ⏳ **Later** | "shut down in 30 minutes" · "mute at 10 pm" · "open Spotify at 6" |
| 🗺️ **Out and about** | "directions to the railway station" · "petrol pumps near me" · "will it rain tomorrow" · "do I need a jacket" · "weather this week" |
| ⚡ **Quick answers** | "100 dollars in rupees" · "when does the sun set" · "18 percent tip on 2400" · "20% off 1500" · "how many days until 1 January" · "what phase is the moon" · "why is my laptop so slow" |
| 🌐 **The web** | "who won the last cricket world cup" · "what's the weather near me" |
| 🧠 **Memory** | "remember my city is Hyderabad" · "when I say work mode, open VS Code and Chrome" |
| 👀 **Your screen** | "look at this window and tell me what it says" (asks before sending a picture) |

<br>

## 👁 Bolt Watch

Most assistants do things *now*. Bolt can also wait.

> "**Tell me when** Priya messages me on WhatsApp."<br>
> "**When** the download finishes, shut down the laptop."<br>
> "**Whenever** a new image lands on my desktop, tell me."<br>
> "**When** my battery drops to 15 percent, let me know."

The AI is used **once**, to understand the sentence. After that, Windows events on your own PC do the watching: no AI, no internet, and it carries on after a restart.

```mermaid
flowchart TB
    A["“When a PDF finishes<br>downloading, move it”"] --> B["AI understands it<br>(once)"]
    B --> C["Saved on your PC,<br>encrypted"]
    C --> D{"Windows event<br>matches?"}
    D -- "not yet" --> D
    D -- "yes" --> E["Bolt does it<br>and tells you"]
```

While it waits, a small circle beside the island shows it. Click the circle to see the list and stop a watch.

It can watch notifications, downloads, new files, apps opening and closing, battery and charger, the time, and your internet connection. A shutdown always gets a 30-second countdown you can stop.

<br>

## 🛡 Asks first, undoes after

- **Delete, close, sleep, restart and shut down** wait for a clear "yes" or a click.
- **Deleted files go to the Recycle Bin.** "Undo" reverses the last 10 file and settings changes.
- **Never touched:** Windows and Program Files folders, password fields, payment buttons.
- **Passwords, PINs and card numbers** are never typed or remembered, and requests about them are never sent to the AI.

<br>

## 🔒 Privacy

| Stays on your PC | Sent to Groq, with your own key, only for AI requests |
|---|---|
| Your voice, the wake word and speech to text | The text of what you asked, in up to 3 versions if Bolt isn't sure what it heard (you can switch that off). For a follow-up like "and tomorrow?", also your last 3 requests from the past 3 minutes |
| Bolt's spoken replies | The time, battery level, free disk space, and the names and titles of open windows |
| Your files' contents | Facts you asked Bolt to remember |
| Logs, notes and clipboard history | Results of the steps it takes, such as file names, or the text in an app it's working in |
| | A picture of one window, only after you say yes each time |

**Phone control** is off until you switch it on. Then your phone and PC meet at a small relay online, which can't read what they send but sees that they talk, and their internet addresses. [More](docs/phone.md).

Keys, memory and watches are encrypted for your Windows account. There is no telemetry and no account. While your PC is locked, Bolt only does harmless things (timers, music, volume, the time). Weather requests send only the place to [Open-Meteo](https://open-meteo.com) (places looked up are kept encrypted on your PC, so they are asked once), and money questions only the two currencies to [Frankfurter](https://frankfurter.dev).

**Your calendar and messages** never go to the AI: Bolt reads them out itself. The calendar comes straight from Google, Outlook or iCloud through your own private link (Settings › Utilities), which is stored encrypted.

**Messages, emails and calls** are written on your PC, without the AI, when you ask in a sentence like the ones above. Bolt opens them in WhatsApp, your mail app or Phone Link, ready to go, and never presses Send. Numbers and addresses you tell it ("remember mom's number is …") are encrypted, never given to the AI and never written to the log.

**If you say you want to hurt yourself**, Bolt answers with the free helpline of your country, on the PC and without the AI.

**No key?** The wake word, quick commands, alarms, reminders, lists, your calendar, weather, sums, money, files, windows, media and tools all work without any AI.

<br>

## 🚀 Install

**[Download BoltSetup.exe](https://github.com/cbharshainfinity07/BoltAi/releases/latest)** (about 800 MB), open it, and say "Hey Bolt, what time is it". No Python, .NET or administrator password needed. Windows 10 (2004) or 11, 64-bit, about 1.4 GB of disk space.

Windows will probably say "Windows protected your PC", because the installer isn't signed yet: **More info › Run anyway**, if you trust it. The release page has the file's SHA-256 to check it first. This is a first version, tried on two fresh Windows PCs at GitHub and the laptop it is made on, so please [report what breaks](https://github.com/cbharshainfinity07/BoltAi/issues). Notifications from other apps can't show on the island in the installed version; they do when you build it yourself.

### Or build it yourself

**You need:** Windows 10 (2004) or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download), [Python 3.12](https://www.python.org/downloads/), and about 700 MB for the speech models.

**1. Get the code**

```powershell
git clone https://github.com/cbharshainfinity07/BoltAi.git
cd BoltAi
```

**2. Set up the voice** (downloads the models once)

```powershell
cd agent
py -3.12 -m venv .venv
.venv\Scripts\python.exe -m pip install -r requirements.txt
.venv\Scripts\python.exe setup_models.py
cd ..
```

**3. Build and run**

```powershell
dotnet build src\Bolt.Shell
src\Bolt.Shell\bin\Debug\net10.0-windows10.0.22621.0\Bolt.exe
```

**4. Add the AI (optional).** Make a free key at [console.groq.com/keys](https://console.groq.com/keys) and paste it in **Settings › Bolt AI**.

<details>
<summary><b>Show notifications on the island too</b></summary>

<br>

Windows only shares notifications with packaged apps. Turn on **Developer Mode** in Windows settings, then register the build and start **Bolt (dev)** from the Start menu:

```powershell
Add-AppxPackage -Register "src\Bolt.Shell\bin\Debug\net10.0-windows10.0.22621.0\AppxManifest.xml"
```

</details>

<br>

## 🧩 How it works

```mermaid
flowchart TB
    subgraph PC["Your PC"]
        MIC["🎙 Hey Bolt<br>openWakeWord"] --> STT["Speech to text<br>Whisper small.en"]
        STT --> Q{"Quick command?"}
        Q -- yes --> T["Tools<br>files · windows · settings · apps"]
        SAFE{"Risky?"} -- "ask you first" --> T
        T --> ISL["The island<br>Direct3D 11 + Direct2D"]
        T --> TTS["Spoken reply<br>Kokoro voice"]
    end
    Q -- "no" --> AI["AI planner<br>gpt-oss-120b on Groq"]
    AI -- "picks a tool" --> SAFE
```

| Part | Where | Built with |
|---|---|---|
| Island, tools, settings | [`src/Bolt.Shell`](src/Bolt.Shell) | C#, .NET 10, WPF, Direct3D 11, DirectComposition |
| Voice agent | [`agent`](agent) | Python, faster-whisper, Parakeet, Hush, openWakeWord, Kokoro, MiniLM |
| Voice tests | [`tests/voice`](tests/voice) | Real sentences, checked against the real PC |
| Development log | [`docs/DEVLOG.md`](docs/DEVLOG.md) | Every phase, measurement, bug and gap |

<br>

## 🧪 Tested, with the misses shown

| Test | Result |
|---|---|
| **Bolt Watch:** real notifications, downloads, files, apps and a shutdown countdown (dry run) | **31 / 31** |
| **Hard cases:** misheard speech, vague requests, safety traps | **41 / 44** best full run; the 3 misses were then fixed and passed on a rerun |
| **Commands matched by meaning,** on sentences it had never seen | **24 / 28** right, 0 wrong, 4 missed |

These were typed into Bolt, so they test what it does, not how well it hears.

**Hearing is tested on every code change.** [GitHub's free Windows PCs](https://github.com/cbharshainfinity07/BoltAi/actions/workflows/tests.yml) build Bolt, then computer voices say "Hey Bolt, …" to its real voice agent: clearly, in an Indian accent, fast, quietly, across a room, and over noise and music. Open a run to see the scores.

**A harder hearing test** (2026-12-27; real people's "Hey Bolt" and people reading aloud measured again on 2026-12-28 for 0.2.2; real people's "Hey Bolt" once more on 2026-12-31 for 0.2.5, which is stricter in quiet rooms after talk in the room woke it by mistake: 87.5% and 84.9% before): the same recordings played to version 0.1.0 and to this one, on GitHub's PCs. "Big" is a laptop with 12 GB of memory or more, where Bolt uses a second speech model; "small" is one with less.

| | 0.1.0, big | **Now, big** | 0.1.0, small | **Now, small** |
|---|---|---|---|---|
| **Real people's "Hey Bolt"** (2,016 calls by people it never learned from): woke | 39.9% | **83.3%** | | **80.5%** |
| **Computer voices** (1,800 requests, 150 voices): woke **and** got the words right | 87.7% | **95.7%** | 87.2% | **94.6%** |
| … in the 9 easier conditions (soft, fast, far away, music…) | 98.4% | **99.4%** | 98.6% | **99.3%** |
| … with loud noise or other people talking | 55.6% | **84.4%** | 53.1% | **80.7%** |
| **Real people's requests** (480 recordings by 9 people), calm room: right | 60.4% | **71.9%** | 35.6% | **66.7%** |
| … with loud noise or other people talking: right | 18.2% | **34.9%** | 8.3% | **33.9%** |
| … all rooms: wrong, instead of "I didn't catch that" | 56.5% | **28.4%** | 46.9% | **24.0%** |
| **Woke by mistake:** 22.7 hours of people reading aloud | 0 times | **0 times** | 0 times | **0 times** |
| … 9.1 hours of recorded meetings | 1 time | **0 times** | | |

"Right" means at least 85% of the words, so "turn off the porch lights" instead of "light" already counts as wrong. The real people talked to a home assistant in their own words, half of the time from across the room, and they are much harder than computer voices. Expect something in between from your own voice.

**Known limits**

- "Hey Bolt" doesn't always wake: about one call in five by strangers is missed, and more from across the room. You can also press `Ctrl+Alt+Space` (if another app uses it, the tray menu shows the shortcut Bolt picked instead).
- Loud rooms are still hard. With a loud fan or somebody else talking just as near, expect to repeat yourself.
- The voice agent uses about 0.7 to 1.2 GB of memory while it's running, and about 0.4 of a processor core while it waits for "Hey Bolt" (i5-13450HX). On laptops with less than 12 GB it unloads what it isn't using.
- Groq's free tier covers roughly 40 AI requests a day. Quick commands have no limit.
- An alarm needs the PC on or asleep, not shut down. A sleeping PC wakes for it only where Windows allows wake timers, usually when it's plugged in (not yet tried on a PC that was really asleep), so don't trust it with a flight.
- English only. Tested on one Windows 11 laptop so far.

<br>

## 🗺 Roadmap

- [x] Island, media player, alerts and everyday tools
- [x] "Hey Bolt", offline commands and natural voice replies
- [x] AI planner, PC control, memory and screen vision
- [x] Bolt Watch
- [x] One-click installer (not signed yet)
- [x] Control your PC from your phone, anywhere ([how it works](docs/phone.md)): talk or type, see the screen, use the mouse and keyboard, and turn the PC's own screen off meanwhile. Tried on one Android phone and one iPhone

<br>

## 🙏 Built on

[Whisper](https://github.com/openai/whisper) · [faster-whisper](https://github.com/SYSTRAN/faster-whisper) · [openWakeWord](https://github.com/dscripka/openWakeWord) · [Parakeet](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2) · [Hush](https://github.com/pulp-vision/Hush) · [Kokoro](https://huggingface.co/hexgrad/Kokoro-82M) · [Vortice](https://github.com/amerkoleci/Vortice.Windows) · [Open-Meteo](https://open-meteo.com) · [Frankfurter](https://frankfurter.dev)

Bolt isn't affiliated with Apple or Microsoft.

<br>

## 📄 Licence

Copyright © 2026 cbharshainfinity07. Bolt is free software under the [GNU GPL v3.0](LICENSE) (GPL-3.0-only): you can use, change and share it, and if you share your version, you share its source code under the same licence. It comes with no warranty.

Two parts are separate:

- **The "Hey Bolt" wake word** (`agent/models/hey_bolt*.onnx`) was trained partly on non-commercial data, so it's shared for non-commercial use only, under [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/). Bolt works without it, using the keyboard shortcut.
- **The speech model** (`bolt-speech-2`, downloaded by the setup) is a changed Whisper (MIT). Some of the recordings it learned from may only be used non-commercially, so please don't use it commercially.
- **Other people's work** keeps its own licence, listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

<div align="center"><br>

**If Bolt made you smile, leave a ⭐**

</div>
