# Bolt controls the PC — architecture (Phase 7, layer 2)

Goal: say what you want ("open my Downloads folder", "find the resume PDF I edited last week", "open Chrome and go to
GitHub", "close Spotify and turn on Do Not Disturb") and Bolt does it on this PC, shows each step on the island, and
asks before anything risky. Everything runs on this laptop; nothing needs the internet unless the task itself does.

Status: proposal, 2026-12-08. Builds on the design draft (`docs/draft/mira-draft.html`: "Agent — LLM planner with
tool calling", "Tools — apps, files, system settings, browser, UI Automation", "Secure — permission gate, audit log").

## 1. The big picture

```
 "Hey Bolt, find my resume and open it"
        │
        ▼
 ┌──────────────────────────── agent (Python, already exists) ────────────────────────────┐
 │  wake word ─► speech to text (Whisper) ─► transcript                                    │
 │                                              │                                          │
 │          ┌───────────────────────────────────┴──────────────┐                           │
 │          ▼ fast path (instant, no AI)                       ▼ smart path (new)          │
 │   L1  patterns  (VoiceCommands.cs)                   L2  Planner: cloud AI (Groq)       │
 │   L1b meaning matcher (MiniLM)                           reads the request + PC context, │
 │   "volume up", "open Downloads"                          picks tools step by step        │
 └──────────┬───────────────────────────────────────────────────────┬─────────────────────┘
            │ tool calls (JSON over the existing pipe)              │
            ▼                                                       ▼
 ┌──────────────────────────── shell (C#, Bolt.exe) ──────────────────────────────────────┐
 │  Safety gate  ─ every call is checked: safe → run · change → show · risky → ask "yes?"  │
 │  Tool registry ─ Files · Apps & windows · Browser · System · Media · Typing/UI · Bolt   │
 │  Verify        ─ did the window open? did the file open? if not: retry once, then say so │
 │  Island        ─ shows "Step 2 of 3 · Opening resume.pdf", speaks the result            │
 │  Audit log     ─ every action, on this PC, viewable and deletable                       │
 └─────────────────────────────────────────────────────────────────────────────────────────┘
            │
            ▼  Windows: Search index · Shell/Explorer · UI Automation · Core Audio · ms-settings · WinRT
```

Why two paths: the fast path already handles most daily commands with no delay. The AI only runs when a sentence is
new, vague or multi-step, so simple things stay instant and work even if the AI is switched off.

## 2. Tools (what Bolt can do)

Tools live in the C# shell, because it already has the Windows access (UI Automation, Core Audio, media, windows).
Each tool has a name, typed arguments (JSON schema the AI sees), a **risk level**, an executor and a **check** that it
worked.

| Area | Tools | Risk |
|---|---|---|
| **Files & folders** | `search_files(name, type, modified, text)` via the Windows Search index (instant, offline) · `open_file` · `open_folder` (Downloads, Documents, Desktop, any path, "my project folder") · `reveal_in_folder` · `recent_files` | safe |
| | `create_folder` · `rename` · `copy` · `move` | change (shown, undoable) |
| | `delete` → Recycle Bin only, never permanent | risky (asks) |
| **Apps & windows** | `open_app` (already: AppCatalog) · `switch_to` · `list_windows` · `minimize` / `maximize` / `snap left/right` · `show_desktop` | safe |
| | `close_app` (asks if the app has unsaved work) | change |
| **Browser** | `open_url` · `web_search` · tabs (already) · `go_to_site_section` (YouTube, Gmail… already) | safe |
| **System** | volume / mute (already) · brightness · Wi-Fi / Bluetooth on-off · Night light · DND (already) · open any Settings page (`ms-settings:`) · battery / storage / network status | safe / change |
| | lock · sleep · restart · shut down | risky (asks) |
| **Media** | play / pause / next / Spotify search-and-play (already) | safe |
| **Typing & UI** | `press_button(name)` and `type_text` in the app in front, through UI Automation | change; **risky** if it sends, submits, buys or posts |
| **Bolt itself** | timer, stopwatch, notes, clipboard, shelf, screenshot (already) | safe |

Never, even if asked: typing passwords or card numbers, payments, changing security settings, installing software,
permanent deletes. Bolt says what it can't do instead.

## 3. The planner (smart path)

1. **Context** sent with the request (all local): app and window in front, open windows, the folder open in Explorer,
   recent files, date and time, saved aliases ("my project folder" = `C:\Users\…\project 2`).
2. **Plan one step at a time**: the AI picks a tool and arguments → the shell runs it → the result (e.g. 3 files found)
   goes back → the AI picks the next step or answers. At most 8 steps; "stop" or Esc cancels at any time.
3. **Ambiguity is asked, not guessed**: "I found 3 resumes — the Word one from Tuesday?" (spoken + on the island).
4. **Verify-and-retry**: every tool reports whether it really worked (window appeared, file opened, volume changed).
   One retry, then Bolt says exactly what failed.

**Decided 2026-12-08: M2 uses Groq**, with each user's own key. Facts are from Groq's docs, read 2026-12-08.

- **Connection:** OpenAI-compatible API at `https://api.groq.com/openai/v1`.
- **Model:** `openai/gpt-oss-120b` (production).
  - It supports tool calling and Groq's built-in `browser_search` web search, so one key covers the PC tools *and*
    web answers. There's no separate search key.
  - It makes one tool call at a time (no parallel calls), which suits the step-by-step planner.
  - `openai/gpt-oss-20b` is the faster, smaller fallback with the same features.
- **Free limits are unconfirmed:**
  - The docs' rate-limit table is labelled "Developer plan" (gpt-oss-120b: 30 requests/min, 1,000/day, 8K
    tokens/min, 200K/day), and the models page shows different numbers.
  - The free-plan limits weren't readable. Check them on the account's limits page
    (`console.groq.com/settings/limits`) before release.
  - Bolt must handle "limit reached" (HTTP 429) by falling back as below.
- **Local model:** dropped 2026-12-08. Bolt must stay lightweight on low-end laptops, and everyone has internet
  (see `docs/shipping-plan.md` section 2).

**The brain is a plug-in.** The planner talks to one OpenAI-style chat endpoint with tool calling, which Ollama
(local and cloud), Groq, OpenRouter and most other providers accept. Switching models is a Settings choice, not a
rewrite. Options:

- **Local:** not used (dropped 2026-12-08; it was Ollama or llama.cpp with Qwen3-4B/8B on the GPU).
- **Cloud (the brain):** needs internet and an account or key. Each user connects **their own** key; Bolt never
  ships one (see `docs/shipping-plan.md`).
  - **Ollama Cloud:** big open models through the same Ollama app. Sources from late 2026 say there's no free usage
    left (plans from $20/month); not confirmed on Ollama's own page.
  - **Groq:** fast; reported free plan of about 1,000 requests a day on gpt-oss-120b.
  - **OpenRouter `:free` models:** reported 50 requests a day, or 1,000 after $10 of credit.
  - These limits change often and must be checked on each provider's page before relying on them.
- **Fallback order:** cloud → the fast path, so the quick commands keep working when a quota runs out or the
  internet drops, and Bolt says the AI part needs the internet.
- **Privacy with cloud:**
  - Only the request text and the context the planner needs (window titles, file names it found) are sent. Never
    files' contents or audio. Screenshots only from M5 vision: one app window (never the whole screen), only after
    Bolt asks and the user says yes, every time, and never for password, banking or payment windows (decided 2026-12-08).
  - Settings shows which provider is on.
  - Requests that mention passwords or banking stay local.

Speeds are not claimed here; they get measured on this laptop before choosing.

## 4. Safety gate and log

- Three levels: **safe** runs straight away · **change** runs and shows on the island (undo where possible: move,
  rename, close tab) · **risky** waits for a spoken "yes" or a click, with a clear sentence of what will happen.
- The level belongs to the tool *and* its arguments (opening a file is safe; deleting it is risky), and is decided in
  the shell, so the AI can never skip it.
- Audit log: `%LOCALAPPDATA%\Bolt\actions.jsonl` — time, request, each tool, arguments, result. Viewable in Settings,
  deletable, kept 30 days.

## 5. Memory (later)

SQLite in `%LOCALAPPDATA%\Bolt`, encrypted with Windows DPAPI: aliases ("work folder"), favourite sites, how you
usually say things. Viewable and deletable in Settings.

## 6. Build order (each milestone is tested and approved before the next)

| # | Milestone | Done when |
|---|---|---|
| **M1** | **Tool layer + files, folders and windows on the fast path** (no AI yet): tool registry, safety levels, audit log, Windows Search file search, open/reveal files and folders, known folders, recent files, switch/minimize/snap windows | "open Downloads", "open my resume", "search for invoice PDF", "show recent files", "switch to Chrome", "minimize everything" work by voice |
| M2 | **AI planner on Groq** (`openai/gpt-oss-120b`, the user's own key in Settings, stored with DPAPI): tool calling over the pipe, step-by-step plans, asking when unclear, web answers through `browser_search`, fallback to the quick commands when offline or out of quota | the brief's multi-step examples work; the fast path is still instant |
| ~~M2b~~ | ~~Local AI fallback~~ — **dropped 2026-12-08**: Bolt stays lightweight and everyone has internet | — |
| M3 | **Changes and risky actions**: rename / move / copy / Recycle Bin, close apps, lock / sleep / shut down, with spoken confirmation and undo | risky commands always ask; nothing deletes permanently |
| M4 | **System and UI control**: brightness, Wi-Fi, Bluetooth, Settings pages; press buttons and type text in apps (UI Automation) | "turn on Bluetooth", "open display settings", "type hello in Notepad" work |
| M5 | Vision fallback (read the screen when UI Automation can't), memory and aliases | "remember my city", "when I say work mode…", "look at my screen" work (built 2026-12-09) |
