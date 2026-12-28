A small update that fixes "Hey Bolt" going silent when the microphone comes and goes. If you have Bolt already, just install this over it: your settings, reminders and memory stay.

## What's new

- **Fixed: "Hey Bolt" stayed off until Bolt was started again** if no microphone was connected when it started, or if the one in use was unplugged. Now Bolt waits for a microphone and carries on by itself a few seconds after there is one.
- **It tells you when there's no microphone**, and what to do about it, when you press the shortcut and in Settings.
- **Replies play where you're listening.** If you connect headphones after Bolt started, its voice now goes there too.
- **Better guesses when it isn't sure what it heard** (only with the second speech model, on PCs with 12 GB of memory or more, and with your own AI key): the AI gets both versions and picks the one that makes sense. In a calm room that gets about 1 or 2 more requests in 100 right. It's no extra request. You can turn it off in Settings › Bolt AI.
- **Safer lists.** The AI can't empty a whole list unless you said so.

Coming from 0.1.0? The big step in hearing came with [0.2.0](https://github.com/cbharshainfinity07/BoltAi/releases/tag/v0.2.0), and it's all in here. How Bolt is measured, and what still goes wrong: [Tested](https://github.com/cbharshainfinity07/BoltAi#-tested).

## Install

1. Download **BoltSetup.exe** below and open it.
2. Windows will probably say **"Windows protected your PC"**. That appears because the installer isn't signed yet (a certificate costs money, and Bolt is free). Click **More info**, then **Run anyway**, if you trust it. You can check the file first, see below.
3. Say **"Hey Bolt, what time is it"**.
4. For questions that need AI, make your own free key at [console.groq.com/keys](https://console.groq.com/keys) and paste it in **Settings › Bolt AI**. Everything else works without it.

**You need** Windows 10 (2004 or newer) or 11, 64-bit, and about 1.4 GB of disk space once installed (the download is about 800 MB). No graphics card needed. On PCs with 12 GB of memory or more, setup offers a second speech model that hears better in noisy rooms (650 MB more).

## Some things to try

- "Set a timer for 10 minutes" · "wake me up at 7" · "remind me to drink water every hour"
- "Play Tum Hi Ho on YouTube" · "play some music" · "volume 40"
- "Will it rain tomorrow" · "do I need a jacket" · "100 dollars in rupees" · "20% off 1500"
- "Shut down in 30 minutes" · "mute at 10 pm"
- "Put Chrome on the left and Notepad on the right" · "rename notes to class notes" · "undo"
- "Good morning" (weather, calendar and reminders in one go)

None of these need a key.

## Good to know

- **Bolt is still young.** This version was installed, used, updated and removed again on three fresh Windows PCs at GitHub, and it runs on the laptop it is made on. It hasn't been on many different PCs yet, so please [tell me what breaks](https://github.com/cbharshainfinity07/BoltAi/issues).
- **Plugging a microphone in and out** was tested with a virtual sound card, not with many real USB and Bluetooth headsets. If yours isn't picked up, tell me which one it is.
- **English only.** It can translate, but you talk to it in English.
- **It still mishears.** Real people get about seven in ten requests right in a calm room, and fewer in a loud one: with several people talking, or from across a noisy room, expect to repeat yourself.
- **Notifications from other apps** can't show on the island in this version: Windows shares them only with signed packages.
- **Messages, emails and calls** are made ready for you in WhatsApp, your mail app or Phone Link. You press Send yourself. This part is new and not yet tried in many apps.
- "Hey Bolt" is heard on your PC and your voice never leaves it. Only the text of an AI question goes to Groq, with your key. [All about privacy](https://github.com/cbharshainfinity07/BoltAi#-privacy).
- **Remove it** like any other app: Settings › Apps › Bolt.

## Check the file

SHA-256 of `BoltSetup.exe`:

```
@SHA@
```

In PowerShell: `Get-FileHash BoltSetup.exe`. The file was built by [this run on GitHub](@RUN@) from the public code, not on somebody's own PC.

Bolt is free and open source (GPL-3.0). The parts it uses are listed in [THIRD_PARTY_NOTICES.md](https://github.com/cbharshainfinity07/BoltAi/blob/main/THIRD_PARTY_NOTICES.md).
