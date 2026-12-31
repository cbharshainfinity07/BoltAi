Bolt comes to your phone. Install this over an older version: your settings, reminders and memory stay.

## What's new

- **New: Bolt on your phone.** Talk or type to Bolt on your PC from anywhere, see the battery, change the volume and the music, lock the PC. There is no app to install, it's a web page. Switch it on in **Settings › Phone**, scan the code, choose a PIN.
- **New: see and use your PC's screen from your phone.** Switched on separately. It asks for your PIN every time, five wrong ones remove the phone, and a red dot on the PC shows that a phone is in control; click it to stop. The two connect directly where the networks allow it, otherwise through the relay, which is slower.
- **New: find emails in Gmail.** "Search my mail for the electricity bill", "show me the latest email from Priya": Bolt opens Gmail's own search, newest first.
- **Better in noisy rooms.** In a test of 750 requests with noise, music or people talking, 635 were understood (610 before), and 628 on a small laptop (598 before).

Everything between phone and PC is encrypted, so the relay in between can't read it. It does see that they talk, and their internet addresses. [How it works and what protects it](https://github.com/cbharshainfinity07/BoltAi/blob/main/docs/phone.md).

**New and little tried:** the phone part has been used on one Android phone and one PC so far, and not on an iPhone. The PC must be on, awake and signed in, and a locked screen can't be shown. The relay is one small free one for everybody: if it's ever full, the phone can't reach the PC until the next day.

Coming from an older version? Everything from [0.2.3](https://github.com/cbharshainfinity07/BoltAi/releases/tag/v0.2.3) (a fix for Bolt going deaf, and names you can teach it) is in here too. How Bolt is measured, and what still goes wrong: [Tested](https://github.com/cbharshainfinity07/BoltAi#-tested).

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
