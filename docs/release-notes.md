Turn your PC's screen off from your phone, and fewer wakes by mistake. Install this over an older version: your settings, reminders and memory stay.

## What's new

- **New: the PC's screen off while you use it from your phone.** A new button next to **End** makes the PC look switched off for whoever is near it, sound included, while your phone still sees and controls everything. It stays off when you end the control. A key or a click on the PC locks Windows. ([How it works](https://github.com/cbharshainfinity07/BoltAi/blob/main/docs/phone.md#seeing-and-controlling-the-pc))
- **Fewer wakes by mistake.** People talking in a quiet room woke Bolt four times in 50 minutes on the laptop it is made on; the check is stricter there now. The price: it misses a few more real calls, most of all from across the room (of 2,016 calls by strangers it hears 83 in 100 on a big laptop and 80 on a small one; 87 and 85 before). If it misses you, say it again a little closer, or press `Ctrl+Alt+Space`.
- **iPhone:** connecting, talking, the touchpad and typing were tried on a real one, on the same Wi-Fi. The curly quotes it writes arrive as plain ones.

**Good to know about the black screen:** use it with a Windows password, or locking protects nothing. The PC still runs, so its fan and lights go on. Start, Alt+Tab and notifications stay hidden too, but one may flash for a moment (0.14 seconds at most in our tests; notifications couldn't be tested there). A locked PC can't be used from the phone until somebody signs in at the PC. If Bolt itself crashed, the screen would be visible again. New, and tried on one laptop so far.

Coming from an older version? Everything from [0.2.4](https://github.com/cbharshainfinity07/BoltAi/releases/tag/v0.2.4) (Bolt on your phone, and finding emails in Gmail) is in here too. How Bolt is measured, and what still goes wrong: [Tested](https://github.com/cbharshainfinity07/BoltAi#-tested).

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
- **Waking by mistake** was watched on one laptop in one room only. If Bolt still wakes by itself at your place, [tell me](https://github.com/cbharshainfinity07/BoltAi/issues) what was going on around it.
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
