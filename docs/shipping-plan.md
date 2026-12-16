# Shipping Bolt to friends — decisions

Decided 2026-12-08. Bolt is given free to many friends (open source, not sold). Every design choice must work on
*their* laptops, with *their* accounts, without costing the owner money or leaking anyone's data.

## 1. Cloud AI: each friend uses their own key (never one shared key)

**Rule: no API key is ever built into Bolt.**

- **Anyone can take it.** A key inside the app can be pulled out by anyone who has a copy, and then used on your bill.
- **Free limits get shared.** A free tier is per account. One key shared by 20 friends hits its daily limit in
  hours, and then Bolt stops for everyone.
- **It breaks the rules.** Providers' terms forbid sharing a key with other people.
- **Each person stays in control.** Each friend can see their own usage and switch the cloud off.

**How it works for a friend:**

1. **No key (the default):** Bolt works fully on their PC: wake word, speech to text, voice, quick commands, files,
   apps and windows. Only the "ask anything" AI needs a key.
2. **Their own free key (optional):** Settings → AI → *Connect a cloud AI*.
   - Bolt explains how to get a free key (Groq or OpenRouter) in about 2 minutes; the friend pastes it in.
   - Bolt stores it encrypted for that Windows user (DPAPI) and never logs it.
   - Bolt sends only the text of the request (section 4).
3. **If their key's quota runs out or the internet drops:** Bolt falls back to the quick commands and says so
   ("I need the internet for that, but I can still open apps, files and windows").

Not chosen: running a server that holds one key for everyone. It would cost money and need uptime, abuse protection
and a privacy policy. Reconsider only if Bolt ever gets many non-technical users.

## 2. Lightweight, and no local AI model (decided 2026-12-08)

- **Friends' laptops may be low-end with no GPU.** Bolt must run well on a CPU-only, low-RAM laptop and never
  require a GPU. Speech to text, the voice and the wake word already run on the CPU.
- **Everyone has internet,** so there is no offline AI. The AI brain is the cloud (Groq) with the friend's own key.
  The local AI model (old milestone M2b: llama.cpp + Qwen3, a 1–5 GB download using several GB of RAM) is dropped.
- **Nothing heavy by default:** no big models, runtimes or large downloads. Anything that adds noticeable RAM, CPU
  or disk is discussed before it's built.
- **Speeds are measured** on a low-end laptop before telling anyone what to expect. Not done yet.

## 3. Web search and questions about the web

- **No key needed:** "search X", "open YouTube and search Y" open the browser. This already works.
- **Answers from the web** ("what's the weather", "who won the match"):
  - Uses a search API with the friend's own free key (Brave Search or Tavily; both have free tiers — limits to be
    checked at sign-up), or the search built into their cloud AI, if it has one.
  - The same rule as section 1: no shared key.
  - Without a key, Bolt opens the search in the browser and says it can't read results itself.

## 4. Privacy (same promise for every friend)

- Audio, wake word, speech to text and the voice always stay on the PC.
- A cloud AI receives only the request text and the context the planner needs (window titles, names of files
  found). Never file contents, recordings or screenshots.
- Requests that mention passwords, OTPs, banking or cards always stay local.
- No telemetry or analytics. Logs and the action log stay in `%LOCALAPPDATA%\Bolt`, and the friend can view and
  delete them.
- Each friend's settings, notes, keys and memory are theirs alone. Nothing syncs to the owner.

## 5. Installer and updates

- **One installer** with:
  - Bolt.exe;
  - a private embedded Python with the agent's packages (friends don't install Python);
  - the small models: wake word, speech to text, Kokoro voice, command matcher.
  - No large AI model (section 2).
- **Signing:**
  - Today's dev package needs Developer Mode, so it can't be given to friends.
  - Options:
    1. A signed MSIX (needs a code-signing certificate; a paid service such as Azure Trusted Signing).
    2. A self-signed certificate each friend must trust by hand (awkward).
    3. A normal unpackaged installer, in which case Windows hides notifications from Bolt (Phase 4).
  - To decide before the first release.
- **Updates:** Bolt checks GitHub Releases and asks before updating.

## 6. Must work for everyone, not just the owner

- **Wake word:**
  - "Hey Bolt" is trained on 54+ voices and accents, never on one person's voice only.
  - Friends' recordings (`record_voice.py <name>`) are used to *test*, and to train only as part of a mix.
  - Each release reports the wake rate on real voices from several people.
- **Microphones and speakers:** must work with laptop mics, headsets and Bluetooth (to be tested).
- **Different setups:** Windows language and region, apps installed in odd places, Chrome/Edge/Firefox, no
  Spotify — each tool checks and says plainly when something isn't there.
- **Shortcut:** must not clash with other apps (the shortcut already falls back when it's taken).

## 7. Licences (free, non-commercial sharing)

- Shipped code and models are permissive: MIT and Apache-2.0 (`THIRD_PARTY_NOTICES.md`).
- The "Hey Bolt" model was trained with some non-commercial data (CC BY-NC). That's fine for giving Bolt away free;
  it would need retraining before any paid version.
- The notices file ships inside the installer.
