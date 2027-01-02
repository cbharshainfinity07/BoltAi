using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Bolt.Shell.Tools;
using Serilog;

namespace Bolt.Shell.Island;

/// <summary>
/// Phase 6 — Bolt Voice. One voice session at a time owns the island: Ctrl+Alt+Space (or "Hey Bolt") starts it; the
/// agent listens and transcribes on this PC; <see cref="VoiceCommands"/> turns the words into a local action. Cancel any
/// time with the shortcut again, Esc twice, a click on the island, or by saying "stop" / "cancel".
/// </summary>
public sealed partial class IslandWindow
{
    const int HotkeyId = 0x4D49;
    const uint WM_HOTKEY = 0x0312, MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000, VK_SPACE = 0x20;

    VoiceAgent? _agent;
    bool _ai, _hotkey;
    string _hotkeyText = "";
    string? _hotkeyWanted;
    /// <summary>The shortcut actually registered ("" = none).</summary>
    public string VoiceHotkeyText => _hotkey ? _hotkeyText : "";
    DispatcherTimer? _aiEnd;
    string _doneTitle = "", _doneDetail = "";
    long _askedAt;                      // when the question appeared: a click in the first moment isn't an answer
    TaskCompletionSource<bool>? _ask;   // a risky action waiting for "yes" / "no" (M3): the amber card is up
    int _askTries;                      // unclear answers heard so far (one more listen, then it counts as no)
    bool _watchRun;                     // this session is a Bolt Watch doing what the user set up earlier
    DispatcherTimer? _devEnd;           // the tests switch themselves off
    bool _devSession;                   // this session's words came from voice-test.txt, not the microphone
    List<AppEntry>? _apps; DateTime _appsAt;
    readonly Stopwatch _aiClock = new();

    public bool VoiceActive => _ai;

    /// <summary>Called once at start and whenever settings change.</summary>
    public void ApplyVoiceSettings()
    {
        var s = _settings.Current;
        bool wantKey = s.Voice;
        if (_hotkey && (!wantKey || _hotkeyWanted != s.VoiceHotkey)) { UnregisterHotKey(_hwnd, HotkeyId); _hotkey = false; }
        if (wantKey && !_hotkey)
        {
            _hotkeyWanted = s.VoiceHotkey;
            foreach (var text in new[] { s.VoiceHotkey, "Ctrl+Alt+M", "Alt+Shift+M" }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (ParseHotkey(text) is not { } k) { Log.Warning("Voice: can't read shortcut {Key}", text); continue; }
                if (RegisterHotKey(_hwnd, HotkeyId, k.Mods | MOD_NOREPEAT, k.Vk)) { _hotkey = true; _hotkeyText = text; Log.Information("Voice: {Key} registered", text); break; }
                Log.Warning("Voice: {Key} is taken by another app ({Err})", text, Marshal.GetLastWin32Error());
            }
        }

        // Dev only (SettingsStore.Testing): writing voice-test.txt starts a session that "hears" its text
        bool testing = SettingsStore.Testing;
        _devEnd?.Stop();
        if (testing)
        {
            var end = _devEnd = new DispatcherTimer { Interval = SettingsStore.TestsEnd - DateTime.UtcNow + TimeSpan.FromSeconds(1) };
            end.Tick += (_, _) =>
            {
                if (_ai) { end.Interval = TimeSpan.FromMinutes(1); return; }
                end.Stop();
                ApplyVoiceSettings();
            };
            end.Start();
        }
        if (testing && s.Voice && _devWatch is null)
        {
            _devWatch = new FileSystemWatcher(SettingsStore.DataDir, "voice-test.txt") { EnableRaisingEvents = true };
            void Kick() => _ui.BeginInvoke(() =>
            {
                if (!File.Exists(Path.Combine(SettingsStore.DataDir, "voice-test.txt"))) return;
                if (!_ai) StartListening();
                else if ((_ask is not null || _followUp) && DevTranscript() is { } answer) { Log.Warning("Voice: DEV TEST answer: {Text}", answer); OnHeard(answer, 0); }
                else After(300, Kick);      // the last answer is still being shown: a moment later
            });
            void After(int ms, Action then) { var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += (_, _) => { t.Stop(); then(); }; t.Start(); }
            _devWatch.Created += (_, _) => Kick();
            _devWatch.Renamed += (_, _) => Kick();
            Log.Warning("Voice: DEV voice tests are on (voice-test.txt)");
        }
        else if (!(testing && s.Voice) && _devWatch is not null) { _devWatch.Dispose(); _devWatch = null; }

        if (!s.Voice) { if (_ai) EndVoice(); _agent?.Stop(); return; }
        FileIndex.WarmUp();   // so the first "open my resume" isn't the slow one

        // "Hey Bolt" means the agent stays running (mic open); only when the trained model is present
        var dir = VoiceAgent.AgentDir();
        bool wake = s.VoiceWake && dir is not null && File.Exists(VoiceAgent.WakeModelPath(dir));
        var a = Agent();
        if (a.WantWake != wake || a.TestMic != testing || (wake && !a.Running))
        {
            a.WantWake = wake;
            a.TestMic = testing;
            a.Stop();
            if (wake) a.Start();
        }
    }

    /// <summary>One line for Settings: is voice ready, which shortcut works, is "Hey Bolt" available.</summary>
    public string VoiceStatus()
    {
        if (VoiceAgent.Problem() is { } p) return p + ".";
        var dir = VoiceAgent.AgentDir()!;
        string key = _hotkey ? _hotkeyText : "the tray menu (every shortcut tried is taken)";
        string taken = _hotkey && !_hotkeyText.Equals(_settings.Current.VoiceHotkey, StringComparison.OrdinalIgnoreCase)
            ? $" ({_settings.Current.VoiceHotkey} is used by another app.)" : "";
        if (_agent is { NoMicrophone: true })
            return "No microphone found. Connect one and Bolt starts listening by itself. If there is one, allow it in Windows Settings › Privacy & security › Microphone.";
        return File.Exists(VoiceAgent.WakeModelPath(dir))
            ? $"Ready. Say \"Hey Bolt\" or press {key}.{taken}"
            : $"Ready. Press {key}.{taken} \"Hey Bolt\" is missing a file (hey_bolt.onnx); install Bolt again.";
    }

    /// <summary>"Ctrl+Alt+Space", "Ctrl+Shift+M", "Alt+F9" → modifiers + virtual key (null if it can't be read).</summary>
    static (uint Mods, uint Vk)? ParseHotkey(string text)
    {
        uint mods = 0, vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string p = raw.ToLowerInvariant();
            switch (p)
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= 4; break;
                case "win": mods |= 8; break;
                case "space": vk = VK_SPACE; break;
                default:
                    if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = char.ToUpperInvariant(p[0]);
                    else if (p.Length is 2 or 3 && p[0] == 'f' && int.TryParse(p[1..], out int f) && f is >= 1 and <= 24) vk = (uint)(0x70 + f - 1);
                    else return null;
                    break;
            }
        }
        return vk == 0 || mods == 0 ? null : (mods, vk);
    }

    /// <summary>Settings → Play sample for a natural voice (made by the voice agent). False if Bolt Voice is off or can't start.</summary>
    public bool SampleVoice(string voice, string text)
    {
        if (!_settings.Current.Voice) return false;
        var a = Agent();
        if (!a.Start()) return false;
        a.Say(text, voice);
        return true;
    }

    VoiceAgent Agent()
    {
        if (_agent is not null) return _agent;
        var a = new VoiceAgent(_ui) { VoiceId = () => _settings.Current.ReplyVoice };
        a.Wake += () =>
        {
            if (_ai && _phone is { Answered: true }) EndVoice();      // only waiting for the phone's next words: whoever is here goes first
            if (_ai) return;
            Log.Information("Voice: wake word");
            BeginSession();
            ShowAi(IslandStateId.AiWake, "Bolt");
        };
        a.StateChanged += s =>
        {
            if (!_ai || _phone is not null) return;
            if (s == "listening" && _content.Id is IslandStateId.AiWake or IslandStateId.AiListening) ShowAi(IslandStateId.AiListening);
            else if (s == "understanding" && _content.Id == IslandStateId.AiListening) ShowAi(IslandStateId.AiUnderstanding, "Understanding…");
        };
        a.Heard += (text, ms) => { if (_phone is null) OnHeard(text, ms, a.Maybe); };      // the microphone has no say in a phone's request
        a.NotForMe += () =>      // a doubtful wake, and then words that weren't a request: go away without a word
        {
            if (!_ai || _phone is not null || _ask is not null) return;
            Log.Information("Voice: that wasn't meant for Bolt");
            _session++;
            EndVoice();
        };
        a.ReadyChanged += () => { if (a.Running) a.Hints([.. _artists]); };
        a.Wake += () => a.Hints([.. _artists]);   // the saved city may have changed
        a.Spoken += () =>
        {
            if (_phone is not null) return;
            if (_ai && _content.Id == IslandStateId.AiSpeaking && _followUp) ListenForAnswer();   // Bolt asked something: hear the reply
            else if (_ai && _content.Id == IslandStateId.AiSpeaking) Done(_doneTitle, _doneDetail);
            else if (_ai && _ask is not null && _content.Id == IslandStateId.AiConfirm && !_devSession) a.Listen();   // the question was said: now hear the answer
        };
        a.Error += msg =>
        {
            if (!_ai || _phone is not null || _content.Id is IslandStateId.AiDone or IslandStateId.AiFailed or IslandStateId.AiCancelled) return;
            if (_content.Id == IslandStateId.AiSpeaking) { Done(_doneTitle, _doneDetail); return; }   // the action already happened
            Fail("Voice error", msg);
        };
        a.MicChanged += () =>
        {
            if (a.NoMicrophone && _ai && !_devSession && _phone is null && _ask is null && _content.Id is IslandStateId.AiWake or IslandStateId.AiListening) NoMicrophone();
        };
        a.Exited += () =>
        {
            if (_ai && _phone is null && _content.Id is IslandStateId.AiWake or IslandStateId.AiListening or IslandStateId.AiUnderstanding)
                Fail("Voice stopped", "The voice agent closed — see logs\\voice-agent.log");
        };
        ListenToPhones(a);
        return _agent = a;
    }

    // ------------------------------------------------------------------ session

    /// <summary>Ctrl+Alt+Space or the tray: start listening, or cancel if a session is already running.</summary>
    public void ToggleVoice()
    {
        if (!_settings.Current.Voice) return;
        if (_ai) { CancelVoice("shortcut"); return; }
        StartListening();
    }

    void StartListening()
    {
        if (VoiceAgent.Problem() is { } why)
        {
            BeginSession();
            Fail("Voice isn't set up", why);
            return;
        }
        var a = Agent();
        BeginSession();
        if (!a.Ready) ShowAi(IslandStateId.AiWake, "Bolt");   // the agent is waking up (first use: a few seconds)
        if (!a.Start()) { Fail("Voice couldn't start", "See logs\\voice-agent.log"); return; }
        _devSession = false;
        if (DevTranscript() is { } test)
        {
            _devSession = true;
            // Dev test only: stands in for the microphone so the whole flow can be checked without speaking.
            Log.Warning("Voice: DEV TEST transcript from voice-test.txt: {Text}", test);
            ShowAi(IslandStateId.AiListening);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.4) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (!_ai) return;
                ShowAi(IslandStateId.AiUnderstanding, "Understanding…");
                var t2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.3) };
                t2.Tick += (_, _) => { t2.Stop(); OnHeard(test, 0); };
                t2.Start();
            };
            t.Start();
            return;
        }
        if (a.NoMicrophone && a.Ready) { NoMicrophone(); return; }
        a.Listen();
        if (a.Ready) ShowAi(IslandStateId.AiListening);
    }

    void NoMicrophone() => Fail("I can't find a microphone", "Connect one, or allow it in Windows Settings › Privacy › Microphone", "I can't find a microphone. Connect one, and I'll listen again.");

    static string? DevTranscript()
    {
        var f = Path.Combine(SettingsStore.DataDir, "voice-test.txt");
        if (!SettingsStore.Testing || !File.Exists(f)) return null;
        try { var s = File.ReadAllText(f).Trim(); File.Delete(f); return s; } catch { return null; }
    }

    /// <summary>
    /// Artists seen playing on this PC (Windows' media info), newest first, at most 12, kept in memory only. Speech to
    /// text is told to expect them, so "play Justin Bieber" isn't heard as "play adjusting vapors" (2026-12-07).
    /// </summary>
    readonly List<string> _artists = [];

    void NoteArtists(MediaInfo? m)
    {
        if (m is not { Artist.Length: > 0 }) return;
        bool changed = false;
        foreach (var raw in System.Text.RegularExpressions.Regex.Split(m.Artist, @",|&| feat\.? | ft\.? | x | and "))
        {
            string a = raw.Trim();
            if (a.Length is < 2 or > 40) continue;
            int at = _artists.FindIndex(x => x.Equals(a, StringComparison.OrdinalIgnoreCase));
            if (at == 0) continue;
            if (at > 0) _artists.RemoveAt(at);
            _artists.Insert(0, a);
            changed = true;
        }
        if (_artists.Count > 12) _artists.RemoveRange(12, _artists.Count - 12);
        if (changed && _agent is { Running: true }) _agent.Hints([.. _artists]);
    }

    int _relistens;   // "Hey Bolt" heard again inside a session: listen again, at most twice
    /// <summary>This session's AI turns (what was said, what Bolt answered), sent with the next one so a reply to Bolt's question makes sense.</summary>
    readonly List<(string User, string Bolt)> _talk = [];
    bool _followUp;   // Bolt's answer was a question: the next thing heard is the reply to it

    FileSystemWatcher? _devWatch;
    // The last few finished requests, for "and tomorrow?" or "close it" said soon after. Kept in memory only, for three minutes, and
    // only sent along when the new request sounds like a follow-up. Notes, typed text and things to remember are never kept here.
    readonly List<(DateTime At, string User, string Bolt)> _recent = [];
    string _said = "";    // the whole answer, for _recent

    List<(string User, string Bolt)> Recent()
    {
        _recent.RemoveAll(r => DateTime.UtcNow - r.At > TimeSpan.FromMinutes(3));
        return [.. _recent.Select(r => (r.User, r.Bolt))];
    }

    void KeepRecent(string title, string detail)
    {
        var turns = _talk.Count > 0 ? [.. _talk] : new List<(string User, string Bolt)> { (_heard, _said.Length > 0 ? _said : $"{title}. {detail}".Trim()) };
        foreach (var (user, bolt) in turns)
            if (user.Length > 0 && !Private.IsMatch(user) && !Messages.StaysHere(user)) _recent.Add((DateTime.UtcNow, user, Clip(bolt, 300)));
        while (_recent.Count > 3) _recent.RemoveAt(0);
        if (turns.Any(t => Regex.IsMatch(t.User, @"\bforget\b", RegexOptions.IgnoreCase))) _recent.Clear();   // "forget everything" means this too
        _said = "";
    }

    string _heard = "";   // what was heard, for the action log
    IReadOnlyList<string> _maybe = [];   // what it may have been instead
    int _session;     // bumped per session: an awaited step checks it so a cancelled session does nothing more

    void BeginSession()
    {
        _phone?.Reply("Stopped: something else started on the PC.", false);
        _phone = null;
        _ai = true;
        _devSession = _watchRun = false;
        Messages.Show = ChangeTools.DryRunPower = SettingsStore.Testing;   // tests never really sleep, lock or shut down
        _session++;
        _relistens = 0;
        _talk.Clear(); _said = "";
        _followUp = false;
        _watchPowerOk = false;
        _aiClock.Restart();
        DropAsk();
        _aiEnd?.Stop();
        HookEsc(true);
        _ringer?.Stop();              // someone is talking: quiet. It goes on afterwards if that didn't stop it
    }

    void OnHeard(string text, int ms, IReadOnlyList<string>? maybe = null)
    {
        if (!_ai) return;
        if (text.Length > VoiceCommands.Longest) text = text[..VoiceCommands.Longest];
        text = VoiceCommands.PlainDigits(text);
        TimeZoneInfo.ClearCachedData();                                  // not every program that changes the time zone says so (App.NewClock)
        _maybe = maybe ?? [];
        Log.Information("Voice: heard {Text} (speech to text {Ms} ms)", _message is null || Messages.Show ? Messages.ForLog(text) : $"(a message, {text.Length} characters)", ms);
        bool locked = !_devSession && _phone is null && Strangers;       // whoever is asking may be anybody
        if (Care.For(text) is { } care)                  // before everything else, whatever was going on
        {
            if (_ask is not null) Answer("no");
            _followUp = false; _remindAbout = null; _whichTimer = null; _message = null;
            Reply(care.Title, care.Detail, care.Speech);
            return;
        }
        if (_ask is not null && locked && !_askCountdown)
        {
            Log.Information("Voice: the PC is locked, so this answer doesn't count");
            Answer("no");
            return;
        }
        if (_ask is not null) { Answer(text); return; }   // the answer to "Delete X?", not a new request
        // silence heard after the question already ended (a watch countdown that went ahead): not a new request
        if (string.IsNullOrWhiteSpace(text) && _content.Id is not (IslandStateId.AiWake or IslandStateId.AiListening or IslandStateId.AiUnderstanding)) return;
        if (_followUp && locked) { _followUp = false; Locked(); return; }
        if (!_followUp && !_watchRun && !string.IsNullOrWhiteSpace(text) && HeardWhileRinging(text)) return;       // "stop", "snooze"
        locked &= !_watchRun;
        if (_followUp) { FollowUp(text); return; }        // the reply to the AI's question ("Hyderabad")
        if (Memory.ShortcutFor(text) is { } cut)                // a saved shortcut: "work mode" → "open VS Code and Chrome"
        {
            Log.Information("Voice: shortcut “{Phrase}” → {Does}", cut.Phrase, cut.Does);
            text = cut.Does;
        }
        _heard = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            // someone spoke, but the words were too unsure to act on (a loud room): ask once, and listen without another "Hey Bolt"
            if (ms > 0 && _relistens < 1 && _phone is null && _agent is { Ready: true } again)
            {
                _relistens++;
                Log.Information("Voice: speech without clear words — asking to say it again");
                again.Listen();
                ShowAi(IslandStateId.AiListening, "Say that again?");
                return;
            }
            Fail("I didn't catch that", "Nothing was heard — click to try again");
            return;
        }

        if (!locked && VoiceCommands.AsksRepeat(text))
        {
            if (_lastReply is { } r) Reply(r.Title, r.Detail, r.Speech); else Fail("I haven't said anything yet", "", "I haven't said anything yet.");
            return;
        }
        if ((VoiceCommands.OwnAnswer(text) ?? OwnAnswers.For(text) ?? (locked ? null : OwnAnswers.Known(text))) is { } own) { Reply(own, "", own + "."); return; }
        if (OwnRequests.WithoutTime(text) is { } what)
        {
            Log.Information("Voice: a reminder without a time — asking for it");
            _remindAbout = what; _followUp = true;
            Reply("When should I remind you?", what, "When should I remind you?");
            return;
        }
        if (_phone is not null && OwnRequests.For(text, DateTime.Now)?.Name == "add_event") { Fail("I open new events on the PC, where you press Save", "Ask me for a reminder instead: that works from here"); return; }
        if (_phone is not null && Messages.Save(text) is null && (Messages.Write(text) ?? Messages.Call(text)) is { } far)
        {
            // it would open on a PC where nobody can look at it and press Send
            if (far.Arg("emergency").Length > 0) Fail($"I can't make emergency calls. Call {Messages.Emergency()} now", "");
            else Fail(far.Name == "call_number" ? "You're holding the phone: call from there" : "I write messages on the PC, where you press Send", "From here your phone's own app is quicker");
            return;
        }
        if (!locked && Messages.Save(text) is null && Messages.Write(text) is { } msg && msg.Arg("text").Length == 0 && msg.Arg("about").Length == 0)
        {
            Log.Information("Voice: a message without words — asking for them");
            _message = msg; _followUp = true;
            Reply("What should it say?", $"To {msg.Arg("to")}", "What should it say?");
            return;
        }
        // "open chrome and go to my youtube profile": run as steps, but only if every part is understood
        // (so "search rock and roll" is not cut in two). Parts the patterns don't know go to the meaning matcher.
        bool back = VoiceCommands.PointsBack(text) && Recent().Count > 0;   // "close it", right after "open calculator"
        var whole = back ? new VoiceIntent(VoiceIntentKind.Unknown, Arg: text) : VoiceCommands.Parse(text);
        // "search rock and roll on youtube" is one search; "when I say lights down, set brightness to 30 and switch to dark
        // mode" is one shortcut (split, it saved half and ran the other half, 2026-12-09); so is "remember …"
        var parts = (whole is { Kind: VoiceIntentKind.OpenUrl, Arg: var u } && Regex.IsMatch(u, "search"))
                    || whole.Call?.Name is "add_shortcut" or "remember" or "learn_name" or "type_text" or "write_message" or "save_contact"
                    || back || VoiceCommands.NeedsThought(text)
                    || VoiceCommands.IsWatchRequest(text)   // "when X opens, restart the PC" must never run as two steps
            ? [text] : VoiceCommands.SplitChain(text);
        var texts = parts.Count > 1 ? [.. parts, text] : new List<string> { text };
        var intents = parts.Count > 1 ? [.. VoiceCommands.ParseChain(parts), whole] : new List<VoiceIntent> { whole };
        var ask = Enumerable.Range(0, texts.Count).Where(k => intents[k].Kind == VoiceIntentKind.Unknown).ToList();
        int session = _session;
        void Go()
        {
            if (!_ai || session != _session) return;
            var steps = intents.Take(parts.Count > 1 ? parts.Count : 0).ToList();
            if (locked && !(steps.Count > 1 ? steps : [intents[^1]]).All(VoiceCommands.OkWhenLocked)) { Locked(); return; }
            if (steps.Count > 1 && steps.All(x => x.Kind is not (VoiceIntentKind.Unknown or VoiceIntentKind.WakeOnly)))
                RunChain(steps, text);
            else
                Run(intents[^1], text);
        }
        // a watch sentence goes straight to the AI: the meaning matcher could read "when X opens, restart the PC" as "restart the PC"
        if (ask.Count == 0 || _agent is not { Ready: true } || VoiceCommands.IsWatchRequest(text) || VoiceCommands.NeedsThought(text) || VoiceCommands.OtherTime(text) || back) { Go(); return; }
        _agent.Match([.. ask.Select(k => texts[k])], found =>
        {
            for (int j = 0; j < ask.Count; j++)
            {
                string canon = j < found.Length ? found[j] : "";
                if (canon.Length == 0) continue;
                var parsed = VoiceCommands.Parse(canon);
                Log.Information("Voice: matcher read {Text} as {Canon} → {Kind}", texts[ask[j]], canon, parsed.Kind);
                if (parsed.Kind != VoiceIntentKind.Unknown) intents[ask[j]] = parsed;
            }
            Go();
        });
    }

    void Locked()
    {
        Log.Information("Voice: not done, the PC is locked");
        Fail("Unlock the PC first", "Timers, music, volume and the time work while it's locked");
    }

    /// <summary>Kinds that <see cref="Act"/> runs, so they can be steps of a chain.</summary>
    static bool Chainable(VoiceIntentKind k) => k is VoiceIntentKind.OpenApp or VoiceIntentKind.OpenUrl
        or VoiceIntentKind.CloseTab or VoiceIntentKind.NewTab or VoiceIntentKind.ReopenTab or VoiceIntentKind.NextTab
        or VoiceIntentKind.PreviousTab or VoiceIntentKind.Reload
        or VoiceIntentKind.PlayPause or VoiceIntentKind.Play or VoiceIntentKind.Pause or VoiceIntentKind.Next or VoiceIntentKind.Previous
        or VoiceIntentKind.VolumeUp or VoiceIntentKind.VolumeDown or VoiceIntentKind.VolumeSet or VoiceIntentKind.Mute or VoiceIntentKind.Unmute
        or VoiceIntentKind.DndOn or VoiceIntentKind.DndOff or VoiceIntentKind.Tool;

    async void RunChain(List<VoiceIntent> steps, string heard)
    {
        int session = _session, n = steps.Count;
        Log.Information("Voice: {N} steps: {Steps}", n, string.Join(" → ", steps.Select(x => x.Kind)));
        var titles = new List<string>();
        var sites = new HashSet<string>();
        for (int k = 0; k < n; k++)
        {
            var step = steps[k];
            bool last = k == n - 1;
            // "go to my youtube profile and open youtube": the site is already open, don't open it twice
            var site = step.Kind == VoiceIntentKind.OpenUrl ? step : step.Kind == VoiceIntentKind.OpenApp ? VoiceCommands.Site(step.Arg) : null;
            if (site is not null && Uri.TryCreate(site.Arg, UriKind.Absolute, out var su) && !sites.Add(su.Scheme + su.Host)
                && (step.Kind == VoiceIntentKind.OpenApp || su.PathAndQuery == "/"))
            {
                Log.Information("Voice: step {K}/{N} skipped, {Host} is already open", k + 1, n, su.Host);
                if (last && titles.Count == 0) titles.Add($"Opened {site.Label}");
                continue;
            }
            if (!Chainable(step.Kind))
            {
                if (last) { Run(step, heard); return; }   // a timer, a note… may end a chain, not sit in the middle
                Fail("I can't do that in the middle", $"Step {k + 1} of {n} ({step.Kind}) has to be said on its own");
                return;
            }
            ShowAi(IslandStateId.AiExecuting, $"Step {k + 1} of {n}", Describe(step));
            var r = await Act(step, waitForWindow: !last);
            if (!_ai || session != _session) return;
            Log.Information("Voice: step {K}/{N} {Kind}: {Ok} {Title} {Detail}", k + 1, n, step.Kind, r.Ok, r.Title, r.Detail);
            if (!r.Ok && r.Detail.StartsWith("declined")) { Kept(); return; }
            if (!r.Ok && k == 0 && HandToPlanner(step, heard, r.Title)) return;   // nothing done yet: let the AI try the whole sentence
            if (!r.Ok) { Fail(r.Title, $"Step {k + 1} of {n} — {r.Detail}", r.Title + "."); return; }
            titles.Add(r.Title);
        }
        Reply(titles[^1], n == 2 ? titles[0] : $"{n} steps done", "Done.");
    }

    CancellationTokenSource? _planCts;
    string? _remindAbout;      // Bolt asked "When should I remind you?" about this
    ToolCall? _message;        // Bolt asked "What should it say?" for this one
    VoiceIntent? _whichTimer;  // Bolt asked "Which timer?" for this

    (string Title, string Detail, string Speech)? _lastReply;      // for "say that again"

    void WhichTimer(VoiceIntent i, IReadOnlyList<CountdownTimer> going)
    {
        _whichTimer = i; _followUp = true;
        string names = string.Join(", ", going.Take(4).Select(t => t.Title));
        int last = names.LastIndexOf(", ");
        if (last > 0) names = names[..last] + " or " + names[(last + 2)..];
        Reply("Which timer?", names, $"Which one? {names}?");
    }

    /// <summary>Never sent to the cloud AI: requests about passwords, cards, banking or one-time codes.</summary>
    static readonly Regex Private = new(@"\b(passwords?|passcodes?|pin (code|number)|otp|one[- ]time code|cvv|credit card|debit card|card number|bank (account|balance|details?|statement|login|transfer|card|pin)s?|(my|the) bank'?s? (number|password)|banking|upi|net ?banking|ifsc|aadhaar|pan card)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The smart path (M2): Groq plans the steps, Bolt runs them, the answer is spoken.</summary>
    async void RunPlanner(string heard)
    {
        if (!_devSession && !_watchRun && _phone is null && Strangers) { Locked(); return; }
        int session = _session;
        var maybe = heard == _heard && _settings.Current.AiChoosesWords ? _maybe.Where(m => !Messages.StaysHere(m)).ToList() : [];
        if (Private.IsMatch(heard) || maybe.Any(Private.IsMatch))
        {
            Fail("I keep that on this PC", "Requests about passwords, cards or banking aren't sent to the AI",
                 "I don't send anything about passwords or banking to the AI.");
            return;
        }
        if (maybe.Count > 0) Log.Information("Voice: not sure of that, the AI also gets {Maybe}", maybe);
        ShowAi(IslandStateId.AiUnderstanding, "Thinking…");
        _planCts?.Cancel();
        var cts = _planCts = new CancellationTokenSource();
        bool live() => _ai && session == _session && !cts.IsCancellationRequested;
        var ctx = new ToolContext(_ui, msg => _ui.Invoke(() => { if (live()) ShowAi(IslandStateId.AiExecuting, msg); }), AskAsync);
        PlanOutcome r;
        try
        {
            r = await new Planner(_settings.Current.AiModel).RunAsync(heard, ctx, QuickAsync,
                (n, call) => _ui.Invoke(() => { if (live()) ShowAi(IslandStateId.AiExecuting, n > 1 ? $"Step {n} · {DescribeCall(call)}" : DescribeCall(call)); }),
                cts.Token, [.. _talk], VoiceCommands.IsFollowUp(heard) ? Recent() : null, maybe);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            Log.Error(ex, "Planner crashed");
            r = new PlanOutcome(false, "Something went wrong", 0, ex.GetType().Name);
        }
        if (!live()) return;
        if (!r.Ok) { Fail(r.Answer, r.Problem, r.Answer + "."); return; }
        // the island shows the first sentence; the whole answer is spoken
        var m = Regex.Match(r.Answer, @"^(.{1,60}?(?<!\b(?:[A-Za-z]|Dr|Mr|Mrs|Ms|St|Prof|vs|No|Jr|Sr|approx))[.!?])(\s|$)");
        string title = m.Success ? m.Groups[1].Value.TrimEnd('.') : Clip(r.Answer, 48);
        string detail = m.Success ? Clip(r.Answer[m.Length..].Trim(), 110) : "";
        _talk.Add((heard, r.Answer));
        if (_talk.Count > 6) _talk.RemoveAt(0);
        if (AsksBack(r.Answer) && _talk.Count < 6) { _followUp = true; Reply(title, detail, r.Answer); return; }
        Reply(title, detail, r.Answer);
    }

    /// <summary>
    /// The answer wants something back from the user: it ends in a question, or says "tell me your city" / "let me
    /// know which one" ("I couldn't find your location, please tell me your city." ended the session, 2026-12-08).
    /// </summary>
    static bool AsksBack(string answer) =>
        answer.TrimEnd().EndsWith('?') ||
        Regex.IsMatch(answer, @"\b(please (tell|say|share|give|let)|tell me (your|which|what|where)|let me know|which (city|one|place|location|file|folder|app)\b)", RegexOptions.IgnoreCase);

    /// <summary>The AI asked something ("Which city are you in?"): the island keeps listening for the reply.</summary>
    void ListenForAnswer()
    {
        if (_phone is not null)
        {
            Log.Information("Phone: Bolt asked a question back");
            ShowAi(IslandStateId.AiThinking, "Waiting for your phone", _doneTitle);
            EndAfter(120);
            return;
        }
        Log.Information("Voice: Bolt asked a question — listening for the reply");
        ShowAi(IslandStateId.AiListening, _doneTitle);
        _aiClock.Restart();
        if (!_devSession && _agent is { Ready: true }) _agent.Listen();
    }

    /// <summary>The reply to the AI's question goes back to the AI with what was said before. "Cancel" / "never mind" ends it.</summary>
    void FollowUp(string text)
    {
        _followUp = false;
        string? about = _remindAbout;
        var forTimer = _whichTimer;
        var message = _message;
        _remindAbout = null; _whichTimer = null; _message = null;
        if (string.IsNullOrWhiteSpace(text)) { Fail("No answer heard", "Say \"Hey Bolt\" to ask again"); return; }
        if (VoiceCommands.Parse(text).Kind == VoiceIntentKind.Cancel) { Cancelled("voice"); return; }
        _heard = text;
        if (message is not null)
        {
            string says = Regex.Replace(text.Trim(), @"^(?:say|tell (?:him|her|them)|write)(?: that)? ", "", RegexOptions.IgnoreCase);
            Run(new VoiceIntent(VoiceIntentKind.Tool, Call: new("write_message", ("via", message.Arg("via")), ("to", message.Arg("to")), ("text", char.ToUpperInvariant(says[0]) + says[1..]))), "Send a message");
            return;
        }
        if (forTimer is not null && VoiceCommands.TimersMeant(text, CountdownTimer.Going) is { Count: > 0 })
        {
            Run(forTimer with { Arg = text }, text);
            return;
        }
        if (about is not null)
        {
            if (OwnRequests.WithTime(about, text, DateTime.Now) is { } call) { Run(new VoiceIntent(VoiceIntentKind.Tool, Call: call), $"Remind me to {about}, {text}"); return; }
            _talk.Add(($"Remind me to {about}", "When should I remind you?"));
        }
        RunPlanner(text);
    }

    /// <summary>
    /// A quick command that found nothing ("find the watch pictures I downloaded and open the newest one" read as a
    /// file search for "watch pictures i downloaded") goes to the AI, which reads the whole sentence. Only finds and
    /// opens, which changed nothing when they failed.
    /// </summary>
    bool HandToPlanner(VoiceIntent i, string heard, string why)
    {
        if (!_settings.Current.AiPlanner || !Planner.HasKey || heard.Length == 0) return false;
        if (i.Kind is not (VoiceIntentKind.OpenApp or VoiceIntentKind.Tool)) return false;
        if (i.Kind == VoiceIntentKind.Tool && i.Call?.Name is not ("open_file" or "find_files" or "show_in_folder" or "open_folder" or "switch_to"
                or "rename_item" or "move_item" or "copy_item" or "recycle_item")) return false;
        if (why == ToolRegistry.Declined.Title) return false;   // the user said no: don't try again another way
        if (why.StartsWith("I won't")) return false;           // a safety refusal ("I won't delete Downloads") stands
        Log.Information("Voice: quick command failed ({Why}) — handing “{Heard}” to the AI", why, heard);
        RunPlanner(heard);
        return true;
    }

    /// <summary>"Lyrical | Barbaad Song | Saiyaara | …" → "Barbaad Song": YouTube titles are long; the island and voice say the main part.</summary>
    static string Short(string title)
    {
        var parts = title.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string best = parts.FirstOrDefault(p => !Regex.IsMatch(p, @"^(lyrical|lyrics?|official|video|audio|full (song|video)|4k|hd)\b", RegexOptions.IgnoreCase)) ?? title;
        best = Regex.Replace(best, @"\s*[\(\[](official|lyric|full|video|audio)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase).Trim();
        return best.Length > 48 ? best[..47] + "…" : best;
    }

    /// <summary>The planner's quick_command: one of the built-in commands, run as if it had been said.</summary>
    async Task<ToolResult> QuickAsync(string phrase)
    {
        var i = VoiceCommands.Parse(phrase);
        if (i.Kind == VoiceIntentKind.Unknown || !Chainable(i.Kind))
            return ToolResult.Fail($"“{phrase}” isn't one of the quick commands", "Use another tool, or tell the user it can't be done yet");
        var r = await _ui.InvokeAsync(() => Act(i, waitForWindow: true)).Task.Unwrap();
        return new ToolResult(r.Ok, r.Title, r.Detail);
    }

    /// <summary>What the island says while a tool runs: "Opening Downloads", "Finding invoice".</summary>
    static string DescribeCall(ToolCall c)
    {
        string T(string k) => c.Arg(k) is { Length: > 0 } v ? char.ToUpperInvariant(v[0]) + v[1..] : "";
        string app = T("app") is { Length: > 0 } x ? x : "this window";
        return c.Name switch
        {
            "open_folder" => $"Opening {T("folder")}",
            "open_file" => $"Opening {T("name")}",
            "find_files" => $"Finding {T("name")}",
            "show_in_folder" => $"Looking for {T("name")}",
            "recent_files" => "Recent files",
            "open_latest_download" => "Latest download",
            "switch_to" => $"Switching to {T("app")}",
            "minimize_window" => $"Minimizing {app}",
            "maximize_window" => $"Maximizing {app}",
            "restore_window" => $"Restoring {app}",
            "snap_window" => $"Snapping {app} {c.Arg("side")}",
            "show_desktop" => "Showing the desktop",
            "restore_windows" => "Bringing windows back",
            "list_windows" => "Open windows",
            "rename_item" => $"Renaming {T("name")}",
            "move_item" => $"Moving {T("name")}",
            "copy_item" => $"Copying {T("name")}",
            "create_folder" => $"Making the folder {T("name")}",
            "recycle_item" => $"Finding {T("name")}",
            "close_app" => $"Closing {T("app")}",
            "lock_pc" => "Locking the PC",
            "sleep_pc" => "Sleep",
            "restart_pc" => "Restart",
            "shut_down_pc" => "Shut down",
            "undo_last" => "Undoing",
            "set_radio" => $"{(c.Arg("radio") == "bluetooth" ? "Bluetooth" : "Wi-Fi")} {c.Arg("state")}",
            "set_brightness" => "Brightness",
            "set_theme" => $"{T("mode")} mode",
            "open_settings" => $"Opening {T("page")} settings".Replace("Opening  settings", "Opening Settings"),
            "list_controls" => $"Looking at {app}",
            "press_button" => $"Pressing {T("name")}",
            "type_text" => $"Typing in {app}",
            "press_keys" => $"Pressing {c.Arg("keys")}",
            "learn_name" => $"Learning {c.Arg("name")}",
            "remember" => $"Remembering your {c.Arg("key")}",
            "forget" => $"Forgetting your {c.Arg("key")}",
            "recall" => "What I remember",
            "add_watch" => "Setting up a watch",
            "list_watches" => "What I'm watching",
            "remove_watch" => "Stopping a watch",
            "weather" => $"Weather{(c.Arg("place").Length > 0 ? " in " + T("place") : "")}",
            "add_shortcut" => $"Saving “{c.Arg("phrase")}”",
            "remove_shortcut" => $"Removing “{c.Arg("phrase")}”",
            "look_at_window" => $"Looking at {app}",
            "click_on_screen" => $"Finding {T("target")}",
            "quick_command" => T("phrase"),
            "web_answer" => "Searching the web",
            _ => c.Name.Replace('_', ' '),
        };
    }

    static string Describe(VoiceIntent i) => i.Kind switch
    {
        VoiceIntentKind.OpenApp => $"Opening {Title(i.Arg)}",
        VoiceIntentKind.OpenUrl when i.Arg.StartsWith("spotify:search:") => $"Playing {i.Label.Replace("Spotify · ", "")} on Spotify",
        VoiceIntentKind.OpenUrl => $"Opening {i.Label}",
        VoiceIntentKind.CloseTab => "Closing the tab", VoiceIntentKind.NewTab => "New tab",
        VoiceIntentKind.ReopenTab => "Reopening the tab", VoiceIntentKind.NextTab => "Next tab",
        VoiceIntentKind.PreviousTab => "Previous tab", VoiceIntentKind.Reload => "Reloading",
        VoiceIntentKind.Tool when i.Call is { } c => DescribeCall(c),
        _ => i.Kind.ToString(),
    };

    /// <summary>Runs one chainable command. Ok=false carries a short title and the reason.</summary>
    async Task<(bool Ok, string Title, string Detail)> Act(VoiceIntent i, bool waitForWindow)
    {
        var s = _settings.Current;
        switch (i.Kind)
        {
            case VoiceIntentKind.CloseTab or VoiceIntentKind.NewTab or VoiceIntentKind.ReopenTab
                or VoiceIntentKind.NextTab or VoiceIntentKind.PreviousTab or VoiceIntentKind.Reload:
            {
                var (keys, title) = i.Kind switch
                {
                    VoiceIntentKind.CloseTab => (new[] { Browser.CTRL, Browser.W }, "Tab closed"),
                    VoiceIntentKind.NewTab => (new[] { Browser.CTRL, Browser.T }, "New tab"),
                    VoiceIntentKind.ReopenTab => (new[] { Browser.CTRL, Browser.SHIFT, Browser.T }, "Tab reopened"),
                    VoiceIntentKind.NextTab => (new[] { Browser.CTRL, Browser.TAB }, "Next tab"),
                    VoiceIntentKind.PreviousTab => (new[] { Browser.CTRL, Browser.SHIFT, Browser.TAB }, "Previous tab"),
                    _ => (new[] { Browser.F5 }, "Page reloaded"),
                };
                return await Browser.Keys(keys) is { } why ? (false, "Couldn't do that", why) : (true, title, "");
            }

            case VoiceIntentKind.OpenUrl when !i.Arg.StartsWith("https://"):
            {
                // youtube:play:… → the top video of YouTube's search, opened so it plays (not just the results list)
                if (i.Arg.StartsWith("youtube:play:"))
                {
                    string q = Uri.UnescapeDataString(i.Arg["youtube:play:".Length..]);
                    ShowAi(IslandStateId.AiExecuting, $"Finding {q} on YouTube…");
                    var video = await YouTube.TopVideoAsync(q);
                    if (video is null)   // offline or the page changed: the results list, and say that's all it is
                    {
                        var list = await Act(i with { Arg = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(q) }, waitForWindow);
                        return list.Ok ? (true, $"Showing YouTube results for {q}", "Couldn't pick a video — choose one") : list;
                    }
                    var before = _media;
                    var opened = await Act(i with { Arg = video.Url, Label = $"YouTube · {video.Title}" }, waitForWindow);
                    if (!opened.Ok) return opened;
                    // the browser tells Windows what's playing; wait for it so "Playing" is only said when true
                    for (int k = 0; k < 24; k++)
                    {
                        if (_media is { Playing: true, Title.Length: > 0 } m && (before is not { Playing: true } || m.Title != before.Title))
                        {
                            // YouTube often plays an ad first: Windows then reports the ad's title, not the song's (2026-12-08)
                            // the page can give the title in another script ("तुम ही हो …") while Windows reports "Tum Hi Ho …":
                            // then the words can't be compared, and the English voice can't read it, so use what Windows says
                            bool latin = Regex.IsMatch(video.Title, "[A-Za-z]{3}");
                            var words = Regex.Matches(video.Title.ToLowerInvariant(), @"\p{L}{4,}").Select(x => x.Value).ToHashSet();
                            bool same = !latin || Regex.Matches(m.Title.ToLowerInvariant(), @"\p{L}{4,}").Any(x => words.Contains(x.Value));
                            string name = Short(latin ? video.Title : m.Title);
                            Log.Information("Voice: YouTube is playing {Title} ({What})", m.Title, same ? "the video" : "something else first, likely an ad");
                            return (true, $"Playing {name}", same ? "on YouTube" : "on YouTube — an ad may play first");
                        }
                        await Task.Delay(250);
                    }
                    Log.Information("Voice: opened {Title} on YouTube; no playback reported within 6 s", video.Title);
                    return (true, $"Opened {(Regex.IsMatch(video.Title, "[A-Za-z]{3}") ? Short(video.Title) : q)}", "on YouTube — press play if it hasn't started");
                }

                // spotify:search:… → the Spotify app's search, then Play on the top result (Sense/SpotifyPlay.cs).
                // Without the app: the web player's search, where the user picks.
                if (i.Arg.StartsWith("spotify:search:"))
                {
                    string query = Uri.UnescapeDataString(i.Arg["spotify:search:".Length..]);
                    if (!SpotifyPlay.Installed)
                        return await Act(i with { Arg = "https://open.spotify.com/search/" + Uri.EscapeDataString(query) }, waitForWindow);
                    ShowAi(IslandStateId.AiExecuting, $"Finding {query} on Spotify…");
                    for (int attempt = 1; attempt <= 2; attempt++)
                    {
                        var before = _media;
                        var (played, why) = await SpotifyPlay.SearchAndPlay(query, TimeSpan.FromSeconds(20));
                        if (played is null) return (false, "Couldn't play it", why);
                        // verify: Windows' media info must show Spotify playing something new within 5 s
                        for (int k = 0; k < 20; k++)
                        {
                            await Task.Delay(250);
                            if (_media is { Playing: true, Title.Length: > 0 } m && m.App.Contains("Spotify", StringComparison.OrdinalIgnoreCase)
                                && (before is not { Playing: true } || m.Title != before.Title))
                            {
                                Log.Information("Voice: Spotify is playing {Title} by {Artist} (attempt {N})", m.Title, m.Artist, attempt);
                                return (true, $"Playing {m.Title}", m.Artist);
                            }
                        }
                        if (_media is { Playing: true } same && same.App.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                        {
                            if (same.Title.Length == 0)   // playing, but Windows hasn't been told the name yet
                                return (true, $"Playing {played}", "on Spotify");
                            // the same song kept playing: pressing again would pause it, so stop here and say so
                            Log.Information("Voice: pressed Play on {Row}; Spotify still plays {Title} (unchanged)", played, same.Title);
                            return (true, $"Playing {same.Title}", same.Artist);
                        }
                        Log.Information("Voice: pressed Play on {Row} but Spotify isn't playing (attempt {N})", played, attempt);
                    }
                    return (false, "Spotify didn't start playing", "Play was pressed twice but nothing played");
                }
                return (false, "I can't open that", i.Arg);
            }
            case VoiceIntentKind.OpenUrl:
            {
                bool viaNewWindow = waitForWindow && Browser.Find() is null;
                var shown = viaNewWindow ? WindowFront.ExpectWindow("browser", _ui) : null;
                if (await Browser.Open(i.Arg, _ui) is { } why) return (false, $"{i.Label} didn't open", why);
                if (shown is not null) await Task.WhenAny(shown, Task.Delay(6000));
                else if (waitForWindow) await Task.Delay(800);   // let the page start before the next step
                return (true, $"Opened {i.Label}", "");
            }

            case VoiceIntentKind.OpenApp:
                return await OpenAppAsync(i.Arg, waitForWindow);

            case VoiceIntentKind.Tool when i.Call is { } call:
            {
                var ctx = new ToolContext(_ui, msg => _ui.Invoke(() => { if (_ai) ShowAi(IslandStateId.AiExecuting, msg); }), AskAsync);
                var r = await ToolRegistry.RunAsync(call, ctx, _heard);
                // "switch to spotify" when Spotify isn't open: open it instead
                if (!r.Ok && call.Name == "switch_to" && r.Detail == "notopen")
                    return await OpenAppAsync(call.Arg("app"), waitForWindow);
                return (r.Ok, r.Ok ? OwnRequests.Natural(call, r.Title) : r.Title, r.Detail);
            }

            case VoiceIntentKind.PlayPause or VoiceIntentKind.Play or VoiceIntentKind.Pause or VoiceIntentKind.Next or VoiceIntentKind.Previous:
            {
                // "play some music" with nothing to go on with: YouTube's top hit; a plain "play" only goes on
                if (_media is null && i.Kind == VoiceIntentKind.Play && i.Arg.Length > 0) return await Act(new(VoiceIntentKind.OpenUrl, Arg: "youtube:play:" + Uri.EscapeDataString(i.Arg), Label: $"YouTube · {i.Arg}"), waitForWindow);
                if (_media is not { } m) return (false, "Nothing is playing", "No app is sharing media with Windows");
                bool playing = m.Playing;
                if (i.Kind == VoiceIntentKind.Play && playing) return (true, "Already playing", m.Title);
                if (i.Kind == VoiceIntentKind.Pause && !playing) return (true, "Already paused", m.Title);
                var act = i.Kind switch { VoiceIntentKind.Next => MediaAction.Next, VoiceIntentKind.Previous => MediaAction.Previous, _ => MediaAction.PlayPause };
                MediaRequested?.Invoke(act, 0);
                return (true, i.Kind switch
                {
                    VoiceIntentKind.Next => "Next track", VoiceIntentKind.Previous => "Previous track",
                    _ => playing ? "Paused" : "Playing",
                }, m.Title);
            }

            case VoiceIntentKind.VolumeUp or VoiceIntentKind.VolumeDown or VoiceIntentKind.VolumeSet or VoiceIntentKind.Mute or VoiceIntentKind.Unmute:
            {
                var (lvl, _) = AudioSense.Current;
                if (lvl < 0) lvl = 0.5f;
                if (i.Kind == VoiceIntentKind.Mute) { VolumeControl.SetMute(true); return (true, "Muted", ""); }
                if (i.Kind == VoiceIntentKind.Unmute) { VolumeControl.SetMute(false); return (true, "Sound on", $"Volume {Math.Round(lvl * 100)}%"); }
                float to = i.Kind switch { VoiceIntentKind.VolumeUp => lvl + 0.1f, VoiceIntentKind.VolumeDown => lvl - 0.1f, _ => i.Number / 100f };
                to = Math.Clamp(MathF.Round(to * 50) / 50, 0, 1);   // 2% steps, like the slider
                VolumeControl.Set(to, false);
                return (true, $"Volume {Math.Round(to * 100)}%", "");
            }

            case VoiceIntentKind.DndOn or VoiceIntentKind.DndOff:
            {
                bool on = i.Kind == VoiceIntentKind.DndOn;
                _settings.Update(x => x.DoNotDisturb = on);
                return (true, on ? "Do Not Disturb on" : "Do Not Disturb off", on ? "Bolt keeps notifications quiet" : "");
            }
        }
        return (false, "I can't do that yet", i.Kind.ToString());
    }

    /// <summary>A single chainable command said on its own: show it working, then the result.</summary>
    async void RunAct(VoiceIntent i)
    {
        int session = _session;
        ShowAi(i.Kind == VoiceIntentKind.OpenApp ? IslandStateId.AiThinking : IslandStateId.AiExecuting, Describe(i) + "…");
        var r = await Act(i, waitForWindow: false);
        if (!_ai || session != _session) return;
        if (!r.Ok && r.Detail.StartsWith("declined")) { Kept(); return; }
        if (!r.Ok && HandToPlanner(i, _heard, r.Title)) return;
        if (!r.Ok) { Fail(r.Title, r.Detail, r.Title + "."); return; }
        if (i.Kind is VoiceIntentKind.OpenApp or VoiceIntentKind.OpenUrl) Reply(r.Title, r.Detail, r.Title.Replace("Opened", "Opening") + ".");
        else if (i.Kind == VoiceIntentKind.Tool) Reply(r.Title, r.Detail, r.Title + ".");
        else Done(r.Title, r.Detail);
    }

    void Run(VoiceIntent i, string heard)
    {
        var s = _settings.Current;
        if (Chainable(i.Kind)) { RunAct(i); return; }
        switch (i.Kind)
        {
            case VoiceIntentKind.Cancel:
                Cancelled("voice"); return;

            case VoiceIntentKind.WakeOnly when _relistens < 2 && _phone is null && _agent is { Ready: true }:
                _relistens++;
                Log.Information("Voice: only the wake word was heard — listening again");
                _agent.Listen();
                ShowAi(IslandStateId.AiListening);
                return;
            case VoiceIntentKind.WakeOnly:
                Fail("I'm listening", "Say \"Hey Bolt\", then what you'd like — or both together");
                return;

            case VoiceIntentKind.Unknown when s.AiPlanner && Planner.HasKey:
                RunPlanner(heard);
                return;
            case VoiceIntentKind.Unknown:
                Fail("I can't do that yet", s.AiPlanner ? "Add your own Groq key in Settings › Bolt AI to ask anything" : $"“{Clip(heard, 60)}” isn't a quick command",
                     "Sorry, I can't do that yet.");
                return;

            case VoiceIntentKind.Timer when !s.UtilTimer:
            case VoiceIntentKind.StopTimer when !s.UtilTimer:
                Fail("The timer is off", "Turn it on in Settings › Utilities"); return;
            case VoiceIntentKind.Timer when i.Seconds == 0:
                EndVoice(); OpenTimerSetup(); return;
            case VoiceIntentKind.Timer:
            {
                var d = TimeSpan.FromSeconds(i.Seconds);
                if (CountdownTimer.Going.Count >= CountdownTimer.Max) { Fail("That's too many timers", $"{CountdownTimer.Max} at most", "That's too many timers."); return; }
                var t = CountdownTimer.Go(d, i.Label); _utilFront = UtilKind.Timer; ArmUtil();
                Log.Information("Voice: timer {D} {Name}", d, i.Label);
                string name = t.Name.Length > 0 ? $"{t.Title} timer" : "Timer";
                Reply($"{name} set", CountdownTimer.Going.Count > 1 ? $"{Spoken(d)} · {CountdownTimer.Going.Count} timers" : Spoken(d), $"{name} set for {Spoken(d)}.");
                return;
            }
            case VoiceIntentKind.AddTimer or VoiceIntentKind.PauseTimer or VoiceIntentKind.ResumeTimer:
            {
                var going = CountdownTimer.Going;
                if (going.Count == 0) { Fail("No timer is running", "Say: set a timer for 5 minutes"); return; }
                var meant = VoiceCommands.TimersMeant(i.Arg, going, bySpan: i.Kind != VoiceIntentKind.AddTimer);
                if (meant.Count == 0) { WhichTimer(i, going); return; }
                foreach (var t in meant)
                    if (i.Kind == VoiceIntentKind.AddTimer) t.Add(TimeSpan.FromSeconds(i.Seconds));
                    else if (i.Kind == VoiceIntentKind.PauseTimer) t.Pause();
                    else t.Resume();
                _utilFront = UtilKind.Timer; ArmUtil();
                string left = $"{(going.Count > 1 ? meant[0].Title + ": " : "")}{Spoken(TimeSpan.FromSeconds(Math.Round(meant[0].Remaining.TotalSeconds)))} left";
                string did = i.Kind switch { VoiceIntentKind.AddTimer => "Added", VoiceIntentKind.PauseTimer => "Timer paused", _ => "Timer running" };
                Reply(did, left, $"{did}. {left}.");
                return;
            }
            case VoiceIntentKind.NowPlaying:
                if (_media is not { Title.Length: > 0 } np) { Fail("Nothing is playing", "No app is sharing media with Windows"); return; }
                Reply(np.Title, np.Artist, np.Artist.Length > 0 ? $"{np.Title}, by {np.Artist}." : $"{np.Title}.");
                return;
            case VoiceIntentKind.StopTimer:
            {
                var going = CountdownTimer.Going;
                if (going.Count == 0) { Fail("No timer is running", ""); return; }
                var meant = VoiceCommands.TimersMeant(i.Arg, going);
                if (meant.Count == 0) { WhichTimer(i, going); return; }
                foreach (var t in meant) t.Cancel();
                ArmUtil();
                string gone = meant.Count > 1 ? $"{meant.Count} timers cancelled" : going.Count > 1 || meant[0].Name.Length > 0 ? $"{meant[0].Title} timer cancelled" : "Timer cancelled";
                Reply(gone, "", gone.Replace(" min timer", " minute timer") + ".");
                return;
            }

            case VoiceIntentKind.Stopwatch or VoiceIntentKind.StopStopwatch when !s.UtilStopwatch:
                Fail("The stopwatch is off", "Turn it on in Settings › Utilities"); return;
            case VoiceIntentKind.Stopwatch:
                if (!_stopwatch.Running) _stopwatch.Start();
                _utilFront = UtilKind.Stopwatch; ArmUtil();
                Reply("Stopwatch started", "", "Stopwatch started.");
                return;
            case VoiceIntentKind.StopStopwatch:
                if (!_stopwatch.Active) { Fail("The stopwatch isn't running", ""); return; }
                _stopwatch.Pause(); ArmUtil();
                Reply("Stopwatch stopped", TimeText.Format(_stopwatch.Elapsed, tenths: true), "Stopwatch stopped.");
                return;

            case VoiceIntentKind.Time:
            {
                string t = DateTime.Now.ToString("t");
                Reply($"It's {t}", DateTime.Now.ToString("dddd, d MMMM"), $"It's {t}.");
                return;
            }
            case VoiceIntentKind.Date:
            {
                string d = DateTime.Now.ToString("dddd, d MMMM");
                Reply(d, DateTime.Now.ToString("yyyy"), $"It's {d}.");
                return;
            }

            case VoiceIntentKind.Note:
                if (!s.UtilNotes) { Fail("Notes are off", "Turn them on in Settings › Utilities"); return; }
                Notes.Save(null, i.Arg);
                Reply("Note saved", Clip(i.Arg, 60), "Noted.");
                return;

            case VoiceIntentKind.Screenshot:
                EndVoice();
                try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
                catch (Exception ex) { Log.Warning(ex, "Voice: couldn't open the snipping tool"); }
                return;

            case VoiceIntentKind.ShowClipboard: EndVoice(); ShowClipboard(); return;
            case VoiceIntentKind.ShowNotes: EndVoice(); ShowNotes(); return;
            case VoiceIntentKind.ShowMonitor: EndVoice(); ShowMonitor(); return;
            case VoiceIntentKind.ShowApps: EndVoice(); ShowLauncher(); return;
            case VoiceIntentKind.ShowShelf: EndVoice(); ShowShelf(); return;

        }
    }

    /// <summary>
    /// An installed app by its Start-menu name. A known website ("youtube", "gmail") opens in the browser unless an
    /// app has exactly that name. With waitForWindow it returns once the new window is in front (or after 6 s).
    /// </summary>
    async Task<(bool Ok, string Title, string Detail)> OpenAppAsync(string spoken, bool waitForWindow)
    {
        bool fresh = _apps is not null && DateTime.UtcNow - _appsAt < TimeSpan.FromMinutes(5);
        var apps = fresh ? _apps! : await Task.Run(AppCatalog.All);
        if (!fresh) { _apps = apps; _appsAt = DateTime.UtcNow; }
        var app = VoiceCommands.MatchApp(spoken, apps);
        if (VoiceCommands.Site(spoken) is { } site && (app is null || !VoiceCommands.SameName(app.Name, spoken)))
            return await Act(site, waitForWindow);
        if (app is null)
        {
            // "open my resume": no app or site of that name, so look for a file
            string file = Regex.Replace(spoken, @"^(my|the|that|a)\s+", "");
            var r = await ToolRegistry.RunAsync(new ToolCall("open_file", ("name", file)),
                new ToolContext(_ui, msg => { if (_ai) ShowAi(IslandStateId.AiExecuting, msg); }), _heard);
            if (r.Ok) return (true, r.Title, r.Detail);
            // "open edited": not a file either, so a folder of that name
            r = await ToolRegistry.RunAsync(new ToolCall("open_folder", ("folder", file)),
                new ToolContext(_ui, msg => { if (_ai) ShowAi(IslandStateId.AiExecuting, msg); }), _heard);
            if (r.Ok) return (true, r.Title, r.Detail);
            return (false, $"No app or file called “{Title(spoken)}”", "Check the name in the Start menu");
        }
        ShowAi(IslandStateId.AiExecuting, $"Opening {app.Name}…");
        var shown = WindowFront.ExpectWindow(app.Name, _ui);   // a voice launch would otherwise open behind the current window
        if (!AppCatalog.Launch(app)) return (false, $"{app.Name} didn't open", "Windows refused to start it");
        if (waitForWindow && await Task.WhenAny(shown, Task.Delay(6000)) == shown && shown.Result)
            await Task.Delay(500);   // the window is up; give it a moment before the next step
        return (true, $"Opened {app.Name}", "");
    }

    // ------------------------------------------------------------------ asking first (M3)

    /// <summary>
    /// Risky tools ask through this: the amber card shows the question, Bolt says it, then listens for the answer.
    /// True only on a clear yes (spoken, or a click on Allow); no, Cancel, Esc twice, or 30 s without an answer is no.
    /// </summary>
    Task<bool> AskAsync(string question, string detail) => _ui.InvokeAsync(() =>
    {
        DropAsk();
        if (!_ai) return Task.FromResult(false);
        var tcs = _ask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _askTries = 0;
        _askedAt = Environment.TickCount64;
        // Bolt Watch: the user already said yes to this shut down / restart / sleep when making the watch. Now it
        // counts down instead: it goes ahead after 30 s unless they say stop or click Cancel.
        bool countdown = _askCountdown = _watchPowerOk && PowerQuestion.IsMatch(question);
        if (countdown)
        {
            string doing = Regex.Replace(question.TrimEnd('?'), @"^Put the PC to sleep", "Sleep", RegexOptions.IgnoreCase);
            question = $"{doing} in 30 seconds";
            detail = "Bolt Watch · say stop or click Cancel to keep it on";
        }
        Log.Information("Voice: asking “{Question}”{Countdown}", question, countdown ? " (counting down)" : "");
        ShowAi(IslandStateId.AiConfirm, question, countdown ? detail : detail.Length > 0 ? $"{detail} · say yes or no" : "Say yes or no");
        if (_phone is not null) _phone.Ask(question, detail);
        else if (_settings.Current.VoiceReplies && _agent is { Ready: true }) _agent.Say(countdown ? $"{question}. Say stop to cancel." : question);   // then Spoken → Listen
        else if (!_devSession && _agent is { Ready: true }) _agent.Listen();
        int wait = _phone is null ? 30 : 60;
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(wait) };
        timeout.Tick += (_, _) =>
        {
            timeout.Stop();
            if (_ask != tcs) return;
            Log.Information(countdown ? "Voice: “{Question}” — not stopped in 30 s, going ahead" : "Voice: no answer to “{Question}” in time — nothing done", question);
            _ask = null;
            tcs.TrySetResult(countdown);
        };
        timeout.Start();
        return tcs.Task;
    }).Task.Unwrap();

    static readonly Regex Yes = new(@"^(yes|yeah|yep|yup|ya|yah|sure|ok|okay|do it|go ahead|go on|confirm|allow|delete it|close it|absolutely|of course|correct|right|haan)\b", RegexOptions.IgnoreCase);
    static readonly Regex No = new(@"^(no|nope|nah|don't|do not|dont|cancel|stop|never ?mind|wait|keep it|leave it|not now|nahi)\b", RegexOptions.IgnoreCase);

    /// <summary>What was heard while a question is up.</summary>
    void Answer(string heard)
    {
        if (_ask is not { } tcs) return;
        string s = VoiceCommands.Normalise(heard);
        bool no = No.IsMatch(s), yes = !no && Yes.IsMatch(s);
        Log.Information("Voice: answer “{Heard}” → {What}", heard, yes ? "yes" : no ? "no" : "unclear");
        // a Bolt Watch countdown: silence or noise must not cancel it (the user is often away) — only a clear stop or no
        if (_askCountdown && !yes && !no)
        {
            if (!_devSession && _agent is { Ready: true }) _agent.Listen();
            return;
        }
        if (yes || no)
        {
            _ask = null;
            if (yes) ShowAi(IslandStateId.AiExecuting, "Working…");
            tcs.TrySetResult(yes);
            return;
        }
        if (++_askTries <= 1 && !_devSession && _agent is { Ready: true })   // unclear: ask once more
        {
            ShowAi(IslandStateId.AiConfirm, _content.Line1, "Sorry — say yes or no, or click");
            _agent.Listen();
            return;
        }
        if (_devSession && _askTries <= 1) return;   // typed tests answer with another voice-test.txt
        _ask = null;
        tcs.TrySetResult(false);
    }

    /// <summary>Any pending question ends as "no" (session over, cancelled, or a new question).</summary>
    void DropAsk()
    {
        var t = _ask;
        _ask = null;
        _askCountdown = false;
        _phone?.AskOver();
        t?.TrySetResult(false);
    }

    /// <summary>The user said no: grey "Kept", nothing was changed.</summary>
    void Kept()
    {
        Log.Information("Voice: declined — nothing changed");
        ShowAi(IslandStateId.AiCancelled, "OK, I left it alone");
        if (_phone is not null) _phone.Reply("OK, I left it alone.", true);
        else if (_settings.Current.VoiceReplies && _agent?.Ready == true) _agent.Say("Okay, I left it.");
        EndAfter(1.8);
    }

    void ClickAi(float x, float y)
    {
        switch (_content.Id)
        {
            case IslandStateId.AiConfirm:
            {
                var (cx, cy, cw, ch) = CardBox(_content.ExpandedH);
                var r = AiRects.For(cx, cy, cw, ch);
                if (Hit(r.Allow, x, y) && _ask is { } yes)
                {
                    if (Environment.TickCount64 - _askedAt < 800)   // the card just appeared under the mouse: that click was for something else
                    {
                        Log.Information("Voice: a click right as the question appeared, not taken as yes");
                        return;
                    }
                    _ask = null;
                    Log.Information("Voice: answered with a click → yes");
                    _agent?.Cancel();   // stop listening for the spoken answer
                    ShowAi(IslandStateId.AiExecuting, "Working…");
                    yes.TrySetResult(true);
                }
                else if (Hit(r.Cancel, x, y) && _ask is { } no)
                {
                    _ask = null;
                    Log.Information("Voice: answered with a click → no");
                    _agent?.Cancel();
                    no.TrySetResult(false);
                }
                return;
            }
            case IslandStateId.AiFailed:
                StartListening();   // retry
                return;
            case IslandStateId.AiDone or IslandStateId.AiCancelled:
                EndVoice();
                return;
            default:
                CancelVoice($"click, {Environment.TickCount64 - _hoverAt} ms after the pointer came");
                return;
        }
    }

    public void CancelVoice(string how = "tray")
    {
        if (!_ai) return;
        if (_content.Id is IslandStateId.AiDone or IslandStateId.AiFailed or IslandStateId.AiCancelled) { EndVoice(); return; }
        Cancelled(how);
    }

    // ------------------------------------------------------------------ outcomes

    /// <summary>Speak the answer (if replies are on), then the green tick.</summary>
    void Reply(string title, string detail, string speech)
    {
        _doneTitle = title; _doneDetail = detail; _said = speech;
        _lastReply = (title, detail, speech);
        if (_phone is not null)
        {
            _phone.Reply(ForPhone(title, detail, speech), true, speech, _followUp);
            if (_followUp) ListenForAnswer(); else Done(title, detail);
        }
        else if (_settings.Current.VoiceReplies && _agent?.Ready == true)
        {
            ShowAi(IslandStateId.AiSpeaking, title, detail);
            _agent.Say(speech);
        }
        else if (_followUp) { _doneTitle = title; ListenForAnswer(); }   // replies are off: show the question and listen
        else Done(title, detail);
    }

    void Done(string title, string detail = "")
    {
        Log.Information("Voice: done — {Title} ({Ms} ms from start)", Messages.Masked(title), _aiClock.ElapsedMilliseconds);
        KeepRecent(title, detail);
        _phone?.Reply(ForPhone(title, detail, ""), true);
        ShowAi(IslandStateId.AiDone, title, detail);
        EndAfter(1.8);
    }

    void Fail(string title, string detail, string? speech = null)
    {
        DropAsk();
        _followUp = false;
        Log.Information("Voice: failed — {Title}: {Detail}", title, detail);
        ShowAi(IslandStateId.AiFailed, title, detail);
        if (_phone is not null) _phone.Reply(ForPhone(title, detail, ""), false);
        else if (speech is not null && _settings.Current.VoiceReplies && _agent?.Ready == true) _agent.Say(speech);
        EndAfter(4);
    }

    void Cancelled(string how)
    {
        _session++;   // anything still on its way (a heard sentence, a planner step) sees the session is over
        _planCts?.Cancel();
        _agent?.Cancel();
        DropAsk();
        _followUp = false;
        Log.Information("Voice: cancelled ({How})", how);
        _phone?.Reply("Cancelled.", true);
        ShowAi(IslandStateId.AiCancelled, "Cancelled");
        EndAfter(1.2);
    }

    void EndAfter(double seconds)
    {
        _aiEnd ??= new DispatcherTimer();
        _aiEnd.Stop();
        _aiEnd.Interval = TimeSpan.FromSeconds(seconds);
        _aiEnd.Tick -= AiEndTick; _aiEnd.Tick += AiEndTick;
        _aiEnd.Start();
    }

    void AiEndTick(object? sender, EventArgs e) { _aiEnd?.Stop(); if (_hover && _content.Id == IslandStateId.AiFailed) { _aiEnd?.Start(); return; } EndVoice(); }

    void EndVoice()
    {
        _aiEnd?.Stop();
        if (!_ai) return;
        _ai = false;
        _phone?.Reply("Done. It's on the PC's screen.", true);      // a card, the timer picker, the snipping tool
        _phone = null;
        _followUp = false;
        DropAsk();
        HookEsc(false);
        VoiceLevel.Value = 0;
        _watchPowerOk = false;
        ShowRest();
        _ui.BeginInvoke(DispatcherPriority.Background, RunQueuedWatch);   // a watch that fired while Bolt was busy
    }

    void ShowAi(IslandStateId id, string title = "", string detail = "")
    {
        _eventTs = 0; _activityTimer.Stop(); _clockTimer.Stop(); _collapseTimer.Stop();
        _mediaExpanded = false; _expireOnLeave = false;
        _content = IslandContent.ForAi(id, title, detail);
        if (id is IslandStateId.AiExecuting or IslandStateId.AiThinking or IslandStateId.AiUnderstanding && title != "From your phone") _phone?.Doing(title);
        Push(); StateChanged?.Invoke(id);
    }

    static string Spoken(TimeSpan d)
    {
        var parts = new List<string>();
        if (d.Hours > 0) parts.Add(d.Hours == 1 ? "1 hour" : $"{d.Hours} hours");
        if (d.Minutes > 0) parts.Add(d.Minutes == 1 ? "1 minute" : $"{d.Minutes} minutes");
        if (d.Seconds > 0) parts.Add(d.Seconds == 1 ? "1 second" : $"{d.Seconds} seconds");
        return string.Join(" ", parts);
    }

    static string Title(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpper(w[0]) + w[1..]));
    static string Clip(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    // ------------------------------------------------------------------ Esc twice (only while a session runs)

    delegate IntPtr LowLevelProc(int code, IntPtr w, IntPtr l);
    LowLevelProc? _kbProc;
    IntPtr _kbHook;
    long _lastEsc;

    /// <summary>A low-level keyboard hook that only watches (never swallows) Esc, installed for the session's length.</summary>
    void HookEsc(bool on)
    {
        if (on && _kbHook == IntPtr.Zero)
        {
            _kbProc ??= KeyboardProc;
            _kbHook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _kbProc, Native.Win32.GetModuleHandle(null), 0);
        }
        else if (!on && _kbHook != IntPtr.Zero) { UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
    }

    IntPtr KeyboardProc(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && (w == 0x100 || w == 0x104) && Marshal.ReadInt32(l) == 0x1B)
        {
            long now = Environment.TickCount64;
            if (now - _lastEsc < 800) { _lastEsc = 0; _ui.BeginInvoke(() => CancelVoice("Esc twice")); }
            else _lastEsc = now;
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    void DisposeVoice()
    {
        HookEsc(false);
        if (_hotkey) UnregisterHotKey(_hwnd, HotkeyId);
        _agent?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
}
