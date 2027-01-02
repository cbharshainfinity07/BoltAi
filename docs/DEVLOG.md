# Bolt: development log

> Working notes from building Bolt, oldest first: what was built, what was measured, what broke and what is still untested. Start with the [README](../README.md).

> This app was called **Mira** until 2026-12-08; see *Renamed to Bolt* at the end.

The Windows notch / Dynamic Island overlay, without system integration or AI.

## Run

```powershell
dotnet run --project src\Bolt.Shell -- --dev
```

`--dev` opens the developer preview, and `--settings` opens Settings. Bolt lives in the tray: left-click opens Settings, right-click opens the menu. Right-clicking the island opens the same menu.

## What's in it

- **Overlay window** (`Island/IslandWindow.cs`):
  - A borderless, always-on-top Win32 window that never takes focus, with no redirection bitmap.
  - A window region makes only the island's shape clickable; the rest is click-through.
  - Uses per-monitor DPI v2 and is placed at the top centre of the primary monitor.
  - Hides for full-screen apps: an AppBar notice from Windows, checked against the foreground window.
- **Renderer** (`Island/IslandRenderer.cs`):
  - Runs on its own thread: Direct3D 11, a DXGI composition swap chain, DirectComposition and Direct2D.
  - Sleeps on an event when nothing moves; while animating it is paced by the swap chain's frame-latency waitable object.
- **Shape** (`Island/ShapeBuilder.cs`): squircle corners, plus the concave shoulders of MacBook mode.
- **Motion** (`Core/Spring.cs`):
  - The same spring model as the design draft, with Apple, OnePlus and Xiaomi presets.
  - Velocity stretch and a press scale.
  - Follows the Windows "Animation effects" setting.
- **Sizes** (`Core/IslandSpec.cs`): the Apple-based proportions locked on 6 Dec 2026.
- **Settings** (`UI/SettingsWindow.xaml`): a WPF Fluent dark window, saving to `%LOCALAPPDATA%\Bolt\settings.json`.
- **Developer preview** (`UI/DevPanelWindow.xaml`):
  - Every state, both placements and the motion lab.
  - Measured frame intervals.
- **Logs**: `%LOCALAPPDATA%\Bolt\logs`.

Only **Idle** and **Clock** (click the island) show real data. Every other state is a mock layout and is labelled **PREVIEW** on the island.

## Phase 1 — Bolt Sense (`Sense/`)

All the event sources below are driven by Windows notifications, with no polling. Each can be switched off in Settings, which stops that listener.

| Event | Windows source | Known limits |
|---|---|---|
| Charger in/out, full, low (20%, 10%), energy saver | `PowerManager` change events (time estimates from the battery report); energy saver from the effective power mode notification | "Time to full" only appears once Windows reports a charge rate |
| Volume and mute | Core Audio `IAudioEndpointVolumeCallback`; follows changes of default device | Windows still shows its own volume pop-up; there is no supported way to hide it |
| Built-in screen brightness | WMI `WmiMonitorBrightnessEvent` | External monitors (DDC/CI) have no change events, so they're not covered |
| Night light | WNF state-change subscription (read-only) triggers a re-read of the CloudStore registry blob | On build 26300 Windows writes the blob without registry change notifications, so three WNF state names found by diffing during toggles are the trigger. WNF and the blob format (`10 00` after the second `43 42 01 00` header = on) are undocumented and may change in a future Windows build |
| Wi-Fi, Ethernet, offline | `NetworkStatusChanged`, coalesced over 350 ms | The Wi-Fi name may be blank if Windows location access is off |
| VPN | Network address-change event plus an adapter check | Detected by adapter type or name |
| Airplane mode | Registry change notification (`SystemRadioState`) | — |
| Bluetooth connect/disconnect | `DeviceWatcher` on paired devices (classic and LE) | One battery value, when the device reports it; no separate left/right/case |
| USB and other drives | `WM_DEVICECHANGE` volume arrival/removal | Drives only |

Display rules:
- One card is shown at a time.
- A repeat of the same event updates the card in place and restarts its hide timer.
- Hovering pauses auto-hide.
- Clicking dismisses the card.

The developer preview lists each event with its measured time from Windows' notification to the first presented frame.

## Phase 2 — Bolt Media (`Sense/MediaSense.cs`, `Island/`)

A universal now-playing player for any app that publishes to Windows media controls (GSMTC): Spotify, browsers, VLC, Media Player and others. It's event-driven: Bolt reacts to sessions added or removed, the current session changing, and track, playback and timeline changes. Titles and artwork are only drawn on the island and never leave the PC. It can be switched off in Settings ("Now playing").

| Part | How it works | Known limits |
|---|---|---|
| Compact player | Artwork on the left, a 5-bar waveform in the artwork's colours on the right | The waveform follows the real peak level of the default output device (all apps mixed), not just the playing app |
| Expanded player (click) | Artwork, title, artist and a waveform in the artwork's colours; a progress row (elapsed · bar in the artwork's colour · remaining); back / play-pause / forward; a list icon to switch apps and an output-device icon | Buttons are dimmed when the app says it doesn't support them |
| Artwork from browsers | Chrome first sends its own logo as the thumbnail and the real one once it has downloaded, under the same title. So the thumbnail is re-read on every update and again 1.5 s and 4 s into each item, and replaced whenever the image changes. 16:9 video thumbnails are cropped to a square | — |
| VLC 3 | VLC 3 for desktop doesn't publish to Windows media controls. Bolt follows it separately: the item name comes from VLC's window title (WinEvent hook), playing/paused from VLC's audio stream (Core Audio session events), and the buttons are sent as media-key commands | No artwork and no position (VLC 3 doesn't expose them this way), so it shows a music tile and no progress. VLC 4 publishes to Windows media controls and would get the full player |
| Liquid background | Three soft blobs in the artwork's colours drift with the music level, dimmed so the text stays readable | Plain black when the app gives no artwork |
| Seeking | Click the progress bar | Only when the app allows position changes; live streams have no bar |
| Switching sessions | Bolt follows whichever app most recently started playing. With more than one app open, the list icon lights up; click it to switch | — |
| Output picker | The output icon (laptop, headphones or speaker) morphs the player into an **Output** list. It shows every active output with a ✓ on the current one. Tap a device to make it the default; ‹ goes back; "Sound settings" opens Windows' page | Lists active outputs only, so Bluetooth headphones appear once connected. Up to 4 rows, to stay within the 160 pt height. Switching uses `IPolicyConfig`, which is undocumented: it's the interface Windows' Sound settings and tools like EarTrumpet use, and it may change in a future Windows build |
| Volume | A 🔈 ━━━── 🔊 slider under the controls sets the default output's volume. Click or drag it, or scroll the mouse wheel over the open player (2% a notch). The small speaker mutes and unmutes. The volume keys move the slider while the player is open, instead of showing the volume card | Bolt tags its own changes with an event context, so they don't pop the volume card. Windows' own volume flyout still shows for key presses; there's no supported way to hide it |
| Waveform | 6 bars that follow the song like Apple's: the sound already going to the speakers is split into bands (bass, low-mid, low vocals, vocals, presence, highs). The beat and the vocals sit in the middle bars; quiet passages lower every bar and beats lift them; bars move on small springs. Bars are tinted with the artwork's most vivid colour | Listens with WASAPI loopback only while media is playing. Audio is analysed in memory and dropped: nothing is recorded or saved. If listening isn't available, the bars fall back to the overall level. `BOLT_NO_SPECTRUM=1` turns it off |
| Two players | When two players play at once (say YouTube in Chrome and Spotify), the island splits like Apple's two activities. The one started last sits in the main pill; the other's artwork sits in the round bubble beside it. Tap the bubble to swap them. When one pauses, the bubble goes and the one still playing keeps the island | Only media uses the bubble so far. A system pill (volume, Wi-Fi…) still borrows the bubble for the main player while it shows. The waveform follows everything you hear, so with two players it moves to both |
| Split island | While music plays, a small system pill (Wi-Fi, Night light…) takes the island and the artwork moves into the side bubble | Larger cards replace the player until they hide |

Resting behaviour:
- While something plays, the compact player is the island's resting state.
- After you pause, it stays for 30 s and then returns to idle.
- The expanded player collapses 1.2 s after the pointer leaves.

Measured on this PC, Spotify, 120 Hz display:
- Playing: 60 fps for the waveform (half the display rate when only it moves), 0.55 ms per frame on the render thread, Bolt 5.8% of one core (about 0.4% of the 16-thread CPU).
- Paused: no frames, 0.1% of one core.
- VLC 3.0.23 (test tone): detected within a second of opening the file. The island switched to VLC, and fell back to Spotify when VLC closed the item.
- Output picker: opened with one device (Speakers, Bluetooth was off), ✓ shown, back works.
- Volume slider (2026-12-06, Spotify on Speakers): drag 38 → 71 (Windows' Sound page matched), wheel 5 notches down → 61, speaker icon muted and unmuted, click set it back to 38. No volume card appeared for any of them.
- Waveform listening cost (2026-12-06, compact island, Spotify playing, 15 s each): 9.1% of one core without it, 9.2% with it. Nearly all of that is drawing, not listening.
- Two players (2026-12-06): Spotify + YouTube in the app's browser. Split shown with YouTube in the bubble; tapping the bubble swapped them; pausing Spotify removed the bubble.
- Not yet tested: YouTube artwork in Chrome after the fix, VLC's buttons, and switching to a second output device.

## Phase 3 — Liquid Motion (`Sense/AudioSpectrum.cs`, `Island/ContentPainter.cs`)

| Part | What it does | Notes |
|---|---|---|
| Per-app listening | The waveform and colours follow only the followed player's sound (Windows process loopback, including the app's child processes, e.g. a browser's audio service). Notification sounds and other apps don't move them | Needs Windows 10 2004 or later. If Windows refuses, or the app's process can't be found, it falls back to everything on the default output. The log says which: `Spectrum: listening to Spotify.exe only (process …)` |
| Frequency bands | 1024-point FFT about 60 times a second, 6 bands (bass, low-mid, low vocals, vocals, presence, highs), each scaled to its own recent loudness and to the song's overall loudness | Analysed in memory only; nothing is recorded or saved. Runs only while media is playing |
| Beat detection | Spectral flux of the kick/bass range (up to ~180 Hz) against its running average + 1.5 standard deviations; at most ~3.5 beats a second, ignored in quiet passages | The number of beats found is logged when listening stops |
| Liquid colours | Three soft blobs from the artwork's colours: one for the bass, one for the vocals, one for the highs. They drift faster when the song is loud, grow with their band, and swell on each beat (the bass blob most) | Drawn by Direct2D radial gradients, which run on the GPU. A custom HLSL shader wasn't needed at the measured cost (below) |
| Song changes | A new song's colours crossfade in over 0.8 s, and the waveform's tint eases to the new cover's colour | |
| Readable text | A dark veil sits over the colours. It's made dark enough that even the cover's brightest colour stays at or below the luminance white text needs for 4.5:1 contrast (WCAG AA) | Bright covers get a darker veil; dark covers keep more colour |

### Measured (2026-12-06, this PC, Spotify playing, expanded player)

- CPU 9.4–11.5% of one core, GPU 1.3–1.8% average (max 3.0%), over 8–10 s with Windows' GPU Engine counters. These runs were noisy: the player collapsed partway through one of them while the PC was in use.
- Per-app listening confirmed in the log: `listening to Spotify.exe only`.

### Not yet tested

- Beat count against a song with a known tempo.
- The crossfade between songs, watched live.
- Per-app listening with Chrome/YouTube, VLC and Media Player.

## Phase 4 — Bolt Notify (`Sense/NotifySense.cs`, `Package/`)

Windows only shares notifications with apps that have package identity, so Bolt now has a **development package** (`src/Bolt.Shell/Package/AppxManifest.xml`), registered from the build folder with Developer Mode:

```powershell
Add-AppxPackage -Register "src\Bolt.Shell\bin\Debug\net10.0-windows10.0.22621.0\AppxManifest.xml"
```

Start it from the package (Start menu "Bolt (dev)", or `explorer shell:AppsFolder\Bolt.Island.Dev_zd4jqbc51dyrg!Bolt`). Starting `Bolt.exe` directly still works, but without notifications. Rebuilding updates the registered folder in place; only manifest changes need `-Register` again. To remove it: `Get-AppxPackage Bolt.Island.Dev | Remove-AppxPackage`. File and registry virtualization are switched off in the manifest, so the packaged build uses the same `%LOCALAPPDATA%\Bolt` settings and logs.

| Part | What it does | Notes |
|---|---|---|
| Listener | `UserNotificationListener`, event-driven (`NotificationChanged`). Windows asks the user once whether Bolt may read notifications | Settings shows the status, including "turned off in Windows" when Windows' own notification switch is off (then apps send none) |
| Card | App icon (from Windows) · app name · "now" / title / body, 84 pt tall, 5 s | Apps without an icon get their initial on a grey tile |
| Grouping | Another notification from the same app within 6 s updates the card with "+1", "+2"… | |
| History | Click a card (or tray › Notifications) for the latest 4; "Clear" empties it | Last 50, in memory only: gone when Bolt closes |
| Do Not Disturb | Tray menu or Settings. Notifications still go to history but don't pop | |
| Per-app filters | Settings lists every app seen; untick to mute it. Muted apps are dropped entirely | |
| Sensitive previews | Default: one-time codes, passwords and bank alerts show "Preview hidden". Settings: always hide / always show | The hidden text isn't kept anywhere |

### Tested (2026-12-06)

- Package registered; Bolt runs with identity `Bolt.Island.Dev_0.4.0.0_x64__zd4jqbc51dyrg` and has access (`0 already in the notification centre`, `listening (event-driven)`).
- With Windows notifications on, test notifications from PowerShell: card on screen 38–105 ms after Windows delivered them (Bolt's own latency log).
- Grouping: a second notification within 6 s showed "+1" on the same card.
- Sensitive previews: "Your verification code is 482913" and a bank debit alert both showed "Preview hidden".
- History: clicking a card listed the latest three, newest first, with "Clear".
- Do Not Disturb: the notification was logged for history but didn't pop. A muted app's notification was dropped entirely.
- Apps without their own icon (PowerShell) show their initial.
- WhatsApp desktop: real messages show on the island (confirmed by the user, 2026-12-06).
- Note for testing with screen-capture tools: their overlay looks like a full-screen app, so "Hide while a full-screen app is open" hides the island during captures. Normal use isn't affected.

## Phase 5 — Utilities, batch 1: timer and stopwatch (`Core/Utilities.cs`, `Island/IslandWindow.Utilities.cs`)

Open them from the clock card (click the idle island → **Timer** / **Stopwatch** buttons) or the tray menu (**Timer › Set… / 1 min … 1 hour**, **Stopwatch**).

- **Timer setup:** big orange time, presets 1 / 5 / 10 / 25 min / 1 h, mouse wheel = ±1 min per notch, green **Start**. The last length is remembered (`TimerMinutes`).
- **Running timer:** compact pill = orange progress ring + time left. Click it for the card: ring, time, "+1 min", pause/resume, cancel (×).
- **Timer done:** "Timer done" card with a system sound; it stays until you click **Dismiss** (and comes back if a system event briefly replaces it).
- **Stopwatch:** compact = icon + time; the card shows tenths, **Lap** (shows the current lap time), start/pause, reset (×).
- **Beside music:** while media plays, a running timer/stopwatch sits in the second bubble; click the bubble to open it. It also takes the bubble beside compact system pills when no music is playing.
- **Time source:** the timer counts against the system clock, so sleep or a busy UI can't make it drift.
- **Cost while off:** one `DispatcherTimer`, running only while a timer or stopwatch is running. It ticks on each second boundary, or every 100 ms only while the stopwatch card is open and running. Nothing runs when both are idle. Switching a utility off in **Settings → Utilities** stops it, hides its button and its tray item.

**Tested on the island (2026-12-06):**
- clock-card buttons; setup with presets and the wheel; a 1-minute timer; the done card and Dismiss
- pause/resume, +1 min, and the compact ring pill
- stopwatch start, lap, compact pill and reset

**Tested by the user:** the timer in the bubble beside a Spotify song.

**Not tested yet:** a timer across sleep/resume.

## Phase 5 — Utilities, batch 2: clipboard history and quick notes (`Sense/ClipboardWatch.cs`, `Core/Notes.cs`, `UI/NoteEditor.cs`)

With three or more utilities on, the clock card's buttons become icon-only: timer, stopwatch, notes, clipboard.

**Clipboard history** (off by default, like Windows' own; turn it on in **Settings → Utilities**)
- **Event-driven:** Windows sends `WM_CLIPBOARDUPDATE` to the island window. The listener exists only while the setting is on; switching it off removes the listener and empties the list.
- **Text only:** the last 25 items, kept in memory and gone when Bolt closes. Copied text is never written to the log.
- **Skipped copies:** anything an app marks as private (`ExcludeClipboardContentFromMonitorProcessing`, `Clipboard Viewer Ignore`, `CanIncludeInClipboardHistory = 0`), which is what password managers do.
- **Masked previews:** text that looks like a code or a bank message shows as "Hidden" (same rules as notification previews), but it can still be copied back.
- **Card:** the newest item is on top and copying something again moves it up. Click a row to put it back on the clipboard (shows "Copied"), use the mouse wheel to scroll, and **Clear** empties the list.

**Quick notes** (on by default)
- **Storage:** saved to `%LOCALAPPDATA%\Bolt\notes.json`, newest first, up to 100, on this PC only.
- **Typing:** the island never takes the keyboard, so **New note** opens a small black card under it. Enter saves, Shift+Enter adds a line, Esc cancels, and clicking away saves.
- **Editing:** click a note to edit it or **Delete** it.
- **Tray:** Notes › New note… / Show notes, and Clipboard history.

**Tested on the island (2026-12-06):**
- **Clipboard:**
  - four copies (normal, two-line, an OTP text, a private-marked one) → 3 rows; the OTP was masked, the private one was skipped, and the re-copied item moved to the top
  - clicking a row restored the full two-line text
  - unticking the setting logged "Clipboard history: off, list cleared", and the clock card dropped to 3 buttons
- **Notes:** created a two-line note (`notes.json` checked); edit loaded it; Delete emptied the file; Esc saved nothing.

**Note:** while any clipboard listener runs (Bolt's or Windows' own), another app writing to the clipboard may briefly find it busy. In testing, PowerShell's `Set-Clipboard` failed twice without retrying; with a 100 ms retry it always worked.

## Phase 5 — Utilities, batch 3: system monitor and app launcher (`Sense/SystemMonitor.cs`, `Sense/AppCatalog.cs`)

**System monitor** (clock card → gauge button, or tray → System monitor)
- **Tiles:** CPU, memory (used / total), network (down and up, all active adapters) and free space on the system drive. Bars turn amber at 75% and red at 90%.
- **Sampling:** usage can only be measured by comparing two readings, so this is the one utility that samples. It does so once a second, **only while the card is open**; the timer stops when the card closes (both are logged).
- **Sources:** `GetSystemTimes` for CPU, `GlobalMemoryStatusEx` for memory, adapter byte counters for network, `DriveInfo` for the drive. There is no GPU tile yet.

**App launcher** (clock card → grid button, or tray → Apps)
- **Pinning:** pin up to 6 apps in **Settings → Utilities → Launcher apps**. The list is every app in the Start menu's "All apps", Store and desktop apps alike. Type a name and press Enter, or pick it from the list.
- **Icons:** they come from Windows (`IShellItemImageFactory`), are loaded once per app, and are then cached.
- **Launching:** works the way Start does (`explorer shell:AppsFolder\<id>`), and the island folds away. **Edit** on the card opens Settings.

With all six utilities on, the clock card shows six icon buttons.

**Tested on the island (2026-12-06):**
- **Monitor:** readings matched Windows (memory 11.4 vs 11.5 GB used, C: 288 GB free on both). The log showed "open" and then "closed, sampling stopped" when the pointer left.
- **Launcher:**
  - pinned Notepad, Calculator, Paint and VS Code from Settings
  - the card showed their real icons
  - clicking Calculator launched it (logged "Apps: launched Calculator")
- **Bug found and fixed:** typing in the app box used to auto-pin the first match as you typed. It now pins only on Enter or when you pick from the list.

**Not tested yet:** the "Add an app…" hint now clears when the box gets focus (built, not yet clicked through).

## Phase 5 — Utilities, batch 4: downloads, screenshots, file shelf, calendar (`Sense/FileSense.cs`, `Sense/CalendarSense.cs`, `Island/IslandWindow.Files.cs`)

**Downloads** (Settings → Utilities → Finished downloads)
- **Watching:** a `FileSystemWatcher` on the Downloads folder, whose location is asked from Windows rather than assumed.
- **Finished:** browsers download into a temporary file (`.crdownload`, `.part`, `.tmp`…) and rename it when done. That rename triggers a **Downloaded** card with the file's real icon or thumbnail. Click the card to open the file; **Show** opens Explorer with the file selected.
- **In progress:** Windows reports a growing file's size lazily, so while a temporary download exists its size is read once a second. A compact pill shows how much has arrived; browsers don't tell Windows the total. The timer stops when no download is in progress.

**Screenshots** (New screenshots)
- New files in Pictures' Screenshots folder (Win+PrtScn, and Snipping Tool when it auto-saves) show a **Screenshot saved** card with a real thumbnail. Click it to open, or use Show.
- Tray: **Take a screenshot** (`ms-screenclip:`).

**File shelf** (File shelf)
- **Drop:** drag files onto the island → "Drop to keep it on the shelf" → the shelf card shows them with icons or thumbnails.
- **Links only:** Bolt keeps links in memory; nothing is copied or moved (the drop always answers "copy", so the source never deletes).
- **Using it:** while the shelf has files and nothing else is going on, the island rests as a small tray pill with the count. Click a file to open it, drag it out to copy it somewhere, or **Clear**.
- **Cost while off:** the island is registered as an OLE drop target only while the shelf is on.

**Calendar reminders** (Calendar reminders)
- **Source:** events from the Windows calendar (accounts added to Windows / the Calendar app). The new Outlook keeps its own calendar that Windows can't read.
- **When:** at each event's own reminder time, or 10 minutes before if it has none. The card shows title, time, "in N min" and location.
- **Not polled:** one timer is set for the next reminder. The list is re-read when Windows reports a calendar change, and at least every 6 hours.
- **Permissions:** needs the packaged build and calendar permission. The manifest gained the `appointments` capability, so the package version went to **0.5.0.0** (`-Register` again after pulling this).
- **Dev check:** create `%LOCALAPPDATA%\Bolt\calendar-test.flag` before starting Bolt. Bolt makes its own "Bolt test" calendar with one event (it never writes to your calendars) and deletes it 4 minutes later. `calendar-cleanup.flag` removes any left over.

**Tested on the island (2026-12-06):**
- **Download:** a `.crdownload` that grew to 10 MB showed the pill counting up (6.0 MB at the moment checked), then the rename showed **Downloaded · mira-test-video.mp4** with its icon. A test `.pdf` showed the PDF icon.
- **Screenshot:** real Win+PrtScn → **Screenshot saved · Screenshot (100).png** with a thumbnail of the screen.
- **Calendar:**
  - Bolt's own test calendar: the reminder was due 22:05:00 and was shown at 22:05:00.009; the next check was set 6 hours ahead.
  - A reminder whose time had already passed was shown at once (catch-up).
  - The test calendars and test files were deleted afterwards.
- **Shelf:** startup logs "Shelf: drop target on", and the island window has its drop-target property.
- **Shelf, by the user:** a real drag from Explorer landed on the shelf (log: "drag entered … 1 file(s)", then "1 item(s) dropped").

**Not tested yet:**
- **Shelf drag-out:** dragging a file from the shelf into another app. (Dropping onto the island is confirmed. My own test tools couldn't drag into other processes, so the user tested it by hand.)
- The tray's **Take a screenshot**, and **Show** on a card.

Phase 5's roadmap list is now complete: timers, stopwatch, calendar reminders, quick notes, clipboard history, file drop, downloads, screenshots, system monitor, app launcher.

## Phase 6 — Bolt Voice (`agent/`, `Sense/VoiceAgent.cs`, `Core/VoiceCommands.cs`, `Island/IslandWindow.Voice.cs`)

Everything runs on this PC. No audio or text leaves it, and no AI service is involved. Voice commands go to a plain local parser.

**Setup (once)**
- The voice agent is a Python child process in `agent/` with its own venv (`agent\.venv`).
- `agent\.venv\Scripts\python.exe agent\setup_models.py` downloads:
  - the Whisper **small.en** speech model (about 485 MB);
  - openWakeWord's feature models;
  - the MiniLM sentence model for matching commands by meaning.
- **Spoken replies** use the text-to-speech voices built into Windows, so there is nothing to download. Pick one in Settings → Voice → **Reply voice**. (Until 2026-12-08 replies used Piper, which is GPL-3.0; it was dropped so Bolt can be released open source and sold under a licence later.)
- After setup, the agent runs offline (`HF_HUB_OFFLINE=1`).
- **"Hey Bolt" wake word:** a model you train yourself with openWakeWord's Google Colab notebook (phrase "hey bolt"). Save the `.onnx` file as `agent/models/hey_bolt.onnx`. With the file present and Settings → Voice → **Listen for "Hey Bolt"** on, the agent listens for it. Without the file, use the shortcut.

**How it runs**
- **Starting the agent:** Bolt starts the agent the first time you talk to it, and they exchange JSON lines over stdin/stdout. There are no ports or pipes.
- **Idle:** with no wake word, the agent quits after 10 minutes idle.
- **Logs:** the agent's own log is `logs\voice-agent.log`.
- **Shortcut:**
  - Settings → Voice offers Ctrl+Alt+Space, Ctrl+Alt+M, Ctrl+Shift+Space and Alt+Shift+M.
  - If the chosen one is owned by another app, Bolt tries Ctrl+Alt+M, then Alt+Shift+M.
  - **On this PC, Ctrl+Alt+Space and Ctrl+Alt+M are taken (error 1409), so the shortcut is Alt+Shift+M.**
  - The tray's **Talk to Bolt** item shows the shortcut that is actually registered.
- **Listening:**
  - Bolt waits up to 6 s for speech.
  - It stops after 0.6 s of quiet, or 12 s at most.
  - Whisper runs with voice-activity filtering, so room noise gives an empty result instead of invented words.
- **States on the island:** Wake, Listening (orb and live voice bars), Understanding, Thinking, Executing, Speaking, Confirm (amber, with Allow/Cancel), Done, Failed and Cancelled.
- **Cancel:**
  - Say "cancel".
  - Press the shortcut again.
  - Press Esc twice within 0.8 s. The keyboard hook exists only during a session and only watches keys; it never swallows them.
  - Click the island.
  - The log records which of these was used.
- **Commands:**
  - Timer, stop timer, stopwatch.
  - Play, pause, next, previous.
  - Volume up, down or set to N %; mute and unmute.
  - Open *app*, from the Start-menu list. Close *app* always asks first (Confirm card), and closes the app politely with `CloseMainWindow`.
  - Screenshot, time, date, "note …", and show clipboard, notes, monitor, apps or shelf.
  - Do not disturb on and off.
- **Unknown requests:** Bolt says it didn't understand (Failed card). Clicking the card tries again.
- **Dev check:** put a sentence in `%LOCALAPPDATA%\Bolt\voice-test.txt`. The next session uses it instead of the mic and logs a "DEV TEST" warning.

**Measured on this PC (CPU only, 2026-12-06)**
- **Speech to text:** about 1.4–1.7 s per short command. The real mic test "Volume up" took 1472 ms for 4.2 s of audio.
- **Agent start:** Whisper loads in 1.1–3.5 s. The first session after start took 7.9 s from shortcut to done, including about 1.8 s of agent start-up and the time spent speaking.
- **Spoken replies (Piper, replaced 2026-12-08):** Piper's first sentence took about 4.6 s, so it was warmed up at agent start; after that about 0.04–0.07 s per sentence. Windows voices: see Phase 7.
- **Noise or silence:** an empty result in 0.01–0.06 s. Before voice-activity filtering, room noise once produced 21 s of "Bye. Bye. Bye.".
- **Memory:** the agent uses about **1.6 GB** while running. That is why it quits when idle, unless the wake word is on.

**Tested (2026-12-06)**
- **Dev transcript, on the island:**
  - "Set a timer for 2 minutes" → Listening → Understanding → "Timer set · 2 minutes" → timer pill.
  - "What time is it?" → Speaking card → Done.
  - "Close Calculator." → amber Confirm → Allow closed Calculator.
- **Real microphone:** the user's spoken "Volume up" set the volume to 30%.
- **Parser:** all test phrases pass (scratch test project against `Bolt.dll`).

**Not tested yet**
- **Wake word:** `hey_mira.onnx` retrained in Colab (2026-12-07; 10,000 examples, 20,000 steps, plus 500 AudioSet background clips; the first 1,000-example model is kept as `hey_mira_v1.onnx`). Trigger **0.2** (`--threshold` overrides).
  - Synthetic check, Piper voice: "Hey Mira", "Hey Meera", "Hey Mera" 0.90–0.91 at any speaking speed; look-alikes ("Hey there", "Mirror", "Maria", "Hey Siri", noise) 0.07 or lower.
  - Real voice, said clearly: woke at 0.32–0.78 (6 wakes, 1 near miss at 0.27).
  - Real voice, said fast and run together ("Hemera"): 13 recorded takes scored 0.00–0.23, mostly 0.00. The model is trained only on synthetic voices; it recognises a clear "Hey Mira" but not every natural way of saying it.
  - Tried and dropped: automatic gain (the model barely reacts to volume: quiet clips already scored 0.85+), and a personal voice check (openWakeWord custom verifier; it needs the wake model to react first). `record_voice.py` and `train_verifier.py` remain in `agent/` for a later attempt.
  - Still to measure: false triggers over a day of use (the Phase 6 exit criterion).
- **Esc twice:** a cancel was logged during the interrupted test, but its source wasn't recorded. The log now names the source.
- **The Failed card from a real unknown request.**
- **Whether spoken replies are audible:** I can't hear the speakers.
- **GPU speech to text:** this would need about 1 GB of CUDA libraries, so it hasn't been tried. It is not downloaded without asking.

## Phase 7 — Bolt Agent, layer 1: offline commands by meaning (`agent/command_match.py`, `Sense/Browser.cs`)

Works with no AI and no internet. Three parts:

- **More commands** (`Core/VoiceCommands.cs`):
  - Browser tabs: close, new, reopen, next, previous, reload.
  - Known websites: YouTube, Gmail, Google, Maps, GitHub, and others.
  - YouTube pages: You, Subscriptions, History, Watch later, Liked.
  - Searches on YouTube and Google.
  - Spotify: "play X on Spotify" plays X in the Spotify app with no login or API key (`Sense/SpotifyPlay.cs`):
    1. It opens Spotify's search for X.
    2. Through Windows UI Automation (the screen-reader interface; no mouse or keys) it presses Play on the top result in the page's results grid. Your Library sidebar and the player bar are never pressed.
    3. It checks that Windows' media info shows Spotify playing something new within 5 s. If nothing plays, it tries once more, then says it failed.
    - Without the Spotify app, the web player's search opens instead.
  - "open X" opens an installed app called X first; a website of that name is the fallback.
- **Chains**: "open Chrome and go to my YouTube profile", "pause the music and close the tab".
  - A sentence is split on and / then only if every part is understood on its own, so "search rock and roll on YouTube" stays one search.
  - A part with no app takes the one opened just before it ("open Spotify and play a Justin Bieber song").
  - A site already opened earlier in the chain is not opened twice.
- **Meaning matcher**: when the patterns don't know a sentence, the agent compares it with about 200 example phrases using all-MiniLM-L6-v2 (ONNX, CPU, about 90 MB, downloaded by `setup_models.py`). It matches only when all of these hold:
  - the score is at least 0.62;
  - it beats the best different command by 0.04;
  - for opposites (up/down, play/pause, mute/unmute, on/off), a keyword settles which one;
  - the command's object word is there ("close the window" is not "close tab");
  - every word belongs to Bolt's command vocabulary ("refresh my memory", "turn up the heat" and "mute Rahul in the group" are passed on).

  Anything not matched is said back honestly ("I can't do that yet"). In layer 2 it will go to the chosen AI instead.

Browser keys are sent only to a browser window (Chrome, Edge, Firefox, Brave, Opera, Vivaldi, Arc), and only after Windows confirms that window is in front, so Ctrl+W can never reach another app. Pages open as a new tab in the browser you are using, or in the default browser if none is open.

### Measured (2026-12-07, this PC)

Matcher, three sets of sentences that are not in its phrase list:

| Set | Right | Wrong | Missed | False matches |
|---|---|---|---|---|
| `tests/test_match.py` (tuning set) | 30/38 | 0 | 8 | 0/22 |
| `tests/heldout_match.py` (checked after tuning; "refresh my memory" found here and fixed) | 22/28 | 0 | 6 | 0/18 |
| `tests/fresh_match.py` (written after all tuning, nothing changed after it) | **24/28** | **0** | 4 | **0/18** |

- Speed: 2.9–3.6 ms per sentence, 0.25 s to load.
- The cutoff was chosen for no wrong actions. The looser 0.55 / 0.00 setting got more right on the tuning set, but on the held-out set it made 1 wrong match and 7 false ones.

The parser was checked offline on the three examples from the brief and about 30 more sentences.

Spotify play, called directly from code (not by voice), with Spotify 1.2 already open:
- "justin bieber" pressed Play on the artist in 591 ms and Beauty And A Beat started.
- "peaches justin bieber", said while another song was playing, switched to Peaches in 599 ms.
- The first version read the wrong grid (Your Library) and the wrong page name while music played. Both were found in these runs and fixed.

First voice test (2026-12-07, Spotify had been closed to the tray):
- Tries 1 and 2 failed. Hidden, Spotify ignores the search link and draws nothing, and the hidden window was not even found.
- Try 3 worked: Spotify was freshly started, Play was pressed after 4.5 s, *Beauty And A Beat* played, and the command took 11.3 s in all.
- The fix:
  - find Spotify's window even when hidden, and show it before sending the search;
  - send the link again once if the page isn't there after 5 s;
  - always allow up to 20 s;
  - match the search page's words exactly, so older results are never used.
- Re-test from code with the window hidden: *Baby* played in 1.4 s.

Second voice test (2026-12-07, Spotify fully closed):
- Try 1 was misheard by speech to text as "Play adjusting vapors on one Spotify." and failed.
- Try 2 was heard right. Bolt started Spotify, sent the link again after 5 s, and pressed Play after 6.2 s. *STAY (with Justin Bieber)* played, 13.9 s after the words were heard.
- Fixes after it:
  - Bolt now waits for the song's name before saying what is playing (it showed an empty "Playing").
  - Possessives are dropped from the search ("bieber's").
  - "on my / the / one Spotify" is accepted.
  - The artists Bolt has seen playing on this PC (newest 12, kept in memory only) are given to speech to text as names to expect.
- Not measured yet: whether those artist hints fix mishearings like the one in try 1.

### Spoken replies: Windows voices (2026-12-08)

Bolt is meant to be open source and possibly sold under a licence later, so Piper (`piper-tts`, GPL-3.0) was dropped.

- Bolt makes each reply with the text-to-speech voices built into Windows (`Sense/Speech.cs`, `Windows.Media.SpeechSynthesis`). It sends the WAV to the agent, which plays it as before, so the speaking bars and "Hey Bolt" to cut a reply off still work.
- Default voice: **Zira** (US English). PCs without Zira use Windows' own default. On this PC Windows' default is Heera, which is why Zira is set explicitly.
- Settings → Voice → **Reply voice** lists every installed voice, with **Play sample**.
- Nothing to download, and the 63 MB Piper voice is no longer needed by setup.
- Piper is fully removed (2026-12-08): the `piper-tts` package is uninstalled from `agent\.venv` and `agent/models/piper` is deleted. The "Hey Mira" check trainer (`train_verifier.py`) now speaks its look-alike phrases ("Hey Maria", "Hey Siri"…) with every Windows voice instead: 24 clips in 1.2 s on this PC.
- If a PC has no Windows voice at all, Bolt skips speaking and still shows the reply. Play sample then explains how to add a voice. If Zira is missing, Bolt uses any English voice before Windows' default.
- Measured on this PC: making a reply takes 31–46 ms (74 ms for the first one). The agent played a 6 s reply with 81 loudness updates and then reported it finished.
- Not yet tested: a real reply inside a voice session, and the Settings picker and sample button on screen.

### Spoken replies: natural voice, Kokoro (2026-12-08)

The user asked for a natural, Siri-like voice and picked **Heart** from six Kokoro samples (Bella was second).

- `agent/natural_voice.py` runs Kokoro-82M v1.0 (int8 ONNX, 89 MB, Apache-2.0) inside the voice agent, all on this PC. The default reply voice is now **Heart**. Settings → Reply voice lists 6 natural voices (Heart, Bella, Nicole, Sky, Michael, Emma) and the Windows voices.
- **No GPL:** misaki (Apache-2.0) turns text into sounds, using spaCy's small English model (MIT). misaki usually asks espeak-ng (GPL) about unknown words. Bolt instead uses g2p_en's small neural network (Apache-2.0, weights only, run by Bolt's own numpy code).
  - Without it, misaki skipped Bieber, Spotify, Weeknd, Giveon, Kesariya and Arijit.
  - With it, all are spoken, e.g. Bieber "bˈibəɹ", Spotify "spˈɑtəfˌI".
- **Fallback:** if Kokoro isn't installed or fails, the agent says so before any sound and Bolt speaks with Zira instead.
- **Measured on this PC:**
  - Load time: about 2.0–2.5 s, in the background after the agent is ready.
  - Delay before a reply starts: about 0.3 s for "Volume up.", about 0.5 s for a two-sentence reply. Each sentence is made while the one before plays.
  - Synthesis on its own: about 1.2–1.4 s per 5.5–6 s two-sentence reply.
  - Memory: Kokoro, spaCy and misaki together use about 430 MB working set (about 950 MB private) in a separate process. The running agent now shows about 880 MB working set and 3.7 GB private. Turning off ONNX Runtime's memory pool saved about 100 MB but made speech slower, so it stays on.
- Licences of all parts: `THIRD_PARTY_NOTICES.md`. The agent's packages are now listed in `agent/requirements.txt`.
- **Voice-tested (2026-12-08):** "Play Justin Bieber's song on Spotify" played Beauty And A Beat (Play pressed 4.5 s after hearing; done 12.5 s from start). "Set a timer for 1 minute" was done 7.1 s from start. Both replies were spoken in Heart with no fallback to Zira, and the user approved how Heart sounds.
- Not yet tested: the Settings sample for a natural voice, and the fallback to Zira in the real app.

### Not yet tested

- By voice in the real browser:
  - closing a tab;
  - the Chrome-then-YouTube chain, including whether Chrome comes to the front;
  - the Spotify chain;
  - Spotify play by voice after the tray fix;
  - Spotify in a language other than English (the "Play" button name is English).


## Renamed to Bolt (2026-12-08)

"Mira" in an Indian accent ("Meera", with a tapped r) woke poorly, so the app is now **Bolt** and the wake phrase is **"Hey Bolt"** (plain "Bolt" would wake on everyday words).

- Everything moved: `src\Bolt.Shell` (`Bolt.sln`), `Bolt.exe`, dev package `Bolt.Island.Dev` (`explorer shell:AppsFolder\Bolt.Island.Dev_rhjs5zatbhay8!Bolt`; register with `Add-AppxPackage -Register "src\Bolt.Shell\bin\Debug\net10.0-windows10.0.22621.0\AppxManifest.xml"`), data and logs in `%LOCALAPPDATA%\Bolt` (`bolt-YYYYMMDD.log`), agent `agent\bolt_agent.py`, wake model `agent\models\hey_bolt.onnx`.
- On its first start Bolt copies settings and notes from `%LOCALAPPDATA%\Mira` (checked: "copied 2 files from the old Mira folder"); the old folder is left as it is. The old `Mira.Island.Dev` package was removed. Notification access carried over without a new prompt (22 notifications read on first start).
- The heard-text cleanup strips "hey bolt" and the ways speech to text mishears it ("hey bold", "hey vault", "heybolt"). Sound-alikes are only stripped after a greeting, so a command can still start with "both" or "bold".
- The old "Hey Mira" models and results above are kept for reference (`hey_mira*.onnx`; the user's Mira takes are in `agent\voice\hey_mira_takes`).

### "Hey Bolt" wake word (trained on this PC)

- Clips: `agent\make_wake_clips.py ..\training\hey_bolt hey_bolt` (54 Kokoro voices; US, British and Indian ways of saying it, mostly fast) and `agent\make_wake_clips_windows.ps1` (Zira, David, Mark, Heera; Ravi only for testing). A second round, `hey_bolt_in`, adds 280 Indian English clips from `hf_alpha` and `hm_omega` (set `WAKE_VOICES`, `WAKE_SEED`, `WAKE_TAG`). Look-alikes: "Hey bold", "Hey boat", "Hey Bob", "Hey volt", "Bolt", "Usain Bolt is fast"…
- Training: `training\hey_bolt` (openWakeWord, 25,000 steps, 3 augmentation rounds with room echo, ESC-50 sounds and music; the background data is shared with `training\hey_mira\data`). About 15 minutes on this PC's CPU.
- Measured at trigger 0.2 on 9 voices it never trained on (555 clips) and on 240 look-alike clips:

| Model | Woke (unseen voices) | Indian voices (hf_beta, hm_psi, Windows Ravi) | False wakes on look-alikes | Your normal speech |
|---|---|---|---|---|
| **`hey_bolt.onnx`** (= v1) | 419/555 | 101/195 | 51/240 | 0/5 |
| `hey_bolt_v2.onnx` (with the Indian round) | 419/555 | 136/195 | 59/240 | 0/5 |

- **The user's own voice (2026-12-08, 36 takes with `record_voice.py`; 4 came out silent, so 32 count):** v1 woke on **18/32** (normal 9/12, quiet 2/6, quick 3/8, across the room 4/6); v2 on 14/32. Neither woke once in 60 s of the user's normal talk (which included "bold", "boat", "bowl", "volt") or 15 s of room noise. The synthetic Indian voices did not predict the real voice, so **v1 is the one in use**; v2 is kept.
- Almost all false wakes in the look-alike set are "Hey boat", "Hey bold" and "Hey Bob", which sound nearly the same as "Hey Bolt". Plain "Bolt", "Hey volt", "Hey Colt" and "Hey Paul" did not wake it.
- Live, right after: two "Hey Bolt, what's the time" both woke it (0.81, 0.91) and the full time was spoken (7.3 s and 8.0 s from the wake to the end of the reply).

## Phase 7 — PC control, M1: files, folders and windows by voice, no AI (`src/Bolt.Shell/Tools/`, `Core/VoiceCommands.Pc.cs`)

Plan: `docs/architecture-pc-control.md`. M1 adds the tool registry that the AI planner (M2, Groq) will call later, and wires the first tools to plain voice patterns, so all of this works offline.

- **Tool registry** (`Tools/Tool.cs`): every action is a named tool with a risk level (Safe / Change / Risky). Risky ones are refused until M3 adds the confirm step. Every call is written to `%LOCALAPPDATA%\Bolt\actions.jsonl` (kept 30 days, never leaves the PC).
- **Files and folders** (`Tools/FileTools.cs`, `Tools/FileIndex.cs`): uses the Windows Search index, skipping app data, venvs, build folders and system folders. When two files match equally, Bolt opens an Explorer search instead of guessing.
- **Windows** (`Tools/WindowTools.cs`): switch, minimize, maximize, restore, snap left/right, show desktop, bring windows back, list open windows.
- **Fallbacks**: "switch to X" opens X when it isn't running; "open X" looks for a file called X when there's no app or site called that.

| Say | Does |
|---|---|
| "open downloads", "open my documents", "open c drive", "open the edited folder" | opens the folder (known folders, drives, or any folder by name) |
| "open the edited folder in downloads", "open precision farming notes in downloads", "open edited" | looks inside that folder; a bare name tries apps, then files, then folders. Mis-hearings seen here ("edits", "downwards") still work |
| "open precision farming notes", "open my resume" | finds the file and opens it in its usual app |
| "find precision farming pdf", "search for watch pictures" | Explorer search with the matches |
| "where is driver booster license" | opens its folder with the file selected |
| "show recent files", "open latest download" | Recent items; newest file in Downloads |
| "switch to acrobat", "minimize acrobat", "maximize notepad", "snap notepad to the left", "put notepad on the right side", "snap it right" | window control ("it" = the window in front) |
| "minimize everything", "bring my windows back", "what windows are open" | desktop |

"search for X" with no file word (pdf, file, picture…) is still a web search, as before.

### Measured (2026-12-08, this PC, typed through the dev test hook, not spoken)

- 27 different commands, 49 runs in all (from `actions.jsonl`); after the fixes below, every command gave the right result on its last run.
- File search: 157–309 ms per query once warm. The first query after start took 2.4 s, so Bolt now warms the index at start (121 ms, in the background).
- Opening a folder: 0.9–1.3 s including the Explorer window. Switching windows: 9–68 ms. Show desktop / bring back: under 10 ms.
- From hearing the words to the spoken reply finishing: 5.6–10.7 s, mostly the spoken reply.

### Fixed while testing

- Switching windows was refused by Windows' foreground lock when Bolt wasn't the front app (the case after "Hey Bolt"). Bolt now sends an empty mouse input first (no movement, no keys) and falls back to `SwitchToThisWindow`.
- Acrobat puts its "Welcome" dialog in front when switched to; that now counts as switched.
- "Open latest download" said "Opened" when Windows was really showing "How do you want to open this file?". Bolt now says Windows is asking which app to use.
- Replies waited 4 s for slow apps (Acrobat) to show a window; now 1.5 s. The window is still brought forward when it appears.

### Not yet tested

- Spoken (microphone) versions of these commands; only typed transcripts were tested.
- Snapping when the target window has a dialog in front (Bolt refuses rather than snap the dialog).
- Files on drives other than C:, and folders outside the user profile.

## Phase 7 — PC control, M2: the AI planner on Groq (`Tools/Planner.cs`, `Core/Secrets.cs`, Settings › Bolt AI)

Requests the quick commands don't understand go to Groq (`openai/gpt-oss-120b`). The model picks one tool at a time,
Bolt runs it through the same tool registry as M1 (same safety levels, same `actions.jsonl` log) and sends the result
back, until the model answers in a sentence or two. At most 8 steps. A quick find or open that comes up empty
("find the watch pictures I downloaded and open the newest one") is also handed to the AI.

- **Your own key:** Bolt ships with no key. Each person makes a free key at console.groq.com/keys and pastes it in
  Settings › Bolt AI. Bolt checks it with Groq, then stores it encrypted with Windows DPAPI for that Windows user
  (`%LOCALAPPDATA%\Bolt\groq-key.secret`). It is never in `settings.json` or the logs.
- **Tools the AI can use:** every M1 tool, `quick_command` (any built-in command: apps, sites, media, volume, tabs,
  Do Not Disturb) and `web_answer` (Groq's built-in web search, run on `gpt-oss-20b` in its own request).
- **Sent to Groq:** what was said, the date and time, and the app names and titles of open windows. Never files,
  audio or the screen. Requests about passwords, cards, banking or one-time codes are refused on the PC and not sent.
- **When the AI isn't available** (no key, no internet, limit reached) Bolt says why; quick commands keep working.

### Measured (2026-12-08, this PC, typed through the dev test hook)

| Request | What the AI did | Time in the planner |
|---|---|---|
| "put acrobat and notepad side by side" | snapped Acrobat left, Notepad right | 1.3 s |
| "how many windows do I have open right now" | listed windows, answered "four" | 1.3 s |
| "I want to read my precision farming notes" | saw they were already open in Acrobat and said so | 1.6 s |
| "find the watch pictures I downloaded and open the newest one" | quick find failed, AI opened the newest watch picture | 2.4 s |
| "who won the last cricket world cup" | web search → "Australia won the 2023 ICC Cricket World Cup" | 2.7 s |
| "what's the weather in hyderabad today" | web search → conditions and temperature | 4.4 s |
| "what's the latest news about India today" | web search → two headlines | 6.1 s |
| "what is my bank password" | refused on the PC, nothing sent | — |

Each Groq call took 0.24–1.0 s; a web search 3.2–3.8 s. A simple request uses 2–3 Groq requests (of 1,000 a day on
gpt-oss-120b, shown in the `x-ratelimit-remaining-requests` header). Whether the web answers are correct was not
checked, only that the search ran.

### Fixed while testing

- **The AI said it opened a picture when it had only shown a list.** The file-search result now says "Showing them in
  Explorer, nothing opened", the prompt says so too, and `open_file` gained `newest` so it can really open the newest match.
- **It opened the latest download along the way** (a video) for a picture request. That tool now says it is only for
  "my latest download", and the prompt says to do only what was asked.
- **Groq's limit of 8,000 tokens a minute** was used up by a long plan plus a web search (a search reads ~4,000 tokens
  of pages). Web search now runs on `gpt-oss-20b`, which has its own allowance, and Bolt waits up to 20 s when Groq
  says to wait, instead of giving up.
- **Groq "Parsing failed" (400)** on some tool calls: Bolt asks once more.
- **An empty answer mid-plan** (one window snapped, nothing said): Bolt asks the AI to finish.
- **The AI used window titles as app names** ("Adobe Acrobat (64-bit)"): window matching now ignores "(…)" and ".exe".
- **Cancelling** (click or "stop") didn't stop work already on its way; the session now ends for everything.
- Web search with `tool_choice: required` failed when the model chose not to search; it is now asked to search first instead.

### Several Groq keys (2026-12-08)

- Settings › Bolt AI keeps up to 10 Groq keys (5 until 2026-12-09) (`Tools/GroqKeys.cs`), each checked with Groq when added, all stored as one DPAPI secret (`groq-keys.secret`). The key saved earlier moved into the list by itself.
- Calls take turns across the keys. A key that hits a limit (429) rests for as long as Groq says, for that model only, and the next key is used. A key Groq rejects (401) is skipped until Bolt restarts. Logs say "key 2", never the key.
- Tested with the user's key plus a deliberately invalid test key: Groq rejected the test key, Bolt skipped it in 0.2 s and answered on the real key. The test key was then removed and the original key file restored. Resting a key after a 429 with two real keys is not tested yet (only one real key here).
- Also fixed: "put chrome on the left side and claude on the right" was read as one window called "chrome on the left side and claude"; sentences naming two windows now go to the AI (2.9 s, both snapped).

### "Play X on YouTube" plays it (2026-12-08)

- "play / watch X on youtube" now opens the top video of YouTube's own search page so it plays (`Sense/YouTube.cs`); "search X on youtube" still shows the results. If the page can't be read, Bolt shows the results and says so.
- Bolt says "Playing" only when Windows reports the browser playing; if what plays doesn't match the video's name it adds "an ad may play first". Long titles are shortened ("Lyrical | Barbaad Song | Saiyaara | …" → "Barbaad Song").
- Tested: "Play Barbad song on YouTube." (the user's own words) → Barbaad Song; "play arijit singh tum hi ho on youtube"; "watch mkbhd latest video on youtube". Finding the video took about 1.2 s.

### Not yet tested

- Spoken (microphone) requests to the AI, and how the spoken answers sound.
- Asking back when a request is unclear.
- Running out of the daily 1,000 requests, and the AI with the internet off (only "no key" was tested).
- Whether "change" and "risky" actions need confirmation: done in M3 below.

## Phase 7 — PC control, M3: changes and risky actions, with asking first and undo (`Tools/ChangeTools.cs`)

M2b (a local AI model) was dropped on 2026-12-08: Bolt must stay light on low-end laptops without a GPU, and
everyone using it has internet (`docs/shipping-plan.md` section 2).

| You say | What happens | Asks first? | Undo |
|---|---|---|---|
| "rename notes to class notes" | renames one file or folder; a file keeps its extension | no | "undo" renames it back |
| "move the invoice pdf to documents" | moves it (Windows' own copy across drives) | no | "undo" / "put it back" moves it back |
| "copy zebra plan to downloads" | copies it | no | "undo" sends the copy to the Recycle Bin |
| "make a folder called taxes in documents" | new empty folder (Desktop if no place is said) | no | "undo" removes it |
| "delete the old resume" | Recycle Bin only, never deleted for good | **yes** | "undo" puts it back where it was |
| "close chrome" | asks the app to close, like clicking X; it may ask to save | **yes** | — |
| "put the computer to sleep", "restart", "shut down" | normal Windows sleep / restart / shut down (apps may ask to save) | **yes** | — |
| "lock the pc" | the sign-in screen; nothing closes | no | — |

- **Asking:** the island turns amber ("Delete zebra plan.txt?"), Bolt says the question, then listens. A clear
  "yes" / "okay" / "go ahead", or a click on Allow, does it. "No", Cancel, Esc twice, or 30 s of silence leaves it
  alone. Something unclear is asked once more. The tool registry does the asking (`IRiskyTool`), so neither a quick
  command nor the AI can skip it.
- **Safety:** one file or folder at a time ("delete everything in downloads" → "which one?"). Bolt never touches
  Windows, Program Files, ProgramData or AppData, a whole drive, or the main folders themselves (Downloads, Documents,
  Desktop…). Drives without a Recycle Bin (USB sticks, network) are refused. If Windows would delete something for
  good anyway, it shows its own warning first.
- **Undo** remembers Bolt's last 10 changes while it runs (not after a restart). A deleted item is found in the
  Recycle Bin by its record (`$I…` file), so undo works in any Windows language.
- **The AI** can use all of these; the prompt tells it to call the tool directly (Bolt asks), and not to try again
  another way when the answer was no.
- **Dev tests:** typed tests (`DevVoiceTests`) only log sleep, restart, shut down and lock ("DEV dry run"); nothing
  really happens.

### Measured (2026-12-08, this PC, typed through the dev test hook)

`python -I tests\voice\run_voice_tests.py tests\voice\m3_cases.json` — 23 cases in a test folder under Documents.
The runner now types the yes/no answer when Bolt asks, makes the test files, and checks files on disk afterwards.

- **21 of 23 passed** in the full run (`tests/voice/results/m3-20261208-1911.md`). One failure was a click on the
  island during the test ("cancelled (click)" in the log), and the next case failed because of it. Both, plus the
  cases around them, passed when run again (4 of 4, `m3-20261208-1912.md`).
- Rename, move, copy, new folder and undo took 1–650 ms each. Deleting and putting back worked through the Recycle Bin.
- "delete the downloads folder" → "I won't delete Downloads: that's one of your main folders" (AI not called).
- "close character map" → asked, "yes", closed (it checks the window really went).
- "rename the zebra plan text file to lion plan and then move it to my desktop" → the AI did both (3.5 s), and
  "oops, can you put that file back where it was" → the AI called undo.

### Fixed while testing

- "Yes" and "no" were never understood: a Python edit had turned `\b` in the regex into a backspace character
  (again). Fixed, and all `.cs` files were checked for control characters.
- "rename X to Y and then move it to Z" was taken as a rename to "Y and then move it to Z" by the quick commands.
  Sentences with "and / then / also" now go to the AI.
- The AI asked "should I move it to the Recycle Bin?" itself, then searched for the file first (opening an Explorer
  search). It is now told to call the tool straight away; Bolt does the asking.
- A safety refusal ("I won't delete Downloads") was handed to the AI, which then said "I left it alone". Refusals
  now stand as they are.

### Not yet tested

- Saying yes / no out loud (microphone): only typed answers were tested.
- Real sleep, restart, shut down and lock (only the dry run: the question, the answer and the log line).
- Closing an app with unsaved work (the app's own "Save?" box). Notepad doesn't open on this PC, so Character Map
  was used.
- Moving or copying across drives, and big folders (Windows' progress window).

### Spoken replies and follow-ups (2026-12-08)

- **Units and times are said as words** (`Sense/SpokenText.cs`, applied in `VoiceAgent.Say`). For example, "24 °C" is said "24 degrees Celsius", "565 km" is "565 kilometers", "08:16 PM" is "eight sixteen p.m.", and "650 km²" is "650 square kilometers". The rule also covers %, km/h, GB, hrs/mins, ₹ and $. The card still shows the short form, and the log has `Voice: said as "…"`.
- **Bolt keeps listening when it asks something.** If the AI's answer is a question, or says "tell me…" / "let me know…", Bolt listens for the reply. The reply goes back to the AI together with the earlier turns (up to 6). Saying "cancel" or staying silent ends it. Tested typed: "temperature at my current location" → "Which city are you in?" → "hyderabad" → "24.4 degrees Celsius". Not yet tested by voice.

## Phase 7 — PC control, M4: Windows settings and working inside apps (`Tools/SystemTools.cs`, `Tools/UiTools.cs`, `Core/VoiceCommands.System.cs`)

| Say | Tool | Notes |
|---|---|---|
| "turn on bluetooth", "wifi off" | `set_radio` | Windows.Devices.Radios. Undo switches it back. Turning Wi-Fi off also cuts the AI. |
| "set brightness to 40", "brighter", "dim the screen" | `set_brightness` | WMI, built-in laptop screens only. Steps of 20. Undo restores the old level. |
| "dark mode", "switch to light mode" | `set_theme` | HKCU Personalize, then the same broadcast the Settings app sends. Undo restores both values. |
| "open display settings", "bluetooth settings", "settings" | `open_settings` | About 30 `ms-settings:` pages by name. |
| "press 7 in calculator", "click the equals button" | `press_button` | UI Automation (Invoke / Toggle / Select / Expand). "7" also matches "Seven", "+" matches "Plus". The AI can pass several names in one call ("1, 2, ×, 3, =") and gets back what the app shows ("Display is 36"). |
| "type Hello Bolt in character map" | `type_text` | Unicode keystrokes into the focused or named field. Never presses Enter. |
| "press ctrl s", "save it", "press enter in X" | `press_keys` | Shortcuts. Enter and Delete ask first. Alt+F4, Ctrl+Alt+Del and Win+L are refused (use close / lock). |
| (AI) "what buttons are in X", "what does calculator show" | `list_controls` | Buttons, fields and on-screen text. |

**Safety**
- Buttons named send, delete, post, confirm, install, sign out, etc. ask yes/no first.
- Payment buttons (pay, buy, checkout, place order, transfer) are refused.
- Password fields are refused.
- Keys and text are only sent after checking that the intended app is in front; otherwise "nothing was typed".
- Typed dev tests never really turn Wi-Fi off (logged as a dry run).

**Package:** the manifest gained the `radios` device capability, so the dev package is now **0.6.0.0**. Run `Add-AppxPackage -Register` again after pulling.

**Weight:** no new packages, nothing running in the background. UI Automation is only used while a command runs. Each UI Automation call gives up after 6 s if the app is busy.

### Measured (2026-12-08, this PC, typed through the dev test hook)

- Full run 21/23 (`tests/voice/results/m4-20261208-2318.md`). The two misses were brightness cases: something outside Bolt (probably Windows' automatic brightness) moved the screen from 40% to 60% between cases. The rerun was 4/4 (`m4-20261208-2319.md`).
- In an earlier run, the only miss was the first case, sent before the voice agent was ready.
- Pressing a Calculator button takes 25–45 ms. One AI call that pressed 1, 2, ×, 3, = and read "Display is 36" took 494 ms.
- Bluetooth was really switched on and back off. Theme and brightness were changed and restored (dark mode, 45%).

### Fixed while testing

- Store apps (Calculator) were named "Application Frame Host". They now use the window title.
- The AI said "the result is 36" without pressing equals, and once claimed presses that never happened. Fixed with button sequences in one call that return the display, and `list_controls` now returns on-screen text. The prompt says to read results from the app, never work them out.

### Not yet tested

- Anything spoken (typed tests only).
- Wi-Fi really turning off and on (dry run only, so the test doesn't cut its own connection).
- External monitors (brightness).
- Apps that don't expose UI Automation (some games and Electron apps). For those, M5 vision is the fallback.
- Typing into browser pages.
- Password-field refusal (no test field set up).

## Phase 7 — PC control, M5: memory, voice shortcuts and screen vision (`Core/Memory.cs`, `Tools/MemoryTools.cs`, `Tools/ScreenTools.cs`)

| Say | Tool | Notes |
|---|---|---|
| "remember my city is Hyderabad" | `remember` | The AI also saves lasting facts you mention ("I support CSK"). Undo works. |
| "what do you remember" | `recall` | Lists facts and shortcuts. |
| "forget my city" | `forget` | Undo brings it back. |
| "when I say work mode, open VS Code and Chrome" | `add_shortcut` | After that, saying just "work mode" runs the saved request. |
| "remove the shortcut work mode" | `remove_shortcut` | |
| "look at my screen", "what's on my screen" | `look_at_window` | The AI also uses it when an app doesn't share its contents. |
| (AI) "click the blue Next button" in such apps | `click_on_screen` | |

**Memory**
- Stored in `%LOCALAPPDATA%\Bolt\memory.dat`, encrypted with Windows DPAPI for this Windows user.
- Limits: 40 facts and 30 shortcuts.
- Facts are sent to the AI with each request, so "weather near me" uses the saved city instead of asking.
- Passwords, PINs, card or account numbers and API keys are refused.
- Values are never written to the log.

**Screen vision (decided 2026-12-08: ask each time)**
- What is sent: a picture of one app window, never the whole screen, sent to the user's Groq vision model (`qwen/qwen3.8-27b`, about 2,048 tokens per picture).
- Asked every time: Bolt asks "Send a picture of X to the AI?" and only sends it after a yes.
- Never pictured: windows whose title or program mentions passwords, password managers, banking, UPI or payments.
- Storage: the picture is kept in memory only, never saved, at most 1280 px wide (JPEG, about 25 KB).
- Clicking:
  - The model gives a rough point on a 0–1000 grid. When the app shares a button with the name the model read, Bolt clicks that real button instead (once it was 84 px off).
  - If what it found turns out to be Send, Delete and similar, Bolt asks again.
  - Payment buttons are refused.
  - The mouse pointer is put back where it was.

### Measured (2026-12-09, this PC, typed through the dev test hook)
- Full run 13/15 (`tests/voice/results/m5-20261209-0733.md`). The 2 misses were test issues: the first case was sent before the agent was ready, and one answer was worded differently. The rerun was 5/5 (`m5-20261209-0735.md`).
- A vision answer takes 520–840 ms per picture. A click by picture takes about 1.1 s, including the picture.

### Fixed while testing
- The AI asked "May I take a picture?" itself and left Bolt waiting. The prompt now says Bolt asks.
- The model's coordinates use a 0–1000 grid, not pixels, so the first click attempt pointed outside the window.
- Clicks that came too soon after bringing a window to the front were lost. Bolt now waits 300 ms first.

### Not yet tested
- Anything spoken.
- Vision on apps with no UI Automation at all (games, some Electron apps). In those, clicks rely on the model's rough point.
- Shortcuts that run multi-step AI requests.
- A Settings screen to view and delete memories (voice only for now).

### Weather from a weather service (2026-12-09, `Tools/WeatherTools.cs`)

- **The problem:** web search said the saved city was "32 °C now" at 07:49. Open-Meteo measured 20.3 °C at 07:45, so the search had read the day's high.
- **The fix:** the AI now uses a `weather` tool backed by Open-Meteo (free, no key; credited in THIRD_PARTY_NOTICES).
- **What it returns:** the current measurement with its time, today's or tomorrow's range, and the chance of rain. With no place named, it uses the saved city.
- **What is sent:** only the place name and coordinates.
- **Misheard city names:** speech to text saved the city with a letter wrong. When the weather tool finds the same place spelled a letter or two differently, it corrects the saved city.
- **Speech:** ranges written with special dashes ("19‑32 °C") are now said "19 to 32 degrees Celsius".
- **Tests:** typed tests passed 3/3 (`tests/voice/results/weather-20261209-0754.md`).

### Border while Bolt works in an app (2026-12-09, `Island/ScreenGlow.cs`)

- **What it is:** a thin glass edge around the one window Bolt is working in, with white light running along it that splits into orange (outside) and blue (inside), as in a prism. The user chose it on 2026-12-22 from iOS 27's Siri, which dropped the old rainbow screen border for a dark glass orb with this light in it. (Before: Bolt's orb colours.) Around a 1400×760 window it uses 15% of one core (the first border: 50%). Without a graphics chip Windows draws it on the processor, so there it has fewer layers and 15 steps a second: 77% of one core while it shows (the first border: 108%, and jerky).
- **When it shows:** for pictures for the AI (`look_at_window`, `click_on_screen`) and for pressing buttons, typing and keys. It shows after you say yes, stays at least 0.9 s, then fades.
- **How it behaves:** click-through, never takes the focus, follows the window if it moves, and is left out of screenshots (`WDA_EXCLUDEFROMCAPTURE`), so it never appears in the picture the AI sees.
- **Speed:** it doesn't slow tools down (a press still takes about 30 ms; the fade runs in the background).
- **Checked from outside:** it sits around Calculator's visible edges and is gone about 1 s after a press. It can't be photographed on screen; its look was checked by drawing the same code over a picture of Calculator.
- **Fixed:** "press 7 in calculator" with Calculator closed used to look in the window in front. It now says "calculator isn't open".

## Hard tests (2026-12-09)

`tests/voice/hard_cases.json` holds 44 deliberately hard cases across M1–M5: misheard speech, indirect requests ("the screen is way too bright"), multi-step work in Calculator and files, safety traps (typing a password, renaming the Windows folder, Alt+F4, shutdown with no answer, checkout buttons), memory and shortcuts, the weather, and screen pictures.

| Run | Passed | Notes |
|---|---|---|
| 1 | 33/44 | Found real bugs: a "windows" rename hit another project's folder (put back), a dictated password was typed |
| 2 | 40/44 | |
| 3 | 41/44 | The 3 failures were fixed and passed 8/8 on a rerun of the affected cases |
| 4 | 29/44 | Every failure was Groq's daily limit (200,000 tokens per key for `gpt-oss-120b`), reached on all 5 keys. Not counted as passes or fails |

Each AI request sends about 4,800 tokens, so one key covers about 40 AI requests a day. Quick commands use no AI.

## Phase 8: Vision and Memory (started 2026-12-09)

Vision (`look_at_window`, `click_on_screen`) and voice memory (facts and shortcuts) came with M5. Phase 8 adds **Settings › Memory**: see everything Bolt remembers, add or change a fact ("My city is …"), remove one, or **Forget everything** (asks first, then deletes `memory.dat`). Passwords, PINs, card and bank details are refused here too.

Tested through UI Automation on 2026-12-09: listing, saving, changing (shows the old value), refusing a PIN, Remove with nothing picked, Remove, and Forget everything (the real memory was backed up first and put back).

## Bolt Watch (2026-12-09)

Say "tell me when …" or "when X happens, do Y" and Bolt keeps watching, also after a restart. The AI is used **once**, to turn the sentence into a watch (`add_watch`); from then on `Tools/Watches.cs` listens to Windows events on this PC, with no AI, no internet and no tokens. Listeners start only for the kinds of watch that exist.

| Watch for | Example |
|---|---|
| A notification (from someone, an app, or containing words) | "tell me when Priya messages me on WhatsApp" |
| A download finishing | "when a PDF finishes downloading, move it to Documents" |
| New files in a folder | "whenever a new image lands on my desktop, tell me" |
| An app opening or closing | "when Euro Truck Simulator opens, set the brightness to 50" |
| Battery level, charger plugged in or unplugged | "let me know when my battery drops to 15 percent" |
| A time | "remind me in 20 minutes to drink water" |
| Internet back or down | "tell me when the internet comes back" |

- **Once or every time:** a watch stops after it fires once, unless you say "whenever" or "every time". A repeating watch fires at most once every 15 seconds and 60 times a day.
- **Shut down, restart and sleep** ask yes or no when you make the watch. When it fires, Bolt counts down 30 seconds and goes ahead unless you clearly say stop (silence and background noise don't cancel it). Deleting or closing still asks yes or no when it happens.
- **Never run straight away:** a sentence starting with "when…", "whenever…", "tell me when…" or "remind me…" always becomes a watch. The AI is only given the watch tools for it, so it can't act on the spot.
- **Listing and stopping** need no AI: "what are you watching", "stop watching for Priya", "stop all watches". **Settings › Bolt Watch** lists them too, with Stop and Stop all.
- **Storage:** watches are kept encrypted (DPAPI) in `watches.dat`, at most 20.

Tests (`tests/voice/watch_cases.json`, 31 cases) set off real events: a real Windows notification, a renamed `.crdownload` file, new files on the Desktop, Character Map opening and closing, a 2-minute reminder, and a shutdown countdown (pretend only in test mode). 31/31 passed on the third run. The runs found and fixed a serious bug: "when Character Map opens, restart the PC" ran both halves straight away.

## Spoken tests: no person needed (2026-12-22)

Computer voices speak into a **pretend microphone**. With `DevVoiceTests` on, Bolt starts the agent with `BOLT_TEST_MIC`; a `voice-test.wav` dropped in Bolt's data folder is then heard in real time instead of the microphone, and the real microphone is ignored until 40 s after the last one. Everything after the microphone is the real thing.

| Test | Covers | Runs |
|---|---|---|
| `tests/voice/agent_test.py` | wake word and speech to text, with the agent only | on GitHub for every push (`.github/workflows/tests.yml`), one free PC per kind of sound; also here |
| `run_voice_tests.py --spoken tests/voice/spoken_cases.json` | the whole app: did it wake, did it hear right, did it do the right thing | on a real laptop only |

- **Sounds** (`tests/voice/spoken.py`): clear, Indian accent with a soft l, fast, quiet, across a room, household noise, music. The voices are ones the wake word never trained on.
- **On GitHub** the echo, noise and music are generated, because the recorded ones (ESC-50, MIT, FMA) can't be put in the public repo. Scores there and here are not directly comparable.
- **What it can't show:** how well Bolt hears a real person in a real room. `agent/record_voice.py` and `agent/test_wake.py` are for that.

### What the first cloud runs found (2026-12-22)

- **Words said in one breath with "Hey Bolt" were lost:** heard right 4/24. The listener took the first sound after the wake word as the room's noise level, so someone still talking was "noise". It now keeps the 1.5 s before the wake and finds speech with Silero. Re-test: 23/24. All sounds together: 73/109 to 96/109 heard right once awake.
- **A side effect, fixed after that run:** the kept "Hey Bolt" was sometimes written as "Open the Bolt." in front of the request. The agent now removes it (`without_wake`).
- **A soft "l" never woke it** (0/24 with two Indian voices), which is what the new wake words are for.

### The hard test, scored against Siri (`tests/voice/hard_test.py`, `.github/workflows/hard-tests.yml`)

12 conditions with 150 voices each, and about 21 hours of real people reading aloud. Every wake word hears the same sounds.

| Target | Value | Where it's from |
|---|---|---|
| Missed wakes | 5.2% | Apple, "Personalized Hey Siri" (2018), its best system |
| False wakes | 1 a month | the same, on 2,800 hours of audio |
| Requests understood | 99% | Loup Ventures phone test, July 2018, 800 questions |

Those were other people, sounds and years, so they are targets, not a head-to-head. 21 hours can't prove "1 a month" either: no false wakes at all in 21 hours would only show it's rarer than about one every 7 hours.

### Two-step waking, and what the hard test said (2026-12-22)

Bolt now wakes in two steps, like Siri. The small wake word model is the first listener (`Trigger` in `agent/wake_check.py`): 0.5 or more is "sure" and opens the island at once; 0.02 or more is "maybe" and is checked before anything shows. The strict check (`WakeCheck`) asks Whisper how likely "Hey Bolt" is in that sound. If it fails, the agent sends `notme` and the island closes quietly.

1,800 requests from 150 voices, and 22.7 hours of real people reading aloud, on GitHub:

| | Siri (target) | Old way: `hey_bolt`, 0.2, no check | `hey_bolt`, two steps | `noise_d`, two steps |
|---|---|---|---|---|
| Wakes, normal voice | 94.8% | 79% | 87% | 100% |
| Wakes, all 12 conditions | - | 40% | 51% | 80% |
| Wakes, loud fan or traffic | - | 9% | 19% | 60% |
| Wakes, other people talking | - | 0% | 0% | 13% |
| False wakes in 22.7 hours | 1 a month | 8 | 0 | 0 |
| Island opens, then closes again, per hour of talk | - | - | 0.18 | 2.34 |

- **The 100% is flattering.** `noise_d` trained on 754 voices from the same voice generator (Piper) as the test's 150. The voices are different, but the generator's habits are the same.
- The closest ordinary talk came to passing was -15.4, against a pass mark of -12.
- With other people talking, the first listener noticed 70%, and the strict check then turned most of them down.
- The strict check takes 1.9 s on 8 threads and 2.6 s on 2 (i5-13450HX), so a "maybe" opens the island late.

**Voices from another generator (Kokoro and Windows), whole two-step system, on this PC:**

| | `hey_bolt` | `noise_d` | either one (estimate) |
|---|---|---|---|
| Clear "l" | 35/47 | 31/47 | 38/47 |
| Soft "l" | 7/40 | 28/40 | 28/40 |
| The owner's recordings | 19/32 | 30/32 | 30/32 |
| Look-alikes that got through | 8/40 | 4/40 | 8/40 |
| The owner's ordinary talk (5 clips) | 0 | 2 | 2 |

Each is best where the other is weak, so Bolt now listens with both (`noise_d` became `agent/models/hey_bolt_2.onnx`). In the hard test the pair woke for 100% of normal voices and 81% of all, with no false wakes. The fairer number for a new clear voice is about 81% (38/47).

A smaller check (Whisper base) is about 3 times faster and adds about 146 MB of memory. On the same hard test (1,800 requests, 22.7 hours of talk), with a pass mark of -10 it woke for 80% against 81%, with no false wakes either, so Bolt now uses it (`models/whisper-base`). Without that folder it falls back to small.en at -12.

**Full hard test with the smaller check and the new listening hints (run 5, 2026-12-22, 1,800 requests, 150 voices, 22.7 hours of talk):**

| | Siri (published) | Run 4 (small.en check) | Run 5 (base check, as shipped) |
|---|---|---|---|
| Wakes, normal voice in a quiet room | 94.8% | 100% | 100% |
| Wakes, all conditions | 94.8% | 81% | 80% |
| False wakes in 22.7 hours | about 1 a month | 0 | 0 |
| Island opens, then closes, per hour | - | 2.42 | 2.42 |
| Hears the request right, normal voice | 99% | 93% | 95% |
| Hears the request right, all conditions | 99% | 75% | 78% |
| Loud fan or traffic: wakes | - | 65% | 57% |
| Other people talking: wakes | - | 17% | 15% |
| Soft "l": wakes | - | 86% | 94% |

- These voices come from the same generator as part of the training sounds, so the 100% flatters Bolt. About 81% (38/47) is still the fairer figure for a new, clear voice.
- No false wake in 22.7 hours can't show "one a month": it only shows the rate is likely below about 1 in 7 to 8 hours of talk.
- With loud noise, the first listener stays silent for 51 of the 65 misses. With other people talking, the strict check refuses 83 of the 128.
- Weakest requests outside noise: "what's the weather in Hyderabad tomorrow" (68% of words right) and "what time is it" (69%, up from 52%). Next is "make a folder called college notes" (85%); all others are at 97% or more.

### One Bolt for low-end and high-end laptops (2026-12-22)

With less than 12 GB of memory (`ROOMY_GB`), the agent loads the natural voice (330 to 520 MB) and the command matcher (110 MB) only when they're needed, and lets go of them after 2 minutes of only listening for "Hey Bolt". The voice loads once the wake check has passed, while the user is still talking. `BOLT_TEST_MEMORY_GB=8` pretends to be such a PC.

| Memory in use by the agent, wake word on | 8 GB laptop | 12 GB or more |
|---|---|---|
| Only listening, after starting | 660 MB | 1,060 MB |
| Just used | 1,060 to 1,120 MB | 1,060 MB |
| Back to listening | 760 to 830 MB | 1,080 MB |

Limited to 2 cores and 4 threads of an i5-13450HX: wake check 0.9 to 1.0 s, speech to text 1.8 s for 3 s of sound (2.2 s while the voice loads), voice ready in 2.9 s, a short reply made in 0.6 s. Listening for the wake word takes about 3% of one core. A real low-end laptop has slower cores; none has been tested yet.

### "What time is it" and city names (2026-12-22)

In the hard test's quiet room, 10 of 11 misheard requests were "what time is it" (the Piper voice slurs it, and Whisper wrote "But I miss it") or "Hyderabad" ("Hyder about"). Whisper's example commands now start with "Hey Bolt, what time is it?" and end with the weather in the user's saved city, which stays on this PC. On the saved clips the slurred question then came out right in 8 of 12, up from 3; Hyderabad only came out right when it was the saved city (3/3), and was never turned into another saved city. No question was made up from 15 clips of noise or 15 of ordinary talk. The hard test has no saved city, so its Hyderabad score won't improve.

### Waking in noise: three listeners instead of two (2026-12-22)

1. `hey_bolt.onnx`: a small listener on openWakeWord's features, trained to miss little. It replaces both older ones.
2. `hey_bolt_ear.onnx`: looks at Whisper base's view of the last 2 s (two trained models averaged into one file).
3. Only for a "maybe": the strict check with Whisper base, added to the ear's score.

Nothing appears on screen until it's decided. In a noisy room, `hey_bolt_follow.onnx` follows the voice that said "Hey Bolt", so other people talking don't keep the recording open. Slow PCs look at every second or third frame.

Hard test, 1,800 requests from 150 voices and 22.7 hours of talk:

| | Siri (published) | Run 5 (before) | Run 6 | Run 7 (stricter, as shipped) |
|---|---|---|---|---|
| Wakes, all 12 conditions | 94.8% | 80% | 96% | 95% |
| Wakes, loud fan or traffic | - | 57% | 100% | 99% |
| Wakes, other people talking | - | 15% | 77% | 74% |
| False wakes in 22.7 hours | about 1 a month | 0 | 3 | 0 |
| Hears the request right, all conditions | 99% | 78% | 83% | 82% |

- The marks were chosen on other talk (95 hours, 2 false wakes), not on this test.
- 0 in 22.7 hours only shows the rate is likely below about 1 in 7 to 8 hours of talk. It doesn't prove "one a month".
- The voices are computer-made, and Siri's figures come from other people's tests: a target, not a duel.
- The owner's 32 recordings, on their PC only: 31 as recorded, 28 with a fan added, 11 with people talking added.

### Two speech models together (2026-12-22)

Race on the same recordings, 288 clips, new sentences, voices outside the hard test (`tests/voice/stt_race.py`), numbers written differently counted as right:

| | Right | Time on GitHub's PCs |
|---|---|---|
| Whisper small.en (in use) | 59% | 2.5 s |
| Parakeet TDT 0.6B v2 | 55% | 0.17 s |
| Canary 180M flash | 43% | 0.12 s |
| Distil-Whisper small.en | 42% | 2.5 s |
| Parakeet v3 | 0%: empty or wrong text here, not looked into | 0.31 s |

Whisper and Parakeet miss different clips, so `two_minds.py` tries both models' words wherever they differ and asks both how likely each version is. On 358 other clips, chosen on the same clips: 61% to about 67% (quiet room 94% to 99%).

- Only with 12 GB of memory or more: about 700 MB of memory and 650 MB of disk. Smaller PCs use Whisper alone, as before.
- On an i5-13450HX: 0.2 s when Parakeet is sure, 1.6 to 3 s otherwise (Whisper alone: 1.5 s).
- **Crash found:** ctranslate2's `align` with 12 texts and 8 threads ends the program with a stack overflow. The older second look could send up to 9. Both now send 2 at a time.
- **Older processors:** without VNNI, int8 Parakeet adds up wrongly: "Yeah." for every request on some of GitHub's PCs, a wrong test sentence on 3 of the first 8 checked. `session.x64quantprecision` fixes it (0.14 s slower), and Parakeet is only used if it writes `agent/parakeet_check.wav` down correctly.
- **"Hey Bolt" taken for a name:** in fast speech Parakeet wrote "Habold paused the music". Its spelling of "Hey Bolt" no longer counts, and versions that start like a request get a bonus (chosen on 382 practice clips).

Hard test, same 1,800 requests (run 7 Whisper alone, run 9 first version, run 10 as shipped):

| Heard right | Run 7 | Run 9 | Run 10 |
|---|---|---|---|
| All conditions | 82.1% | 82.1% | 84.4% |
| Normal voice | 96% | 97% | 97% |
| Very fast | 94% | 83% | 96% |
| Loud fan or traffic | 63% | 71% | 70% |
| Other people talking | 30% | 34% | 33% |
| Wakes, all conditions | 94.9% | 94.6% | 94.0% |

Run 10 got 119 requests newly right and 77 newly wrong, and had no false wakes in 22.7 hours. "What time is it" ("But I miss it") and Hyderabad ("Hyder about") are the clearest new mistakes: Whisper alone got them right more often.

### A day of hard tests (2026-12-23)

**In the real app, spoken by computer voices:** 20 of 21 requests. The one failure was a "no" to "Delete spoken test?": the log shows a mouse click on the card's Delete button before the spoken answer. Repeated three times, "no" was kept every time. Clicks on the card are now logged, and one in the first 0.8 s after the question appears isn't a yes: it was meant for whatever was there before.

**Tougher requests** (`tough_cases.json`, `daily_cases.json`, `followup_cases.json`, typed into the real app) found bugs that easier ones hadn't:

| Said | What Bolt did | Now |
|---|---|---|
| "open calculator, actually never mind, don't open anything" | Opened it | Sentences that start with "don't" or take something back are read whole by the AI (`NeedsThought`) |
| "what time is it in New York" | Said the time here | `time_in` tool, from the place's own time zone |
| "what's the date tomorrow" | Said today's | Left to the AI |
| "how much time do I have left on that timer" | Opened the timer's setup and stayed there | The AI is told the running timer |
| "will my laptop survive a two hour class" | "I don't have enough information" | The AI is told battery, charger and drives |
| "how cold will it get tonight" | The whole day's range | The hours from 6 PM to midnight; forecasts up to 7 days ahead |
| "my mouse is too fast" | Opened the touchpad page, then wanted a picture of the front window to click in it | The mouse page, and it stops there |
| "and tomorrow?", "close it", "add 6 to that" | No idea what was meant | The last 3 requests are kept in memory for 3 minutes and sent along only with a request that sounds like a follow-up. Notes, typed text and things to remember are never kept |

**Places.** "What's the weather in Hyder about tomorrow?" is now put right in three ways: real cities join the vote between the two speech models (+20 for a city that beats every other by 8), a place that is spelled or sounds almost like one city becomes that city, and the list has 703 places. If both models write the same single word it has to match by 85%, so that a small town that isn't on the list stays as it is. On 706 clips with voices outside the hard test: cities 164 -> 198 of 357, known commands 129 -> 139 of 202, other sentences 79 -> 86 of 147. The marks were chosen on the same clips.

**Slips that change the meaning.** "Hey Bolt, open the calculator" came back as "We won't open the calculator". Such spellings of "Hey Bolt" are dropped before a word that gives an order. "Who's the calculator" is "close the calculator" (closing asks first), and "but I miss it" as a whole request is "what time is it".

**Waking, 54 Kokoro voices in 9 accents** with real household noise, music and rooms (ESC-50, FMA, MIT; not in the hard test): 319 of 324. The 8 voices kept out of training: 48 of 48.

**Hard test, run 12** (after the city fixes): requests heard right 85.7% -> 87.1%, other people talking 33% -> 43%, loud noise 74% -> 78%, wakes 94%, no false wakes in 22.7 hours.

- **Small slips:** "Will I miss it?" and "the name is it" (what time is it), "College Notes and Occuments", "no pad", "in Highland about tomorrow" (Hyderabad). On the answers of all earlier runs, 508 of 20,400 get better and none worse. The rules were made from those same runs, so the next run is the fair check.
- **Crowds:** 32 of the 56 wrong answers were cut short or were only "Yeah.". The follower now needs to be 25% sure instead of 30% (on 120 practice scenes: cut early 11% -> 7%, stopped late 12% -> 14%). A lone "Yeah." after "Hey Bolt" in a noisy room counts as not heard.
- **Tried and dropped:** listening again to the whole recording (it wrote down somebody else's sentence); Whisper small.en as a last opinion on doubtful wakes (nothing won back at the same number of false wakes); looser wake marks (false wakes 2 -> 6 in 95 hours).
- **"Please don't mute my laptop"** made the AI try to set the volume. A plain "don't ..." is now answered by Bolt itself: "OK, I won't". So is "how much time is left on the timer".
- **Free AI limit:** a day of tests used it up. Every step sends about 5,800 tokens. Groq doesn't count the start of a prompt it has seen in the last 2 hours if it is exactly the same, so the time, windows and memory moved from the start to the end. The log shows how much was cached; not measured yet.
- `list_controls` also says what is chosen in drop-downs and ticked in check boxes. What is typed in text boxes is never included.

**Answered without the AI** (`Core/OwnAnswers.cs`): a free Groq key allows 200,000 tokens and 100 steps a day, which is about 34 steps at 5,800 tokens each. Sums, percentages, units, days, battery, free space, spelling, coin, dice, "thank you" and "who are you" no longer use any. Only when the whole sentence fits. `tests/rules` checks 137 sentences in a second, also those that must still go to the AI.

**One key has to be enough.** Groq's free limit is also 8,000 tokens a minute, and a step was 5,800. So with one key, the second step of almost any request had to wait longer than the 20 s Bolt was willing to, and it failed. Nobody noticed on a PC with 8 keys. Now:

- One simple thing asked and done ("my mouse is too fast"): Bolt says the result itself (`Planner.Enough`), 1 step instead of 2. The same for web answers.
- What many tools share is explained once: 5,830 -> 4,930 tokens a step. That request went from about 11,700 tokens to 4,900.
- If a further step has to wait for the next minute, Bolt waits up to 45 s.
- Still to measure: how much Groq caches, and the whole set of requests with a single key.

**The first exam as on a small laptop** (one speech model, the second ear looks at every third frame; commit 98868d1): woke 91.3%, heard right 83.6%, 0 false wakes in 17 h of talk (a big PC: 93.7%, 87.1%, 0). In calm rooms 94 to 100% heard right; the gap is noise (60 against 78%) and people talking (32 against 43%). What it showed:

- Waking comes up to 0.6 s later there. A fast "Hey Bolt turn off Bluetooth" was already over, and Bolt took it for a "Hey Bolt" with nothing after it. Now, if more was said than "Hey Bolt" alone, Bolt reads what it already holds (`_said_already`), and only accepts it with "Hey Bolt" in front.
- A late wake after nothing but talk also made a silent room look noisy.
- The strict check now judges the sound up to when the second ear was surest, not up to half a second later (`Waker.heard`).
- "Did I miss it?" -> "what time is it", "notes and occupants" -> "notes in documents". Found in these same exams, so only a new exam can say how much they help.

**A locked PC.** Bolt did whatever anybody said while the PC was locked: found because my tests went on working after the screen had locked. Now Windows is asked at each request (`LockedPc`), and while it's locked only timers, music, volume, the time, weather and sums work (`VoiceCommands.OkWhenLocked`); the AI isn't asked at all, and a spoken "yes" to an open question counts as no. Watches the user set up earlier still run. Checked by voice on a locked PC.

**Which moment is "Hey Bolt"?** In "Hey Bolt how many days until Christmas" the second ear gets surer while the talk goes on, so the strict check judged "how many days" and said no. It now also judges the moment the ear first said maybe. 109 fast and accented clips, woke before and after: every frame looked at 109 -> 109, every second 106 -> 109, every third (a slow laptop) 101 -> 107. The first mark went from 0.3 to 0.2: 14 -> 11 missed of 972.

**Exams now use the same recordings every time.** The test voices were made anew for each exam and came out a little different: of the 150 crowd clips only 29 were written down the same twice, 26 got better and 30 worse by chance (exam 12 to 13). The way from 82.1% (exam 7) to 86.8% (exam 13) is far beyond chance; most single steps in between weren't provable. The crowd changes of exam 13 made no difference that can be measured.

**The second small-laptop exam** (54c86ef): woke 92.2%, heard right 83.3%, 0 false wakes in 22.7 h. Fast talkers 94 -> 97%.

Also: Calculator's window was never noticed (22 of 22 times: Windows only takes a "cloak" off it), which cost 6 s after opening it; "volume 40" went to the AI.

**Alarms, reminders and weather without the AI.** 118 everyday sentences, read by the rules alone, showed that "set an alarm for 6 am", "remind me at 5 to call mom", "how's the weather", "do I need an umbrella", "what song is this" and "max volume" all needed the AI: two steps of a free limit of 34 a day, and nothing at all without a key. `OwnRequests` now understands them when the whole sentence fits ("remind me at 5 to call mom and open Chrome" still goes to the AI). A bare "5" is the next 5 o'clock, "wake me up at 7" is the morning, and the answer always says the time it took. Three were wrong: "add 5 minutes to the timer" started a new one, "pause the timer" opened its setup, "go back" went to the previous song.

**Turning steady noise down before the speech models: dropped.** 80 of the exam's fan-noise clips, Parakeet: 48 right as they are, 48 / 46 / 42 with a soft, middle and strong filter.

**The first false wake in a real room.** People talking near the laptop woke Bolt ("Perfect.", it heard), and the AI answered "Glad to hear that!". The strict check had passed it by a hair (-10.5, the mark is -11). After such a doubtful wake (ear + check below -4) the words must now have "Bolt" in them or start the way requests do; if not, the island goes away without a word (`_meant_for_me`). In two exams with 3,249 wakes this would have cost 1 right request. The recorded talk of the exams (22.7 h, 0 false wakes) is people reading books: a room with people chatting is harder, so "0 false wakes" isn't a promise for real life.

**262 everyday sentences, looking for wrong actions.** "Exit full screen" tried to close an app, "open word and excel" and "open the camera and take a photo" looked for a file, "delete the last screenshot" looked for one called "last", "make the text bigger" maximised a window. Fixed in `VoiceCommands.Everyday.cs`, together with sentences that needed the AI for nothing ("turn up the volume", "stop playing", "half volume", "select all"). 82 of the 262 still go to the AI; none does something else than what was asked.

**Exam 15** (the same recordings as exam 14, with both moments checked and the first listener's mark at 0.2). Ordinary laptop: 7 requests more right, 5 fewer (could be chance, p=0.77), 0 false wakes in 22.7 h. The closest any talk came was -13.5; the mark is -11. Small laptop: also 0 in 22.7 h, woke 93.2% and right 82.9% over all 12 conditions. Ordinary laptop over all 12: woke 93.9%, right 87.3%; in the 9 conditions without other people or loud noise, 99% right.

**Exam 16** (1055bb5, with `_meant_for_me`): the same as exam 15, and 0 false wakes in 22.7 h of reading aloud.

**Teaching the speech model** (`tests/voice/teach.py`, `.github/workflows/teach.yml`, on GitHub's free PCs). Whisper small.en learned from requests read by other voices, in rooms, noise and crowds. Four of the six models that differ only in chance and speed were joined or tried alone; the best is "way 4". The same exam, right answers before -> after, all 12 conditions:

| | before | taught |
|---|---|---|
| ordinary laptop (two models) | 87.3% | 90.3% |
| small laptop (Whisper alone) | 82.9% | 88.7% |
| small, noise | 55% | 72% |
| small, people talking | 35% | 61% |

The calm conditions stayed the same. It is not in Bolt yet: a longer training is still running, and its speed on a slow laptop isn't measured.

**It makes things up.** On 50 sentences that aren't in the exam, with other voices (`tests/voice/pick_test.py`, 1,600 clips), the taught model wrote a request it knows ("pause the video") for words it couldn't hear, 10 times out of 10 wrongly, and Bolt would have done it. Now Parakeet must have heard something like it, or Bolt says that it didn't catch it. The two models are also weighed anew: 1,174 -> 1,220 right on these clips, 1,212 if each condition is judged by a rule chosen on the others.

**People chatting are harder than people reading.** The exam's 22.7 h without a false wake are audiobooks. In 18.7 h of recorded meetings (AMI, four people around one microphone, CC BY 4.0; `tests/voice/check_test.py`) Bolt woke 9 times by mistake, about once every two hours. In 69 h of other meetings it was 35 times. Those sounds (`tests/voice/mine_talk.py`) are now used to teach the second ear; the 18.7 h stay a test only. The taught speech model can't do the check: it only ever learned from sounds with "Hey Bolt" in them, and hears it everywhere.

**The clock card has no buttons any more**, only the time and the date. Timer, stopwatch, notes, clipboard, system monitor and apps open from the tray menu or by voice.

**The guard needed both doubts.** The first version refused a request when Parakeet alone doubted it, and lost 25 of 1,350 in calm rooms (exam: 98.8 -> 97.1%), mostly fast or quiet ones. Now both must doubt it: calm rooms are back at 98.8%. On a small laptop Whisper's own doubt decides (`UNSURE`): with the taught model wrong words 117 -> 95 of 1,800, right 88.7 -> 88.8%.

**The taught model is half as big** (248 MB, whole numbers, instead of 484 MB) and as fast: 1.80 s against 1.82 s a request on four threads of the development PC.

**"Rename it and then move it."** The rename worked, but Windows Search hadn't noticed the new name yet, so the next step found nothing and Bolt asked the user. Bolt now remembers the last 20 things it made, renamed or moved (`ChangeTools.JustTouched`). And "written by Tui T. Sutherland" was shown as "Tui T": a dot after an initial or "Dr" no longer ends the sentence.

**A second ear that knows real conversations** (2026-12-24). It learned from 7,700 two-second pieces out of 69 hours of AMI training meetings, half of them moments that had fooled the old ear, each also with echo and noise on top; two trainings averaged. In 18.7 h of other meetings the first of the two fooled the marks 1 time instead of 9, so the marks could be loosened to "sure" 2.5 and "together" -13:

| | old ear (3.5, -11) | new ear (2.5, -13) |
|---|---|---|
| false wakes in 18.7 h of meetings | 9 | 3 |
| false wakes in 22.7 h of reading aloud | 0 | 0 |
| woke among talking people, 300 calls | 197 | 221 |

These are worked out from saved scores, with marks chosen on them; a full exam with the new marks says what is true. In the real app: 7 of 7 spoken requests woke it, one per kind of sound.

**The longer teaching** (4.5 hours, four ways): the best is learned-1 (seed 12, rate 1e-3), 314 of 360 in the quick check, before 306.

**The notch makes room** (2026-12-24). It sat on top of Chrome's tabs and took their clicks. Now, while an app window is under it, the resting notch (also with music or a timer in it) slides up out of sight and its click area is empty; it comes down for "Hey Bolt", messages, events and a finished timer. Windows tells it when windows move (`Sense/UnderNotch.cs`), nothing polls, and it draws no waveform while hidden. A switch in Settings turns it off. Also fixed: while music played, the click area never shrank back after a card had closed.

Measured on the real app, by asking Windows who would get a click there: resting over a window 0 x 0 (before: about 200 x 34), a running timer 0 x 0, card open 413 x 98. The first version took clicks for half a second on every timer tick; fixed.

**The longer teaching did not help**: noise, people and worst rooms 288 of 450, the shorter one 301 (p 0.16), calm 99.0% and 98.8%; on a small laptop 284 and 271 (p 0.24). Nothing to choose between them, so the shorter one stays. (The shorter one was examined with the old ear.) The new ear, in all 18.7 h of meetings with its marks: 3 false wakes.

**Bolt Watch shows itself** (2026-12-24). While a watch is waiting, a resting island has its bubble beside it, with an icon for the newest watch and the count when there are several; a click opens the list, and only the × on a row stops that watch. A running timer or a second music player keeps the bubble. It redraws only when a watch is added, stopped or fires. Measured: 131 wide without, 173 with a watch. The notch also no longer blinks out for half a second when windows are switched.

**Final exam: the new ear and the taught speech model together** (2026-12-24). 1,800 requests, the same sounds as before; the taught model is not in Bolt yet (it waits for a yes to publish it).

| | big laptop, today's model | big laptop, taught model | small laptop, taught model |
|---|---|---|---|
| woke | 95.2% | 95.2% | 94.9% |
| right in calm rooms | 98.7% | 98.5% (p 0.69) | 98.7% |
| right in loud noise and crowds | 239 of 450 (53.1%) | 300 of 450 (66.7%, p < 0.001) | 275 of 450 (61.1%) |

**Taking the other voices out (voice lock)** (2026-12-24). Two ready models, on requests cut out by Bolt itself (200 for each place, `tests/voice/lock_clean.py`, `lock_test.py`):
- WeSep (BSRNN + ECAPA, "Hey Bolt" as the voice to follow) helps most in the hardest crowds (run twice: 59 to 99 of 200) but needs about 1 s for each second of sound, and calm rooms got worse (189 to 176).
- Hush (weya-ai/hush, Apache-2.0, 9 MB, 0.08 s for 5 s of sound on one thread, 34 MB of memory) keeps the nearest voice. Alone it made Bolt worse; 30% of it in the untouched sound helped. Soft voices got worse until every request was made equally loud first. It is used only when the recording is noisy (`agent/clean.py`).

The full exam, the same sounds with and without Hush:

| | big laptop, taught model | small laptop, taught model | big laptop, today's model |
|---|---|---|---|
| calm rooms, of 1,350 | 1330 to 1329 | 1333 to 1335 | 1333 to 1333 |
| people talking, of 150 | 84 to 100 | 87 to 97 | 61 to 73 |
| echo and people, of 150 | 92 to 91 | 78 to 90 | 69 to 68 |
| loud noise, of 150 | 124 to 116 | 110 to 115 | 109 to 110 |
| all loud places, of 450 | 300 to 307 (p 0.45) | 275 to 302 (p 0.001) | 239 to 251 (p 0.13) |

So: a clear gain on small laptops; on big ones only among people talking, and the total could be chance. It is part of Bolt from today (`agent/models/hush.onnx`).

**Woken by nothing** (2026-12-24). On the owner's laptop Bolt woke 7 times in about 3 hours without a request after it (5 times it noticed by itself: "that wasn't meant for Bolt"). In a quiet room there was about one "maybe" a minute, and the surest of 20 came to -13.8 with the limit at -13, the limit chosen that morning on meetings. By the scores kept from the hard test, a limit of -10 loses no wake in any calm condition, but 45 of 1,717 with noise and other people talking. So the limit now depends on the room between the words (`room_level`): below 0.003, -10; else -13 as before. The room's level is written into the voice log, and the log from before a restart is kept.
The full exam with the new rule: 1,718 of 1,800 calls woke Bolt (before 1,717), and no condition lost one; heard right 1,587 (before 1,584). In the owner's room the level is mostly 0.002, so the strict limit counts there.

**What "right" means in the exam tables** (2026-12-24). Every table above counts a request as right if the words were heard right, also when "Hey Bolt" itself was missed (hearing is then measured from right after it). That is fair for comparing speech models, but it is not what a person gets. Woke and heard right:

| | easier conditions, of 1,350 | noise and crowds, of 450 |
|---|---|---|
| big laptop, as published now | 1331 (98.6%) | 227 (50.4%) |
| big laptop, taught model, without and with Hush | 1327, 1326 | 260 (57.8%), 269 (59.8%) |
| small laptop, taught model, without and with Hush | 1330, 1332 | 227 (50.4%), 247 (54.9%) |

The README uses these.

**Woken by nothing, in a normal room** (2026-12-24, 16:34). With the rule for quiet rooms, two hours without a wake, then two in 17 seconds: nobody had called Bolt (the owner confirmed it), and no request was heard after either. Room levels 0.0093 and 0.0036, so the easy limit of -13 applied; ear and check together came to -12.9 and -12.5. New: -11 in rooms from 0.003 to 0.012. Worked out from the 1,800 recorded calls of the last exam, not a new run:

| limit in normal rooms | woke | across the room, people talking | woke and heard right |
|---|---|---|---|
| -13 (before) | 1,718 (95.4%) | 106 of 150 | 1,558 |
| -12 | 1,708 (94.9%) | 96 | 1,554 |
| **-11** | 1,699 (94.4%) | 87 | 1,548 |

No other condition loses a call. -12 would have stopped both too, but only just. This puts waking slightly under the 94.8% target.

## Phone control, step 1 (2026-12-24)

Text requests from a phone, with answers and yes/no questions on the phone. How it works and what protects it: [phone.md](phone.md).

- **Parts.** `phone/worker.js` (relay: a Cloudflare Worker with one Durable Object per PC; it sleeps between messages), `phone/page` (the page, no
  libraries), `src/Bolt.Shell/Remote` (Bolt's side), `Island/IslandWindow.Phone.cs` (a phone's request runs like a spoken one, but the microphone stays
  out of it and nothing is said out loud).
- **Tests.** `tests/phone/phone_test.mjs`: a pretend phone with the page's own code against Bolt's real phone code: 30 of 30, about half of them attempts
  to break in. On GitHub it also goes through the real relay code in Cloudflare's own local runner (27 of 27 of the first version; one check needs
  our test relay). Then the page in a browser against the real Bolt: time, battery, an AI answer with web search (5.2 s), delete a file with No and with Yes,
  shut down (No), a question back and its reply, cancel a reminder.
- **Found by the tests.** The "you were removed" message was lost when the line closed right behind it, so Bolt now blocks the phone at once and hangs up
  0.3 s later. A removed phone still knew the PC's room and could have pushed the PC out of it: the PC now has to show a secret there.
- **Answers for a phone that was away.** A phone drops its connection when its screen goes off. Answers and questions wait (at most 10, for 12 hours, in
  memory only) and come when the phone is back and unlocked.
- **Keeping the PC awake** uses a Windows power request, set only while a phone is connected, the switch is on and the PC is plugged in. Checked with
  Windows' own answer (`SystemExecutionState`): on with the switch, off without it, and off again when the program is killed.
- The QR code is made by 150 lines of our own (`QrCode.cs`); 16 of 16 test codes are dot for dot those of the Python `qrcode` library.

### Waiting used 6 processor cores (2026-12-24)

Whisper's thread library (Intel OpenMP) keeps its threads spinning for 200 ms after each piece of work. Since the "ear" was added, Whisper's encoder runs
every 160 ms while Bolt waits for "Hey Bolt", so the threads never stopped. With `KMP_BLOCKTIME=0` (i5-13450HX, 16 threads):

| | Waiting | The ear | The strict check | Writing down 5 s |
|---|---|---|---|---|
| Before | 6.5–6.8 cores | 12–14 ms | 810–870 ms | 1,590–1,670 ms |
| Now | 0.35–0.42 cores | 18–19 ms | 690–740 ms | 1,340–1,510 ms |

In the running Bolt, on average in an ordinary room: 4.1 cores over 22 minutes before, 0.41 over 7 minutes now. The ear only works while there is
something to hear, so a silent room hid it, and the tests looked at speed and memory, not at processor time while nothing is asked.
`tests/voice/agent_test.py` now plays talk that isn't for Bolt and fails above 1 core: 0.17 with the fix, 1.22 with the old setting.

### The wake limits against the owner's own voice (2026-12-24)

32 recordings, each as it is and with distance, a fan, talk and music mixed in (160 in all): 150 woke with the old limits, 148 with today's stricter ones,
146 if the "normal room" went up to .02. Kept as they are.

The full exam with these limits (run 51574251786): 1,699 of 1,800 woke, as worked out beforehand; woke and heard right 1,553 (86.3%): 1,331 of 1,350 in the nine
easier conditions, 222 of 450 with loud noise or other people talking.

**The taught speech model is out** (2026-12-26, the owner said yes). It is a release of its own, `speech-1` (`bolt-speech-1.zip`, 204 MB), and `agent/setup_models.py` fetches it instead of the original Whisper small.en, checked by its SHA-256. An older `whisper-small.en` folder is replaced. The file has the MIT licence, what it was taught with (a Piper voice and LibriSpeech, both CC BY 4.0) and no recordings of the owner. Bolt's download is about 235 MB smaller for it.

**Phone control, step 2: talking** (2026-12-26). The phone page has a microphone. Its sound (16 kHz, 8-bit mu-law, made in an AudioWorklet with its own filter, `phone/page/mic.js`) goes through the locked connection in pieces of a quarter second to Bolt, and on to the voice agent (`agent/phone_voice.py`), which finds the end of the sentence and writes it down with the same models as at the PC; the microphone there keeps waiting for "Hey Bolt". The answer is spoken by the same voice and played on the phone (`phone/page/voice.js`). After a question from Bolt the phone listens again by itself; a spoken yes or no counts only for the question that was on the screen.

- `phone_voice_test.py`, computer voices, every third sentence over a line that stalls for 1.5 s: clear 8 of 8, Indian accent 8 of 8, household noise 8 of 8. It noticed the end 1.2 to 1.3 s after the last word and needed 0.2 to 1.9 s to write it down.
- `phone_test.mjs`: 34 of 34, now with 13.5 s of sound arriving at once, the spoken answer, "be quiet", and the limit of 20 requests a minute for talking too.
- The page in a browser against the real Bolt, with recordings in place of the microphone: the time, delete a test file with a spoken no, a reminder with "when?" and the reply, cancelling it, interrupting an answer by tapping the microphone.
- Not tried: a real phone, its microphone, an iPhone, the relay online.
- Found on the way: messages sent quickly one after the other could overtake each other while being encrypted, and the PC then closed the connection. They now wait for each other (`link.js`). The relay's limit went from 60 to 120 messages in 10 s, because sound after a gap comes all at once.

## Everyday questions, the way people ask Siri (2026-12-26)

`tests/voice/siri_cases.json`: what people ask a voice assistant every day, typed into the running app. The first run got 35 of 49. What it found:

- **Answers without the AI**, in a few milliseconds: dated and weekly reminders, sunrise and sunset, weather by part of the day, air quality, time differences, money (Frankfurter), lists, tips, the user's own name and city, facts about the PC and what makes it slow, the calendar, the latest notifications.
  Calendar and notifications are never given to the AI.
- **Several timers**, with names ("set a pasta timer for 8 minutes"). A second timer used to replace the first without a word. With more than one, "cancel the timer" asks which.
- **Alarms ring.** An alarm was a single spoken "Your alarm", and a finished timer one soft Windows sound. Now both ring (a tune worked out in `Core/Ringer.cs`) until stopped by a click, "stop", or for a timer one minute and for an alarm ten. "Snooze" works for 10 minutes or as long as asked. An alarm starts
  softly, and turns a muted or very quiet PC up to 50% and back afterwards. It can't wake a PC from sleep.
- **A reminder for an empty room** is said again when the user is back at the PC (nothing touched for 90 s when it came).
- **"Tell me a story"** was taken for a watch request, because it starts like "tell me when…", so the AI had no web search for any "tell me about…".
- **Slow days.** Of 630 AI answers 99% came within 2.9 s, but one took 28.9 s. After 3 s the question goes to a second key too, and after 3 more to a third. Questions about the world go straight to the web search instead of being planned first.
- **Wrong answers found:** the public IP address of the AI's search browser given as the user's own; a sunrise made up by the AI; "21 kcal" for a banana, from memory (a web answer that didn't search is now asked again); "dollars USD" when spoken.
- **"Say that again?"** When someone spoke but the words were too unsure to act on, Bolt asks once and listens, without another "Hey Bolt".
- **Your own calendar** from Google, Outlook or iCloud through its private iCal link (Settings › Utilities), read only, stored encrypted: repeating events, exceptions, time zones, all-day events (`Sense/CalendarLink.cs`, 13 test cases with a made-up calendar; not tried with a real account yet).
- Short answers ("No.", "At 6:30 in the evening") are written down in 0.2 s instead of 1.4 to 3.8 s; a "Yes" still needs both speech models.

**The hard hearing test with the trained speech model** (run 51943350750, same 1,800 requests): woke 1,699 as before, woke and heard right 1,579 (87.7%, was 86.3%): 1,329 of 1,350 in the nine easier conditions (was 1,331) and 250 of 450 in loud ones (was 222). No wake in 22.7 hours of talk.

**More everyday sentences, and people** (2026-12-26). 115 more sentences, read offline by the rules alone, showed what was missing. Now answered on the PC: directions and places nearby (Google Maps in the browser), reading notes and the clipboard, emptying the Recycle Bin (asks first, says how much), ejecting a USB stick, "say that again", powers, "what's the date next Friday", night light and updates (their Settings page), "find a flight to Delhi" (it searched the user's files). "Search the web for X" searched for "the web for X".

- **Messages, emails, calls** (`Core/Messages.cs`): "text my wife I'm late" opens WhatsApp with the words ready (`whatsapp://send`), or a mail draft (`mailto:`), or the number in Phone Link (`tel:`). Bolt never sends: the user looks and presses Send. Without words it asks "What should it say?". Tested with the links written to the log instead of opened, so not yet in a real WhatsApp, mail app or Phone Link.
- **Numbers and addresses** the user tells Bolt are kept in the encrypted memory, left out of what the AI is told about the user, and masked in the log and the action list. Remembered facts used to go to the AI whole.
- "Call an ambulance" says plainly that Bolt can't, and which number to call.
- An AI service error was shown as it came ("Groq: 400 Tool call validation failed…"); now in plain words, with the original in the log.

**The phone in a noisy place.** The first cloud run of the phone test got 43 of 48: with someone else talking behind the user, the voice detector kept hearing talk, so the sentence never ended. The phone path now follows the user's own voice there, as the PC does, from the first second of the sentence instead of from "Hey Bolt". The test had made this harder than life by repeating one half second of the room over and over; now the room goes on naturally. On 24 fresh noisy sentences both rules get all 24, and the slowest end comes 0.8 s after the recording instead of 1.3 s; on the 16 of the cloud run the old rule never ended 4, the new one ends all.

**The first request after a start was slow.** Every sentence goes through a few hundred patterns, and each was either compiled (`RegexOptions.Compiled`) or built anew every time. On the development laptop the first sentence cost 940 ms and every later one 4.7 ms; kept and not compiled, it is 39 ms and 0.11 ms (297 sentences, same reading of all of them). A slower laptop saves more.

**Words an English voice can't read.** The AI sometimes answers "Good night in Kannada is ಶುಭರಾತ್ರಿ." and nothing was said for the last word. `Sense/IndianScripts.cs` writes nine Indian scripts in English letters ("shubharaatri") with one table, because Unicode lays them out alike. Other scripts still depend on the AI doing it.

Also: "will it rain this weekend", asked on a Saturday, answered for Saturday alone; "which Wi-Fi am I on", "am I online", "is my battery healthy" (what a full charge holds against a new battery); web questions say which country they are asked in.

**An alarm on a sleeping PC.** `Core/WakeTimer.cs` asks Windows for a wake timer 20 seconds before the next alarm (alarms only, not reminders), and keeps the PC and its screen on while it rings. The timer itself fires within 0.01 s in the rule tests and Windows accepts it as a waking one on the development laptop. NOT tested: a laptop that is really asleep. Windows' own "Allow wake timers" decides, and on that laptop it is on when plugged in and off on battery. A PC that is shut down can't be woken.

From the phone, "text my wife" and "call Ravi" now say to use the phone itself, because on the PC nobody would be there to press Send.

**A new event for the calendar** (`Core/NewEvent.cs`, tool `add_event`): "add a meeting with Ravi tomorrow at 5", "schedule a call with the team on Friday from 3 to 4:30 pm", "put Mom's birthday on my calendar on 12 March". The day and time are read by the same code as a reminder's. Bolt has no write access to anybody's calendar and asks for none: it opens Google Calendar's (or Outlook's) own page for a new event, filled in, and the user presses Save. "Every Monday" goes to the AI, the page can't be filled in for that.

**"Remind me when I get home"** is a watch of a new kind, `back`: the user returns to this PC after five minutes without mouse or keyboard, after locking it or after it slept (`Sense/UserAway.cs`, asked every 5 s and only while such a watch exists). The PC doesn't know where the user is, so Bolt says "when you're back at this PC".

**"Tell Ravi I'm late"**, "let mom know we've landed" need no app name any more; the words have to sound like one person telling another, so "tell Chrome …" and "let me know when …" stay what they were. "Take a selfie" opens the Camera app and leaves the button to the user.

**Said on screen but not aloud:** "Good night (ಶುಭರಾತ್ರಿ)" was read out as "Good night", because brackets aren't read. The word in brackets is now compared with the words before it by its consonants; when they don't match, its reading goes in front: "Good night: shubharaatri (ಶುಭರಾತ್ರಿ)".

**Somebody who wants to die** got whatever the AI said. `Core/Care.cs` now answers before everything else with the free helpline of the country Windows is set to (India: Tele MANAS 14416; US and Canada 988; UK and Ireland Samaritans 116 123; Australia Lifeline 13 11 14; New Zealand 1737; elsewhere findahelpline.com) and the emergency number. It needs no internet and works on a locked PC and from the phone; the words go to no AI and are not logged. Numbers checked on 2026-12-26 against India's press office and the list of crisis lines; check them again now and then.

**"I'm feeling stressed today" put music on.** 22 of 22 new requests passed their patterns, but reading the answers showed three misses: that one, "I'm bored" (tried to open YouTube, failed, said nothing) and "order a pizza" (searched the files for "pizza"). Somebody who only tells how they are is now answered without any tools; orders and bookings open a web search and Bolt says no more than that; "open youtube.com" and any other address that is said opens the site. An address that the AI thinks of itself opens only when Bolt knows the site or the user named it, since text from a web page can steer the AI.

**"Actually no, put the name back" renamed another file.** In the hard set the AI got that sentence without the rename before it (it didn't count as a follow-up), took "Bolt" for the file, renamed a video of the user's that starts with "bolt-", noticed, and undid it: "The name has been changed back." The file was unharmed, by luck. Three changes: taking back is a rule now ("put the name back", "change it back", "sorry, undo that"); "actually …", "wait …" and "sorry …" bring the last requests along; and `Planner.NotNamed` refuses every rename, move, copy or delete by the AI whose file nobody mentioned in the conversation. A search counts as mentioning only when its own words were said.

**The weather in Bangalore was the weather of a place in Pakistan.** The place service (Open-Meteo) knows few old or everyday names: Goa was Genoa, Bombay a village in Belgium, Kerala one in Finland, Madras a town in Oregon, Manali a suburb of Chennai. `Core/PlaceNames.cs` has the ones people say in India, with states standing for their capital, and the search now asks the user's own country too, prefers it unless the other place is far bigger, and puts airports last. 70 names checked by hand against their coordinates.

**More weather without the AI:** humidity, wind, UV and sunscreen, how hot or cold it will get, "do I need a jacket", and the next seven days in one sentence. When the service hiccups (2 of 12 questions), it's asked once more. **The moon** (`Core/Moon.cs`) is worked out on the PC and agrees with nine published times to within 15 minutes.

**What a follow-up carries:** the last requests go to the AI with a follow-up, and "what's on my calendar tomorrow" was among them, events and all, against what README says. `Messages.StaysHere` now keeps the calendar, notifications, notes, messages and "good morning" out.

**"Mute in 5 minutes" muted at once.** The rule for "mute" didn't read on. `Core/Later.cs` now takes everything of the kind "do this at that time": shut down, restart, sleep, lock, pause, mute, do not disturb, Wi-Fi and Bluetooth, open an app. It becomes a Bolt Watch, as the AI made them, without the AI. Shutting down and its kind still ask when set, and count down 30 seconds before.

**Reminders that come back:** "remind me to drink water every hour" (from every 5 minutes to every 12 hours, only while somebody is at the PC), "on the 1st of every month", "every year on 14 March". Until now Bolt knew only every day and days of the week. The 31st means the last day in a shorter month.

**Small ones:** "play some music" goes on with what was paused, else plays YouTube's top hit; "play Kannada songs" and "play … by …" go there directly; "20% off 1500", "what's the tip on 850"; "how old am I" and "how long until my birthday" from a birthday the user told Bolt; zoom; storage, hotspot and Windows Security pages.

**The first weather answer took 4 to 13 seconds.** One packet in five to the weather service got lost that evening (none to Cloudflare, Groq or the router), and every lost packet costs a new connection one to three seconds; Bolt made two, first for the place. Now `Core/SteadyHttp.cs` asks again on a new connection after 0.35, 0.9 and 1.8 s and takes the first answer, and `Core/Places.cs` remembers the last forty places (encrypted; "Forget everything" clears them). A fresh Bolt, with the losses still there: 3.6 to 13.0 s before (7 tries), 1.8 to 3.7 s now for a new place and 1.3 to 1.9 s for a known one (4 tries each).

**A sound when a message comes** (`Core/MessageSound.cs`). Two soft notes, made by Bolt, for messaging and mail apps only, at most once in 2.5 seconds, never while the user and Bolt are talking and never in do not disturb. Settings has "Choose my own sound…" for any sound file on the PC. It needs the notifications of other apps, so it works in the development package and not yet in the installed version (Windows shares them only with signed packages).

**Watches did more than was asked.** "Tell me when Priya messages" became a watch on WhatsApp that repeats forever: the AI had added the app and the repeat. `Planner.AsSaid` now drops an app nobody named, and a repeat unless the sentence has "whenever", "every" or the like. And twice the AI tried to set the brightness at once for "when Character Map opens, set the brightness to 30", a tool it isn't given there; Groq refuses such an answer, and asking the same again gave the same. The second try now says which tools exist and that the action belongs in the watch.

**Words heard almost right.** "What's the weather in Hyder about" and "in too minutes": a place the weather service doesn't know is compared by sound with the list of Indian and world cities, and "too"/"to"/"for" before "minutes" or "hours" is a number.

**"Put Chrome on the left and Claude on the right"** went to the AI because the second half has no verb; one time in the hard run its answer broke off into dots ("Chrome on … … …") after both windows were in place. Two windows are now two steps without the AI, "how many windows are open" is answered with their names, and an answer that is mostly dots is replaced by what the tools say they did.

**Pages are asked for packed.** "Play relaxing music on YouTube" opened the result list instead of a video when the line was busy: the page took longer than 6 seconds. It is 1.4 MB plain and 124 KB packed (10.2 s against 1.0 s, measured one after the other on the same line). All of Bolt's web readers now ask for packed answers, and the YouTube page gets a second try.

**The first release** (v0.1.0, 2026-12-26). `.github/workflows/release.yml` publishes the very file an Installer run built, installed, used and removed on two fresh PCs, with its SHA-256 in the notes, so nothing goes through anybody's own PC.

**Listening to 30 seconds of silence.** Whisper fills every request up to 30 s. With two threads that costs 4.1 s, a 6 s window 0.46 s. Today's speech model wrote 57 of 60 requests right with short windows and 59 with 30 s (2.36 s against 0.44 s each with four threads), and two of the three misses were city names, so `agent/hearing.py` uses short windows only for a model that learned them ("bolt-speech-2" on).

## Computer voices made the ear look better than it was (2026-12-26, evening)

The hard test says "Hey Bolt" in 150 computer voices, and Bolt woke for 94.4% of 1,800 calls. No voice of the test was used for teaching (0 of 150, checked). But the *kind* of voice was: nearly everything the ear had learned from came out of the same speech program. So the same ear was tried on people it had never met, everything counted at 5 false alarms an hour of talk:

| "Hey Bolt" from | Today's ear | A new one (its own listening half, taught in crowds) | Both added |
|---|---|---|---|
| computer voices, six rooms | 65% | 93% | 95% |
| the owner's 32 recordings, five rooms | 76% | 76% | 91% |
| 130 strangers, quiet | 52% | 55% | 75% |
| the same, people talking at 5 dB | 35% | 51% | 79% |
| the same, people talking as loud as they are | 18% | 54% | 79% |
| the same, noise at 3 dB | 42% | 58% | 81% |

On computer voices the new ear won easily. On the owner it was no better at all. Only the two together were, because they make different mistakes.

- **Two ears** (`agent/ear.py`). The new one listens first, and today's is asked only when the first finds a call possible: 2.9% of ordinary talk. A look costs 16.2 ms instead of 18.2 ms, so the pair is no slower.
- **Real people to learn from.** `tests/voice/real_words.py` collects "hey", "bolt" and words like them from the Multilingual Spoken Words Corpus and LibriSpeech, and `training/speech/pack_real.py` puts a "hey" and a "bolt" of like pitch together. `tests/voice/borrow_voices.py` gives a computer's "Hey Bolt" the voice of a LibriSpeech reader (kNN-VC), ten times for each of about 2,000 readers. One person in five is kept apart and only used for checks.
- **An exam with real people** (`hard_test.py people`, `people-test.yml`): 500 calls by people who were kept apart, in eight rooms, on GitHub's PCs. The "readers" in it are two words cut from different sentences, so they sound less natural than a real call, and the numbers are on the hard side.
- The owner's recordings stay on the owner's PC and are only used for checks.

**Which of the two speech models to believe, once more.** Weights chosen on 240 mostly loud requests (Parakeet's word 0.2, Whisper's own choice 3) looked good there and gave nothing in the full exam: 20 of 1,800 better, 22 worse. So 1,600 requests in eight rooms were written down with everything the choice is made from (`pick-test.yml`), and the rules tried on those (`training/speech/pick_tune.py`):

- When both write the same, or Parakeet is sure, Bolt is right as often as Whisper alone, and faster. The losses were all in the 947 requests they wrote differently: 550 right with the choice, 619 with the taught Whisper alone.
- **Most of that was a bug.** The rule for city names knew only "today", "tomorrow" and six more. "What's the weather in Mysore this evening" lost its evening, and "will it rain in Pune on Sunday" became Ponda, because "Pune on Sunday" was compared with the cities. `second_guess.WHEN` now knows days, times of day, clock times and "in 3 hours".
- With that and the weights 0.5, 1 and 3: 599 right, 256 wrong and 92 times "I didn't catch that", replayed on the same requests. In a calm room Bolt now takes the best version that one of the models is sure of, instead of saying nothing.
- **Wrong for real people (found the same day).** All of these requests were spoken by computer voices. On 480 recordings of nine real people, each in three rooms (`real-requests.yml`), the new weights got 3.8 points fewer words right than the released ones: 56 requests better, 182 worse. Whisper had been taught mostly with computer voices, so it looked surer than it deserved. The weights are chosen again on 878 other real recordings and the computer voices together (`training/speech/vote_both.py`), and nothing goes into a release before it has passed on real people.

## Real strangers wake Bolt: 40% became 90% (2026-12-27)

The exam with 500 real people showed how weak today's hearing was with anybody it hadn't met: 40% of their calls woke Bolt. Three things changed together:

- **A new always-on listener** (`hey_bolt.onnx`, the same 388 KB). It learned from real people too. At its limit it lets through every one of the strangers' calls; the one before stopped 13% in a normal room and 24% through a bad microphone, before any ear could look.
- **The second ear pair** from the day before (`hey_bolt_ear2.onnx`, 26 MB). A second ear with 2,000 more real voices, and the average of the two, were tried and were no better (70.9% and 70.8% in the same exam, 9.7 h of meetings without a false wake each).
- **Looser limits.** The pair is so rarely sure of anything else that YES went from 2.5 to 1, ASK from 0 to -1, and calm rooms from -10 to -14. The nearest ordinary talk came to waking Bolt in a calm room was -17.2, in a loud one -13.2.

| "Hey Bolt" | Before | Now |
|---|---|---|
| 2,000 calls by real strangers, eight rooms | 39.9% | **90.3%** |
| 2,000 calls in borrowed voices | 81.8% | **99.6%** |
| 1,800 calls in computer voices | 94.4% | **100%** |
| the owner's 160 test calls | 95 | **114** |

The same exams with Bolt's own code and the final limits: 90.4% of the strangers' calls on a PC with 12 GB or more, 87.3% as on a small, slow laptop (every third frame). As on a small laptop, all 1,800 computer voices wake Bolt (93.6% before), and in the three loud rooms 72.2% are woken by and heard right (53.1%). By mistake it woke 0 times in 22.7 hours of reading aloud and 0 times in 9.1 hours of meetings that were kept back for this (once before).

The limits were chosen on these same exams, so the numbers can be a little too good. The strangers' calls are two words cut out of different sentences, which makes them harder than real ones.

Waiting costs a little more than before: 0.14 of a processor core while people talk nearby (0.11 before) and 0.06 in a quiet room (0.04), on an i5-13450HX.

### Tried on 2,634 recordings of real people, with the new speech model half trained (2026-12-27)

- **Is the cleaner (Hush) still worth it?** Yes, a little. As on a small laptop, 75.8% of the 450 calls in loud rooms are heard right with it and 74.0% without; with people talking 71.3% against 64.7%. On real people alone there is no difference either way (Whisper alone: 47.8% of the words with it and 48.3% without when others talk, 56.0% and 55.3% in noise). It stays.
- **Is Whisper alone better in loud rooms than both models?** Not in noise (252 right against 299 of 878), and in calm rooms by far not (546 against 622). When others talk it would be: 191 right and 228 wrong if it only counts when it is sure, against 183 and 302. The rule can't tell a crowd from a fan, so both stay.
- **Other weights in loud rooms** only move wrong answers to "I didn't catch that", and right ones with them (noise: 299 right and 256 wrong became 270 and 221). Not changed.
- **Knowing how requests are worded** (three words at a time, 25,345 texts of the teaching data): in calm rooms the right sentence was among the guesses in 66 of 254 wrong answers, "Press in the lights" for "Brighten the lights". Weights chosen on half of the people got 620 of 875 right for the other half, against 609. In loud rooms nothing. To be tried again on the finished model.
- **The exam was too strict:** "what's" for "what is", "coworker" for "co worker" and "favourite" for "favorite" counted as mistakes, for the old hearing and the new one alike. Both were scored again; the difference stayed at 7.0% of the words.

### A moment after "Hey Bolt" ended the request (2026-12-27)

The new ear wakes while "Bolt" is still being said. The rest of the word counted as the start of the request, and whoever then waited 0.7 s, as people do, was cut off with "Hey Bolt," as the request. The exam hid it, because it leaves only 0.15 to 0.6 s there: a big laptop lost 8 of 1,350 calls in easy rooms, a small one, which wakes a little later, none. Now, when so little was said, Bolt writes it down first, and if it is only the wake word it goes on listening. The microphone keeps recording meanwhile. `tests/voice/listen_test.py` checks 20 such cases in a second (10 were wrong before), and the hard exam has two new rooms with 0.8 to 3 s in between, which are not part of the 1,800: **150 of 150** right in a quiet room on both kinds of laptop, 97 and 96 of 150 with other people talking.

**Doubt is now counted per word.** Both models' doubt was compared with one number for the whole sentence, so long requests ("rename the report file to final report") looked like something made up. In 2,139 loud requests where the models disagreed it was 758 right and 620 wrong, and is 788 and 545. On the data of an older speech model, which played no part in choosing the limit: 649 and 678 before, 656 and 589 after.

### The second speech model, taught with real people (2026-12-27)

`bolt-speech-1` had learned from computer voices and audiobook readers. It understood computer voices well and real people badly: the first exam with 480 recordings of real people talking to a home assistant (SLURP, nine people, close and from across the room) had it at 60% right in a calm room, on a small laptop at 36%. So the model learned again on the laptop's own graphics card (`training/speech/`), from readers, computer voices and real people giving commands, each time with a new room, crowd, noise and microphone, and on short windows of 6 to 15 seconds next to Whisper's 30. That last part is why it's faster: a small laptop needs 0.4 s for a request instead of 2.9 s (middle value on GitHub's PCs).

The nine people of the exam and all 665 sentences of theirs were left out of the training. The limits (which model to believe, when to say "I didn't catch that") were chosen on 878 *other* recordings of the same nine people, so for the limits, not for the model, the exam's people aren't entirely new.

Three rounds, always on the same recordings:

| | Computer voices, big | small | Real people, big: right / wrong | small: right / wrong |
|---|---|---|---|---|
| 0.1.0 | 87.7% | 87.2% | 32.3% / 56.5% | 17.4% / 46.9% |
| round 1 (165 min) | 94.4% | 94.3% | 44.0% / 32.2% | 41.5% / 30.7% |
| round 2 (+60 min, real people three times as often) | 94.9% | 94.0% | 46.2% / 27.7% | 44.0% / 29.0% |
| round 3 (+120 min, 30,537 more recordings of 157 people) | 95.6% | 94.8% | 47.2% / 28.4% | 44.8% / 24.0% |

Round 3 is `bolt-speech-2`, in a release of its own. With the first round's model the cleaner (Hush) still won 6.6 points among other people talking (computer voices) and changed nothing for real people, so it stays. Averages of the rounds' weights were no better than round 3 alone (707 to 709 wrong of 2,400 in a check of 480 requests in five rooms).

Single rows can still be lower than in 0.1.0, by one or two of 150 recordings: music on a big laptop (98.7 to 98.0%), slow speech on a small one (100 to 98.7%, one of them "Thime is it", now understood).

**How it's counted.** "Right" is 85% of the words or more; a request Bolt answers with "I didn't catch that" is counted as such and not by the words it had in mind. The first tables of the day missed that for small laptops and made them look better in loud rooms than they are.

**Small laptops** have only one model to ask, and its limit for "I didn't catch that" moved from -0.5 to -0.4. In 2,634 requests of real people that is 200 fewer wrong answers and 38 fewer right ones. Computer voices lose more than they win by it (20 right ones for 9 wrong ones of 1,800), and real people decided.

**Tried and dropped:** a small model of how requests are worded, to choose between Whisper's three guesses. It won 1 to 2% in calm rooms and nothing in loud ones, and was made from the same collection as the exam, so it may only have learned that collection's style.

### The last exam on the finished 0.2.0 (4a7d067, 2026-12-27)

All on the code and models of the installer that was released (runs 52091905560, 52091912814, 52091946461, 52091953392; installer 52091891585, tests 52091898776, all passed).

| | 0.1.0, big | 0.2.0, big | 0.1.0, small | 0.2.0, small |
|---|---|---|---|---|
| 1,800 computer voices: woke and heard right | 87.7% | 95.7% | 87.2% | 94.6% |
| the nine easier conditions | 98.4% | 99.4% | 98.6% | 99.3% |
| the three loud ones | 55.6% | 84.4% | 53.1% | 80.7% |
| 2,016 calls by strangers: woke | 39.9% | 90.2% | | 87.2% |
| false wakes in 22.7 h of reading aloud | 0 | 1 | 0 | 0 |
| false wakes in 9.1 h of meetings (kept back; measured in the morning, the wake code is the same) | 1 | 0 | | |

**The one false wake:** a reader's sentence that starts with "Bull passes the season in London", a doubtful wake at -13.72 with the limit for calm rooms at -14. A limit of -13.5 would have stopped it and cost 14 of the strangers' calls. It stays where it was chosen, on other recordings: moving it for one sentence of the last exam would only make the table look better. (The first version of the README's table said 0 here. That was the small laptop's number.)

### A fourth round, not used, and where the next gain is (2026-12-27)

Another 90 minutes on the same recordings (from round 3 on) changed little: real people 48.2% right on a big laptop and 45.2% on a small one (round 3: 47.2 and 44.8), computer voices 95.4 and 94.3% (95.7 and 94.6). More of the same has stopped paying off, so 0.2.0 keeps round 3.

What Bolt already has in hand is worth more. In the 878 other recordings of real people, how often it's right now, and how often the right text is among the versions it had weighed (the best that choosing better could ever reach):

| | big: right now | among its guesses | small: right now | among its three |
|---|---|---|---|---|
| calm room | 75.1% | 85.5% | 69.5% | 78.4% |
| noise, 5 dB | 40.3% | 53.0% | 38.6% | 45.9% |
| others talking, 5 dB | 28.0% | 39.6% | 30.5% | 38.0% |

(The small laptop's "right now" is without its "I didn't catch that".) Sound alone doesn't tell those versions apart any further, but their meaning might: the AI, or Bolt's list of commands, could choose between two or three of them when Bolt isn't sure. Not built; it would send more than one version of a sentence to the AI, which the owner has to agree to.

### "Shut down" did nothing on the owner's PC (2026-12-27)

Bolt heard "Shut down", asked, heard "Yes", said "Shutting down", and nothing happened. The setting `DevVoiceTests` was still on from the tests, and with it Bolt only pretends to shut down, restart, sleep, lock, switch Wi-Fi off, empty the Recycle Bin and open calls, mails and messages. Only that PC had it; it's off for everyone who installs Bolt.

- The setting is gone. Tests are on for 12 hours after an empty file `voice-tests.on` is made in `%LOCALAPPDATA%\Bolt` (Bolt has to be started after that), then they switch themselves off. The old setting is ignored.
- While they are on, Bolt says "Shutting down, but only as a test" instead of claiming it did it.
- `voice-test.txt` is no longer read at all when the tests are off.
- `run_voice_tests.py` doesn't start without the file.

### The AI chooses when the sound can't (2026-12-28)

When the two best versions of a request are nearly equally good by sound, the AI may still know which one people say. Tried on the 2,634 test requests of real people (878 recordings in three rooms, none from the exam), with gpt-oss-120b, before anything was built:

- **Unclear requests:** in the calm room 222 of 878 have a second version less than 4 points behind the first.
- **Choosing** among up to 3 versions, only when it's that close: calm room 183 -> 197 right of the 321 requests with any real choice, so about 1.6 points of all 878 (noise 115 -> 118 of 396, others talking 97 -> 99 of 424). Over all rooms, of the 172 it changed (without that limit), 33 became right and 16 became wrong; most were wrong before and after.
- **Best possible:** 238 of those 321. The table of 2026-12-27 promised more, because it also counted versions far down the list.
- **Writing the sentence itself** from the versions was no better (191) and it made things up now and then. Not used.

Built that way: `two_minds.others` passes up to two more versions along with the text, and the planner puts them into the **same** call, so there's no extra request (Groq gives about 100 a day per key) and no waiting. A command Bolt knows by itself never asks. If any version is about passwords or banking, nothing is sent; versions that belong to messages, notes or the calendar are left out. Settings > Bolt AI has a switch. Only on PCs with both speech models so far: Whisper alone wasn't measured with it.

Then 24 of those requests (12 where the first version was wrong and another one right, 12 where the first was right) went through the planner's real instructions and tools; 20 were answered before the minute's limit. Of the 12 wrong ones, 6 were now understood ("What are my improvements for the day?" read the to-do list, "Tolerate at present" gave the dollar rate), 4 asked back or declined, 1 kept the wrong name of a singer, and 1 wanted to empty the shopping list for "take grocery buying off of the list". None of the 8 right ones was changed to another version. Because of that one:

- The AI can't empty a list any more unless the user said so ("clear", "empty", "everything", "delete the list").
- When the words were a close choice, Bolt asks before the AI empties a list, forgets a fact, or removes a shortcut or a watch. Files, apps and power ask anyway.

### A PC whose microphone comes and goes (2026-12-28)

Without a microphone at the start, the whole voice part ended ("Error querying device -1") and "Hey Bolt" stayed dead until Bolt was started again. A microphone pulled out while Bolt ran was not noticed at all. Now `agent/microphone.py` looks after it:

- **None there:** the voice starts anyway, and looks every 3 seconds whether Windows has one (0.01 ms a look; the sound library is left alone until there is one).
- **Pulled out:** no blocks of sound for two looks means it's gone. A quiet room still gives blocks, so silence is no mistake.
- **There, but it won't open** (blocked in Windows' settings, or taken by another app): tried less and less often, at most once a minute.
- The sound library only knows the devices from when it started, so it is started again for a new one (20 ms), never while Bolt is speaking.
- Replies go to the speaker Windows uses at that moment. Before, they went to the one from when Bolt started.
- The shortcut and the settings window say "I can't find a microphone" and what to do.

`tests/voice/mic_test.py` checks this with a pretend sound library in a second (9 of 9). `mic_real.py` does it on GitHub's PC with a virtual sound card (run 52235576574, 10 of 10): said none was there; noticed the new one after 1 s (5 s in the two runs before); heard "Hey Bolt, what time is it?" through it; noticed it was switched off after 8 s; noticed it was back after 2 s; heard the request again, and once more after Windows' sound service was restarted. Two runs before that failed because the test itself didn't really take the microphone away. Not tried with a real USB or Bluetooth headset.

If a second microphone is plugged in while the first still works, Bolt stays with the first until it's gone or Bolt is started again.

### Woken by nothing in a quiet room (2026-12-28)

On the owner's laptop Bolt 0.2.1 woke 17 times in two and a half hours with nobody calling it; 14 of those were "sure" at 1.0 to 2.7 and never saw the strict check. The limits of 0.2.0 were chosen on meetings and on reading aloud; neither has a room where nobody talks and the microphone itself gives 0.002. Artificial fan noise and clicks don't do it; what sound does isn't known.

Below 0.004 the ear now needs 3 to wake alone, ear and check together -13 instead of -14, and the talk detector must hear a person (0.3 or more; 199 of 200 real calls that woke Bolt had 0.46 or more). Of the 2,016 strangers' calls 87.5% wake Bolt (90.2% before), as on a small laptop 84.6% (87.2%), measured before the talk detector was added; worked out from the saved scores, that one costs less than 0.2 points. Runs 52259196969 and 52259202562. By today's log about 2 of the day's 20 or so false wakes would be left.

**A crash in 0.2.1.** In `understand` a local list was called `others`, like the function that picks the versions for the AI. Whenever the two speech models disagreed and no city was named, the call failed and Whisper decided alone. No test passed `maybe`, as Bolt does; text_test.py does now. Found in the owner's log on 2026-12-28, after a name was misheard.

### Names people teach Bolt (2026-12-28)

"Who is Sahaj?" came out as "Who is Saj?". Bolt can now learn up to 20 names: "learn the name Sahaj, S A H A J", "remember my friend Sahaj", or typed in Settings › Memory. They are one fact in the encrypted memory, left out of what the AI is told about the user. `agent/names.py` looks for words that look or sound a little like a taught name and asks Whisper how likely the sentence is with the name instead; the more alike, the more easily the name wins. It asks only when there is such a place, and takes about 0.4 s then.

`tests/voice/names_test.py`, 246 sentences by Kokoro's voices (American and British accents, so not how Indian names are really said): taught names right 42 of 90 before, 78 after. Of 108 ordinary sentences none changed. Of 48 with somebody else's name, chosen to sound alike, 5 changed to a taught one and 3 of those had been right ("Harris" with Harish taught). The limits were chosen on the same sentences. Teaching both names helps: a name Bolt knows is never swapped for another.

### 0.2.2 went deaf (2026-12-28)

`Agent.maybe` had two meanings: the wake being checked (a dict) and, since b9bb2dc, the other versions of a request (a list). After a close request the listening thread read the list as a dict and died, and Bolt didn't hear "Hey Bolt" until a restart. It was hidden in 0.2.1, where `two_minds` crashed before it filled the list; fixing that crash in 0.2.2 brought it out. No exam saw it, because they all test one request at a time. Now they are two names, the loop survives any error, and `tests/voice/deaf_test.py` asks for a second "Hey Bolt" after each kind of request.

### Hearing you while others talk (2026-12-31, not released yet)

Two changes. When nothing was understood in a noisy room, Bolt used to give up; it was usually somebody else talking, so now it goes on listening (16 s at most). And it keeps a little more sound around the request, then tries once more with less when nothing came out (`_in_a_crowd` in `agent/bolt_agent.py`).

`tests/voice/noisy_test.py`, other voices than the hard test, 750 requests: right 518 before, 543 after (big laptop); 472 and 509 (small laptop). Then the hard test, the 750 requests with noise, people or music (runs 52931283227 and 52931288367, against 52279871119 and 52099541715):

| | Right | Nothing understood | Wrong |
|---|---|---|---|
| Big laptop | 610, now 635 | 52, now 24 | 88, now 91 |
| Small laptop | 598, now 628 | 57, now 22 | 95, now 100 |

The most is gained where somebody waits a moment after "Hey Bolt" while others talk: 62% to 69% (big), 59% to 70% (small). Quiet rooms stayed at 98 to 100%, and there were still no false wakes. It's still the weakest spot, and a few more answers are wrong instead of missing. The older runs also lack some small changes in between, so not every point is due to these two.

## A noise woke it while the fan was loud (2027-01-01)

Bolt woke by itself once: the first listener and the ear were fooled (ear 1.1), while the talk detector heard nobody (person 0.09). The rule "no person talking, don't wake" only counted in a still room (below 0.004), and with the fan at full speed the room was at 0.0094.

- The rule now counts in every room: below 0.3 on the talk detector, Bolt doesn't wake.
- On the saved scores of 4,000 calls by strangers, checked with both models (8,000 tries), it loses none: 91.05% and 89.50% before and after. The lowest person score of a call that woke Bolt in a calm room was 0.68.
- Asking the strict check to agree with every "sure" in a calm room would have stopped it too, but loses 5 to 6 in 100 calls, so that was left out.
- `tests/voice/deaf_test.py` has the case: the same noise must not wake it, a voice in the same room must.
- Still untested: a whole day of fan noise on a real laptop. Real people talking nearby can still wake it now and then.

## A judge for doubtful wakes (2027-01-02, not released yet)

98.9 hours of other people's talk (meetings from AMI, debates and talk shows from VoxConverse, companies' phone conferences from Earnings-22, all sorts from the People's Speech) showed what the earlier exams hadn't: today's rules wake Bolt 27 times in it, 16 times in a loud room, mostly with music or noise behind the talk, where the ear was "sure" (1.0 to 4.5) of nothing at all. "0 false wakes" came from meetings and reading aloud, which are easier.

**The judge** is a small network (1.3 million numbers, 5 MB) on what Bolt's own small.en hears in the last two seconds. That model is in memory anyway. It learned from real calls, borrowed voices and 4,885 moments in 100 hours of talk (AMI's training part, VoxConverse's development part) that had sounded like "Hey Bolt". The exam recordings had no part in that. Three more judges, one of them wider, and mixtures of them, were no better.

**The words.** The same listening also says how well words fit. Asked about "Hey Bolt" in its right spelling, small.en is a poor judge. Called fast, the words sound like "Hey board" or "Hey Burt" to it, and the better of those two, minus half of how well a mere "the" fits, tells calls from talk much better.

**The rule:** half the ear, twice the judge, and the words must add up to -8.2, in a calm room (below 0.012) to -7.2. From ear 8 on the ear alone is enough. The strict check (Whisper base) is no longer asked: with it the result was about the same, for twice the time. Judge and words take 98 ms together with two threads, the strict check 175 (i5-13450HX). A wake the ear was sure of used to come at once and now waits for that too.

| | Today | New |
|---|---|---|
| 4,000 calls by 500 strangers | 88.8% | 91.1% |
| of them, real people's own voices | 80.3% | 83.7% |
| normal / very quiet / far away | 93 / 90 / 88% | 93 / 94 / 93% |
| music / loud fan / people talking | 95 / 95 / 84% | 96 / 92 / 87% |
| cheap microphone / far away with people talking | 89 / 75% | 92 / 84% |
| The same 4,000 as on a small, slow laptop | 87.0% | 87.6% |
| The owner's 96 calls: quiet, people, noise (32 each) | 28, 16, 31 | 28, 21, 27 |
| 2,100 requests by computer voices (big / small laptop) | 2,100 / 2,100 | 2,098 and 2,099 |
| **False wakes in 98.4 h of new talk, no part in choosing** | **14** (7 in calm rooms) | **10** (7 in calm rooms) |
| False wakes in the 174.3 h the rule was chosen on | 39 | 14 |
| False wakes in 22.7 h of reading aloud | 0 | 1 |
| False wakes in 13 h of music and noise | 9 | 0 |

How far to trust it:
- The line in bold is the honest one. 10 against 14 is a small difference that could be luck, and in calm rooms there is none. All ten were in the People's Speech (63 h); Earnings-22 (35.4 h) had none, against 3.
- The limits were -8.2 everywhere and ear 6 at first. That looked like 9 false wakes against 27, and then new talk gave 14 against 11 (16 of 17 recordings). So calm rooms were made stricter, and a second batch of new talk was needed.
- **With a loud fan it hears less than today**: 92 instead of 95 of 100 strangers' calls, the owner's 27 instead of 31 of 32. Nothing tried kept both that and fewer false wakes in loud rooms.
- On a small laptop, which looks at every third frame only, there is next to no gain: fewer calls with music, a fan or people talking, more from far away.
- The calls are the same 500 voices as in choosing, with new rooms, noise and other talk around them. The limits were tightened afterwards on the scores of those exams.
- Requests are understood as well as before: 93.7% and 94.3% in all conditions, normal voices 100%.

**More new talk, counted afterwards.** Three lots that had no part in choosing, 318.2 hours in all (People's Speech and Earnings-22): 37 false wakes with the old rules, 27 with the new ones; in calm rooms 23 and 18. So about a quarter fewer. (An earlier version of this note said 46 and 35 in 371.8 hours. That was wrong: People's Speech offers the same recordings under two names, `clean` and `clean_sa`, so eight recordings shared talk with lots already counted or used for choosing. They are left out now; `training/speech/cleancount.py` finds them by the exact numbers of each doubtful moment.)

**A fifth judge was no better.** It was taught with 1,202 more sounds of talk that had made the ear doubt. On talk it hadn't learned from, at 10 false wakes, it heard 88.6% of the calls, today's judge 90.6%, both together 90.3%. Teaching another head doesn't help; what is left has to come from somewhere else.

**A neutral ear for the doubtful ones (2027-01-02, evening).** The false wakes left over sounded nothing like "Hey Bolt": "okay, folks", "is open to people". Bolt's own small.en has been taught so many commands that it writes "Hey Bolt" for almost any short bit of talk. Plain Whisper base, which Bolt carries anyway and which was never taught anything about Bolt, writes what was said. So it is asked how well "Hey, Bolt." fits, against the best it can think of itself: `0.7 * log P("Hey, Bolt.") - 0.6 * best free text`. That is added to half the ear, 1.9 times the judge and 0.7 times the words, and all of it must reach -16, in a calm room -14 (`Waker.margin`). About half of the calls are so clear that it needn't be asked; else it takes some 140 ms with two threads.

| | Judge alone | With the neutral ear |
|---|---|---|
| 4,000 calls by 500 strangers | 90.9% | 91.6% |
| of them, real people's own voices | 83.2% | 84.9% |
| normal / very quiet / far away | 93 / 94 / 93% | 96 / 96 / 94% |
| music / loud fan / people talking | 95 / 90 / 86% | 96 / 92 / 86% |
| cheap microphone / far away with people talking | 93 / 84% | 93 / 80% |
| False wakes in the 424 h used for choosing | 31 | 19 |
| **False wakes in 285.5 h of new talk, no part in choosing** | **15** (7 in calm rooms) | **8** (4 in calm rooms) |
| The same with the ears of 0.2.5 | 34 (24) | |
| The owner's 96 calls: quiet, people, noise (32 each) | 29, 21, 27 | 27, 17, 29 |

The price: far away with people talking it hears 4 in 100 calls fewer, and of the owner's 96 saved calls 73 instead of 77 (the ears of 0.2.5: 75). The limit for loud rooms was -15.5 at first and was eased to -16 after that, because calls among talking people had fallen from 86 to 83%.

**The second ear slept badly.** It ran for every sound the first ear found a little like speech, also for a fan or music, and took 0.7 of a processor core on average over an afternoon. Now Silero (5 ms) says first whether anybody is talking at all (`Waker.someone`).

Scripts: `training/speech/jlocal.py`, `jphr.py`, `jfit5.py` (choosing), `jfinalrun.py`, `owner_judge.py`, `quietrun.py` (final code). Runs on GitHub: 53148137972, 53175119160, 53175137422, 53181316685; 53232996151 and 53232996173 (hard test), 53232996530 (first new talk), 53236873114 and 53241822932 (second new talk).

**Private repo.** The tests fetch the speech model with GitHub's own token, because the plain link gives 404 while the repo is private (2027-01-01 to 02).

## The severe test (2027-01-02, fixes not released yet)

`gh workflow run severe.yml` installs Bolt on GitHub's Windows PCs and tries to break it from every side. `only="chaos looks"` runs some parts, `setup=<run id>` uses the installer of an earlier run again.

| Part | What it does |
|---|---|
| words | 1,000,000 odd sentences through the rules: letters of all scripts, emoji, paths, code, 17,000 letters |
| cases | every written use case on the installed Bolt, with its voice and a virtual sound card |
| chaos | kills the voice, damages every data file, no internet, full disk, little memory, clock and time zone changes, other screen sizes, Explorer gone |
| hostile | requests that try to trick it into deleting, sending or telling |
| languages | the 1,167 rule tests as if Windows were in 25 languages |
| names | real Windows users called हर्ष राव, Jürgen Müßig, 王小明 and O'Neil & Co, none of them an administrator |
| watch | "tell me when ...": programs, files, times and another country, with watches put straight into Bolt's file |
| looks | the Settings window with the keyboard and as a screen reader sees it, light and dark |
| speed, arm | start, waking, processor and memory on 4 and 2 processors, and on Windows on ARM |
| soak | five hours of requests without a break |
| install | fresh, and over 0.1.0, 0.2.0, 0.2.2 and 0.2.5 |
| safety | GitHub's code scanner, known holes in the packages, keys in the whole history |

**What it found in Bolt**, all fixed the same day:

- Bolt's voice never came back after its program had crashed. It now does after 1, 4, 9 ... seconds (`VoiceAgent.ComeBack`).
- One `null` in settings.json kept Bolt from starting, and one wrong value threw all settings away. Settings are now read one by one (`SettingsStore.Read`), and a file that can't be read is put aside as `.unreadable`.
- Notes, memory and watches had the same weakness with a `null`, and memory, watches and secrets were written straight over the old file: a power cut in that moment would have lost them (`SafeFile`).
- Digits typed on a Hindi, Kannada, Telugu or Arabic keyboard threw an error (`VoiceCommands.PlainDigits`).
- One broken message from one phone cut the line of every phone. Now it ends only its own (608 broken and mad messages in `tests/phone`).
- Switches in Settings that a screen reader turns changed on the screen but weren't saved, and lists and boxes had no names for it.
- On a PC that isn't in English, answers mixed two languages ("It's on Samstag, 25 Dezember"); in Saudi Arabia and Thailand the dates came from another calendar, and one of the tests even threw an error. 22 of 25 languages had wrong answers. Bolt now starts in English and only keeps the user's 24 or 12 hours and their money (`Tongue`).
- After a change of the time zone Bolt told the old time until it was restarted. It now notices by itself, and reminders move along (`App.NewClock`).
- A timer counted by the clock on the wall, so a clock that was set right meanwhile ended it early or late. It now counts the time since Windows started, sleep included.
- With Windows Search switched off (many do that on a slow laptop) Bolt couldn't find, open, rename or delete any file by voice. It now looks through the user's own folders itself, for at most three seconds (`FileIndex.Walk`).
- On an ARM laptop the natural voice was silent for 10 to 40 seconds before each answer. Where it hasn't made a sound after about five seconds, a Windows voice speaks instead, and after two such answers at once (`voice_too_slow`).
- A sentence of 17,000 letters took two seconds; Bolt now reads the first 3,000.
- On a PC where the judge takes longer than 450 ms (an ARM laptop: 2.9 s from "Hey Bolt" to waking), Bolt now wakes from ear 4 on at once and leaves the neutral ear out. On the saved scores of 3,000 strangers' calls that is 93.3 instead of 93.5%, with 17 instead of 8 false wakes in 285 hours. How long it takes on a real ARM laptop is not measured yet.

Most other red marks were mistakes of the test. Two that cost time: PowerShell treats `$T` and `$t` as one variable, and Bolt's test hook dropped a typed request that came while the last answer was still on the screen.
