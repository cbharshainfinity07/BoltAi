Bolt hears you much better, and answers faster. If you have Bolt already, just install this over it: your settings, reminders and memory stay.

## What's new

- **"Hey Bolt" works for far more people.** Of 2,000 calls by real people it had never met, 90% now wake it, and 87% on a small, slow laptop. In 0.1.0 it was 40%.
- **It understands people better.** With other people talking close by, it gets twice as many requests of real people right (40% instead of 20%, close to the microphone), and in a calm room 72% instead of 60%. On small laptops the step is bigger: 67% instead of 36% in a calm room.
- **Answers come sooner.** Writing down a request takes about a third of the time it did.
- **Half as many wrong guesses.** When Bolt isn't sure, it says "I didn't catch that" instead of doing something you didn't ask for.
- **Fixed:** "How is the weather" could turn into "what's the date"; "the twenty second of March" became "the 20 second"; a city with a time after it ("in Mysore this evening") lost the time.
- **You can wait a moment after "Hey Bolt"** before you go on.
- It woke by mistake once in 32 hours of recorded readings and meetings, as often as 0.1.0. On a small laptop it never did in the 23 hours of readings.

How this was measured, and what still goes wrong: [Tested](https://github.com/cbharshainfinity07/BoltAi#-tested).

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
