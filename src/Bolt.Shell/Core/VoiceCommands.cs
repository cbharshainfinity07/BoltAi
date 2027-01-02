using System.Globalization;
using System.Text.RegularExpressions;
using Bolt.Shell.Sense;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

public enum VoiceIntentKind
{
    Unknown, Cancel, WakeOnly,
    Timer, StopTimer, AddTimer, PauseTimer, ResumeTimer, Stopwatch, StopStopwatch,
    NowPlaying,
    PlayPause, Play, Pause, Next, Previous,
    VolumeUp, VolumeDown, VolumeSet, Mute, Unmute,
    OpenApp, CloseApp, Screenshot, Time, Date, Note,
    ShowClipboard, ShowNotes, ShowMonitor, ShowApps, ShowShelf,
    DndOn, DndOff,
    Tool,   // a PC action run through Tools/ToolRegistry (files, folders, windows); Call says which
    CloseTab, NewTab, ReopenTab, NextTab, PreviousTab, Reload, OpenUrl,
}

/// <summary>
/// What a sentence asks for. Seconds is used by Timer; Number by VolumeSet; Arg holds an app name, note text or URL;
/// Label is what the island shows for a URL ("YouTube · Subscriptions").
/// </summary>
public sealed record VoiceIntent(VoiceIntentKind Kind, int Seconds = 0, int Number = 0, string Arg = "", string Label = "", ToolCall? Call = null);

/// <summary>
/// Phase 6's command parser: plain pattern matching, on this PC, no AI and no internet. It understands a fixed set of
/// short commands; anything else comes back Unknown and Bolt says so honestly (open questions arrive with Phase 7).
/// </summary>
public static partial class VoiceCommands
{
    /// <summary>What Bolt does on a locked PC, where anybody may be asking: nothing that opens, changes, reads out or sends anything.</summary>
    public static bool OkWhenLocked(VoiceIntent i) => i.Kind switch
    {
        VoiceIntentKind.Cancel or VoiceIntentKind.WakeOnly or VoiceIntentKind.Timer or VoiceIntentKind.StopTimer or VoiceIntentKind.AddTimer
            or VoiceIntentKind.PauseTimer or VoiceIntentKind.ResumeTimer or VoiceIntentKind.NowPlaying or VoiceIntentKind.Stopwatch
            or VoiceIntentKind.StopStopwatch or VoiceIntentKind.PlayPause or VoiceIntentKind.Pause or VoiceIntentKind.Next or VoiceIntentKind.Previous
            or VoiceIntentKind.VolumeUp or VoiceIntentKind.VolumeDown or VoiceIntentKind.VolumeSet or VoiceIntentKind.Mute or VoiceIntentKind.Unmute
            or VoiceIntentKind.Time or VoiceIntentKind.Date => true,
        VoiceIntentKind.Play => i.Arg.Length == 0,       // go on playing, not "play X", which opens a website or an app
        VoiceIntentKind.Tool => i.Call?.Name is "time_in" or "weather" or "convert_money" or "my_day" or "lock_pc"
            || i.Call is { Name: "add_watch" } w && w.Arg("when") == "time" && w.Arg("do").Length == 0,          // an alarm or a reminder
        _ => false,
    };

    static readonly Dictionary<string, int> Words = new()
    {
        ["a"] = 1, ["an"] = 1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["fifteen"] = 15, ["twenty"] = 20,
        ["thirty"] = 30, ["forty"] = 40, ["forty-five"] = 45, ["fifty"] = 50, ["sixty"] = 60, ["ninety"] = 90, ["hundred"] = 100,
        ["half"] = -1,
    };

    /// <summary>"Close it", "delete that one": what "it" is, only the request before can tell.</summary>
    public static bool PointsBack(string raw) =>
        Rx(@"^(now |then |and |please |ok )*(close|open|minimi[sz]e|maximi[sz]e|restore|delete|rename|move|copy|put|restart|find|show me)\s+(that one|the other one|the same|it|that|them|those)(?= (to|in|into|on|onto|with|as|from|for me|please|again|now|too|also|back|up|down|there|here|instead|and|then)\b|$)").IsMatch(Normalise(raw));

    /// <summary>
    /// "Actually no, put the name back", "change it back", "undo that": the last change is to go. Left to the AI, which hadn't been told what came
    /// before, "put the name back" renamed another file of the user's and undid that (2026-12-26).
    /// </summary>
    public static bool TakesBack(string raw) => Back.IsMatch(raw.Replace('’', '\'').Trim());
    static readonly Regex Back = new(@"^\W*(?:(?:hey|ok|okay|oh|bolt|actually|no|nope|wait|sorry|please|that's wrong|not that|i changed my mind)[\s,.!]+)*(?:(?:put|change|move|rename|bring) (?:it|that|them|(?:the|its|that) (?:old |original )?(?:name|file|folder|files|folders)|everything)(?: name)? back(?: again)?(?: to (?:how|what|where|the way) it was(?: before)?| to the (?:old|original) (?:name|place|folder))?|(?:undo|revert|reverse) (?:it|that|this|the (?:last )?(?:change|rename|move|rename|renaming)|what you (?:just )?did)|(?:give it|bring back|restore) (?:its|the) (?:old|original|previous) name(?: back)?|i want the (?:old|original) name back)(?: please)?[\s.!]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A request that leans on the one before: "and tomorrow?", "what about Mumbai", "make it 40", or just a word or two.</summary>
    public static bool IsFollowUp(string raw)
    {
        string s = Normalise(raw);
        return PointsBack(raw) || s.Split(' ').Length <= 3
            || Rx(@"^(and|also|what about|how about|now|then|but|no|nope|yes|actually|wait|sorry|i meant?|not that|same|again|why|really|are you sure|what else|the other)\b").IsMatch(s)
            || s.Split(' ').Length <= 8 && Rx(@"\b(it|that|them|there|those|these|he|she|they|his|her|its|their|instead|again|too|as well|the same)\b").IsMatch(s);
    }

    /// <summary>The time or date somewhere else or on another day: "what time is it in New York", "what's the date tomorrow".</summary>
    public static bool OtherTime(string raw)
    {
        string s = raw.ToLowerInvariant();
        return Rx(@"\b(time|date|day)\b").IsMatch(s)
            && Rx(@"\b(time|date|day|it|now)\b.*\b(in|at|for|of|on|when|if|after|before|from|tomorrow|yesterday|next|last|this|until)\b(?! (the )?(moment|minute|morning|afternoon|evening|here)\b)(?! (it|today)\b)").IsMatch(s)
            && Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?(what|what's|whats|tell me|do you know|can you tell me|when)\b").IsMatch(s);
    }

    /// <summary>
    /// "Don't cancel the timer", "open calculator, actually never mind", "make a folder called apples, sorry, I mean oranges": the
    /// patterns below only see "cancel the timer" and "open calculator" (they really did open it, 2026-12-23), so such a
    /// sentence is read whole by the AI and nothing runs before that.
    /// </summary>
    public static bool NeedsThought(string raw)
    {
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|no|and|but|whatever you do)\W+)*").Replace(raw.ToLowerInvariant().Replace('’', '\''), "");
        if (Rx(@"^(don't|do not|dont) (forget|show( me)?( any)? notifications)\b").IsMatch(s)) return false;   // "don't forget I like tea" is a wish of its own
        if (Rx(@"^(how|when|what|what's|is|did|does|do|why|will|tell me (how|when))\b.*\b(timers?|stop ?watch|count ?down)\b").IsMatch(s)) return true;   // "how much time is left on that timer" opened the timer's setup
        return Rx(@"^(don't|do not|dont|never)\b(?! ?mind\W*$)").IsMatch(s)
            || Rx(@"(,|\.|\band|\bbut)\s+(please )?(don't|do not|dont)\b").IsMatch(s)
            || Rx(@"\w[,.;?!]+\s*(actually|no|nope|wait|sorry|never ?mind|forget it|scratch that)\b").IsMatch(s)
            || Rx(@"\w\W+(no wait|wait no|actually no|actually never ?mind|i mean|i meant|scratch that|on second thoughts?)\b").IsMatch(s);
    }

    /// <summary>
    /// What Bolt answers by itself, with nothing done and nothing sent to the AI: a plain "don't mute my laptop" (the AI once tried to
    /// set the volume, 2026-12-23), and how long the timer has left. Null for anything else.
    /// </summary>
    public static string? OwnAnswer(string raw)
    {
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|no|whatever you do)\W+)*").Replace(raw.ToLowerInvariant().Replace('’', '\''), "").TrimEnd('.', '!', '?', ' ');
        if (Rx(@"^(don't|do not|dont|never) (you )?(dare )?(ever )?(open|close|delete|remove|shut|restart|reboot|cancel|stop|mute|unmute|play|pause|send|change|set|move|rename|turn|switch|log|lock|empty|start|touch|do)\b").IsMatch(s)
            && !Rx(@"[,.;]|\b(but|and|instead|until|till|unless|if|when|after|before|just|only|let)\b").IsMatch(s))
            return "OK, I won't";
        if (Rx(@"^(?:what|which|how many|list|show(?: me)?|tell me|are there(?: any)?|do i have(?: any)?|is there)(?: (?:my|the|all|a|any))* timers?(?: (?:do i have|are (?:there|running|set|on|going|left)|have i set|is running|running|i have|set|on|going|left|now|right now|still))*$|^how are my timers(?: doing)?$").IsMatch(s)
            || Rx(@"\btimers?\b").IsMatch(s) && Rx(@"^(how (much|long|many)\b.*\b(left|remaining|remain|to go|more|longer|until|till)\b|how long (is|does|until|till)\b|(what's|is there|what is) .*\b(left|remaining)\b|when (does|will|is) )").IsMatch(s))
        {
            var going = CountdownTimer.Going;
            if (going.Count == 0) return "No timer is running";
            if (going.Count > 1)
            {
                if (TimersMeant(s, going) is { Count: 1 } meant) return $"{meant[0].Title}: {TimeLeft(meant[0])}";
                return $"You have {going.Count} timers. {string.Join(". ", going.Take(5).Select(x => $"{x.Title}: {TimeLeft(x)}"))}";
            }
            return TimeLeft(going[0]);
        }
        return null;
    }

    static string TimeLeft(CountdownTimer t)
    {
            var left = t.Remaining;
            var parts = new[] { (left.Days * 24 + left.Hours, "hour"), (left.Minutes, "minute"), (left.TotalHours >= 1 ? 0 : left.Seconds, "second") }
                .Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}{(x.Item1 == 1 ? "" : "s")}").ToList();
            return parts.Count == 0 ? "The timer is just finishing" : $"{string.Join(" ", parts)} left{(t.State == TimerState.Paused ? ", and it's paused" : "")}";
    }

    // ------------------------------------------------------------------ several timers

    const string Spans = @"\bhalf an hour\b|\ban hour and a half\b|\b\S+ ?(?:hours?|hrs?|minutes?|mins?|seconds?|secs?)\b(?: and a half\b)?";

    /// <summary>"set a pasta timer for 8 minutes", "10 minute timer for the pizza", "a timer for 5 minutes to check the oven" → what it is for; else empty.</summary>
    public static string TimerName(string raw)
    {
        string s = Rx(@"\s+").Replace(Rx(Spans).Replace(Normalise(raw), " "), " ").Trim();
        var m = Rx(@"\btimer(?: (?:for|of|to|and|on|from now|from|please|now|called|named|labell?ed)(?![\w']))*(?: (?:the|my|a|an|some))?(?: (?<n>.+))?$").Match(s);
        string n = m.Groups["n"].Value;
        if (n.Length == 0)
            n = Rx(@"^(?:set|start|create|make|give|get|put|add|begin|run|i need|i want|i'd like|need)?(?: me)?(?: on| up| going)?(?: ?\b(?:another|an?|the|my|one more|new|second|third|quick|little|short|countdown|minute|kitchen)\b)*(?: ?(?<n>\b.+?))? timer\b").Match(s).Groups["n"].Value;
        n = Rx(@"^(?:for|of|to|the|my|an?) | (?:please|now|for|of|and)$").Replace(n.Trim(), "").Trim();
        return n.Length is < 2 or > 28 || n.Split(' ').Length > 5 || Number(n) is not null || Rx(@"\d|%|\b(and|then|timer|minutes?|hours?|seconds?|when|if|it|that|this|long|set|start)\b").IsMatch(n) ? "" : n;
    }

    /// <summary>Which of the running timers a sentence is about: by name, by "all", or by the time it was set for ("the 10 minute timer"). Empty when that doesn't settle it.</summary>
    public static List<CountdownTimer> TimersMeant(string s, IReadOnlyList<CountdownTimer> going, bool bySpan = true)
    {
        s = " " + Normalise(s) + " ";
        if (Rx(@"\b(all|every|both|everything)\b").IsMatch(s) || Rx(@"^ (cancel|stop|end|clear|delete|remove|pause|resume) (?:(?:the|my) )?timers $").IsMatch(s)) return [.. going];
        var named = going.Where(t => t.Name.Length > 0 && s.Contains($" {t.Name} ", StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 0) return named;
        if (bySpan && Duration(s) is > 0 and var secs && going.Where(t => Math.Abs(t.Duration.TotalSeconds - secs) < 1).ToList() is { Count: > 0 } same) return same;
        if (Rx(@"\b(first|next|shortest)\b").IsMatch(s)) return [.. going.Take(1)];
        if (Rx(@"\b(last|longest)\b").IsMatch(s)) return [.. going.TakeLast(1)];
        return going.Count == 1 ? [.. going] : [];
    }

    /// <summary>"What did you say?", "repeat that": the last answer once more.</summary>
    public static bool AsksRepeat(string raw) =>
        Rx(@"^(?:sorry |pardon |huh )?(?:(?:repeat|say) (?:that|it)(?: again)?|repeat|come again|pardon(?: me)?|what did you (?:just )?say|what was that|once more|one more time|say again|i didn't (?:hear|catch|get) (?:that|you))$").IsMatch(Normalise(raw));

    // ------------------------------------------------------------------ while an alarm or a timer rings

    /// <summary>"snooze", "snooze for 5 minutes", "ten more minutes" → minutes; null when it's about something else.</summary>
    public static int? Snooze(string raw)
    {
        // "ten more minutes" → "ten minutes"
        string s = Rx(@"\b(more|another|extra|longer|please|just|only|again|the alarm|my alarm|the timer|alarm|it|that|a bit|a little|now)\b").Replace(Normalise(raw), " ");
        s = Rx(@"\s+").Replace(s, " ").Trim();
        bool plain = Rx(@"^(?:(?:snooze|snooz|snoozed|let me (?:sleep|snooze)|(?:remind me |tell me |ask me )?later)(?: (?:for|in))*|give me)?(?: ?(?:for|in)? ?(?:an?|half an|\S+) (?:minutes?|mins?|hours?))?$").IsMatch(s);
        int secs = Duration(s);
        if (!plain || s.Length == 0 || secs == 0 && !Rx(@"snooz|sleep|later").IsMatch(s)) return null;
        return Math.Clamp(secs == 0 ? 10 : (secs + 59) / 60, 1, 180);
    }

    /// <summary>"stop", "OK", "I'm up": the ringing should end, and nothing else is wanted.</summary>
    public static bool StopsRing(string raw) =>
        Rx(@"^(?:(?:ok|okay|alright|all right|yes|yeah|no) )?(?:stop|cancel|dismiss|quiet|be quiet|silence|shut up|shush|hush|enough|that's enough|off|done|got it|i heard(?: you)?|i'm (?:up|awake|here|coming)|i am (?:up|awake|here)|ok|okay|alright|yes|yeah|thanks|thank you|(?:turn|switch|shut) (?:off|it off|that off|(?:the|my) (?:alarm|timer|sound|noise) off)(?: (?:it|that|the alarm|the timer|my alarm|my timer))?|(?:stop|cancel|dismiss|end|mute|silence) (?:it|that|this|ringing|the ringing|the alarm|the timer|my alarm|my timer|the noise|the sound|alarm|timer|beeping|the beeping))(?: (?:now|please|thanks|thank you|bolt))*$").IsMatch(Normalise(raw));

    static VoiceIntent Keys(string keys) => new(VoiceIntentKind.Tool, Call: new ToolCall("press_keys", ("keys", keys)));

    /// <summary>"In too minutes", "for for hours": numbers that speech to text wrote as other words.</summary>
    internal static string NumbersHeard(string raw)
    {
        const string unit = @"(?=(?:second|minute|hour|day|week|month)s\b)";
        raw = Rx($@"\b(in|after|for|every|next) (?:too|to) {unit}").Replace(raw, "$1 2 ");
        return Rx($@"\b(in|after|for|every|next) for {unit}").Replace(raw, "$1 4 ");
    }

    /// <summary>More letters than this is no request (four minutes of talk); a phone could send any length, and 17,000 took 2 seconds to read.</summary>
    public const int Longest = 3000;

    /// <summary>"५ मिनट", "٥": the digits of other scripts, as a phone's keyboard may type them, as 0 to 9. \d finds them and int.Parse can't read them.</summary>
    public static string PlainDigits(string s) => s.Any(c => c > 127 && char.IsDigit(c))
        ? string.Concat(s.Select(c => c > 127 && char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c)) : s;

    public static VoiceIntent Parse(string raw)
    {
        raw = NumbersHeard(PlainDigits(raw));
        string s = Normalise(raw);
        if (s.Length == 0)   // only "Hey Bolt" was heard: the user called again because they didn't notice the wake
            return new(Rx(@"[a-z]").IsMatch(raw.ToLowerInvariant()) ? VoiceIntentKind.WakeOnly : VoiceIntentKind.Unknown);

        if (s is "stop" or "cancel" or "never mind" or "nevermind" or "forget it" or "nothing" or "stop listening" or "stop everything" or "stop it" or "stop that")
            return new(VoiceIntentKind.Cancel);
        if (TakesBack(raw)) return Call("undo_last");
        if (NeedsThought(raw)) return new(VoiceIntentKind.Unknown, Arg: raw.Trim());
        if (OwnRequests.For(raw, DateTime.Now) is { } own) return new(VoiceIntentKind.Tool, Call: own);   // alarms, reminders, weather, clocks
        if (IsWatchRequest(raw)) return new(VoiceIntentKind.Unknown, Arg: raw.Trim());   // Bolt Watch: the AI sets it up, nothing runs now

        if (NamedSite(raw) is { } named) return Site(named) ?? Url("https://" + named, named);
        // the user presses the button themself: a voice alone never takes a picture with the camera
        if (Rx(@"^(?:take|click|shoot) (?:a |my |me a )?(?:selfie|photo|picture|pic)(?: of (?:me|us|myself))?(?: with (?:my |the )?(?:camera|webcam))?$").IsMatch(s)) return new(VoiceIntentKind.OpenApp, Arg: "camera");
        if (Mail(s) is { } mail) return mail;
        if (Everyday(s) is { } plain) return plain;
        if (SeveralApps(s)) return new(VoiceIntentKind.Unknown, Arg: raw.Trim());   // "open word and excel": two steps, not one file

        // timer / stopwatch
        const string which = @"(?:(?:the|my|all|both|every|of|those|these) )*(?:[\w' ]{1,30} )?timers?";
        if (Rx(@"\b(cancel|stop|end|clear) (the )?timer\b").IsMatch(s) || Rx($@"^(cancel|stop|end|clear|delete|remove|turn off|kill) {which}$").IsMatch(s)) return new(VoiceIntentKind.StopTimer, Arg: s);
        if (Rx($@"^(pause|hold) {which}$").IsMatch(s)) return new(VoiceIntentKind.PauseTimer, Arg: s);
        if (Rx($@"^(resume|continue|unpause|restart) {which}$").IsMatch(s)) return new(VoiceIntentKind.ResumeTimer, Arg: s);
        if (Rx($@"^(add|give me|put) .*\b(to|on|onto) {which}$|^(extend|increase) {which} by ").IsMatch(s) && Duration(s) is > 0 and var more)
            return new(VoiceIntentKind.AddTimer, Seconds: more, Arg: s);
        if (Rx(@"\b(stop|reset|end|cancel) (the )?stop ?watch\b").IsMatch(s)) return new(VoiceIntentKind.StopStopwatch);
        if (Rx(@"\bstop ?watch\b").IsMatch(s)) return new(VoiceIntentKind.Stopwatch);
        if (Rx(@"\btimer\b|\bremind me in\b|\bcount ?down\b").IsMatch(s) || Rx(@"^(\S+ )?(minutes?|seconds?|hours?) timer").IsMatch(s))
        {
            int secs = Duration(s);
            return secs > 0 ? new(VoiceIntentKind.Timer, Seconds: secs, Label: TimerName(raw)) : new(VoiceIntentKind.Timer);
        }

        // browser tabs (sent as keys to the browser window, see Browser.cs)
        if (Rx(@"\b(reopen|restore|bring back|undo clos\w*|open (the )?(last )?closed)\b.*\btab\b|\btabs?\b.*\bback\b").IsMatch(s)) return new(VoiceIntentKind.ReopenTab);
        if (Rx(@"^(close|shut|kill|get rid of|lose)( this| the| that| my)?( current)? (tab|page)$|\bclose (the |this |that )?(current )?tab\b").IsMatch(s)) return new(VoiceIntentKind.CloseTab);
        if (Rx(@"\b(new|another|fresh|blank|empty) tab\b").IsMatch(s)) return new(VoiceIntentKind.NewTab);
        if (Rx(@"\b(next|right) tab\b|\btab (on |to )?the right\b").IsMatch(s)) return new(VoiceIntentKind.NextTab);
        if (Rx(@"\b(previous|left) tab\b|\btab (on |to )?the left\b").IsMatch(s)) return new(VoiceIntentKind.PreviousTab);
        if (Rx(@"^(reload|refresh)( (the|this) (page|tab|site|website))?$").IsMatch(s)) return new(VoiceIntentKind.Reload);

        // YouTube pages and searches, Google searches, known websites
        if (YouTube(s) is { } yt) return yt;
        var sp = Rx(@"^(play|search|find|put on|look up)( for)? (.+?) (on|in|with)( the| my| one)? spotify$").Match(s);   // "on one spotify": a misheard "song on"
        if (sp.Success && Query(sp.Groups[3].Value) is { Length: > 0 } spq)
            return Url("spotify:search:" + Uri.EscapeDataString(spq), $"Spotify · {spq}");
        if (Site(s) is { } bare) return bare;   // "google maps", "gmail"
        if (WatchAction(s) is { } watch) return watch;   // Bolt Watch: list / stop
        if (MemoryAction(s, raw) is { } mem) return mem;   // remember / forget / shortcuts (M5)
        if (SystemAction(s) is { } sys) return sys;   // Wi-Fi, Bluetooth, brightness, dark mode, Settings pages (M4)
        if (UiAction(s, raw) is { } ui) return ui;     // type, press keys, click buttons in apps (M4)
        if (PcAction(s) is { } pc) return pc;   // files, folders, windows (M1)
        var gs = Rx(@"^(search|google|look up)( (?:the )?(?:web|internet|google|net)(?= for\b| about\b)| up)?( for| about| up)? (.+?)( on google| on the web| online)?$").Match(s);
        if (gs.Success && !Rx(@"^(youtube|the web|online|google|chrome)$").IsMatch(gs.Groups[4].Value))
            return Google(gs.Groups[4].Value);
        var site = Rx(@"^(go to|visit|take me to|navigate to|open up|open|show me)( the)? (.+?)( website| site| home ?page| dot com| com)?$").Match(s);
        if (site.Success && Site(site.Groups[3].Value) is { } known && !site.Groups[1].Value.StartsWith("open"))
            return known;   // "open X" stays OpenApp: an installed app of that name wins, the site is the fallback

        // keys everybody knows, for the window in front
        if (Rx(@"^(go back|go back a page|back|go to the previous page)$").IsMatch(s)) return Keys("alt+left");
        if (Rx(@"^(go forward|go forward a page)$").IsMatch(s)) return Keys("alt+right");
        if (Rx(@"^(scroll|page) (down|up)( a bit| more| the page)?$").Match(s) is { Success: true } sc) return Keys(sc.Groups[2].Value == "up" ? "pageup" : "pagedown");
        if (Rx(@"^copy (that|this|it)$").IsMatch(s)) return Keys("ctrl+c");
        if (Rx(@"^paste( (that|this|it)( here)?| here)?$").IsMatch(s)) return Keys("ctrl+v");

        // media
        if (Rx(@"^(what|which) (song|track|music) (is )?(this|that|it|playing)( is it| playing| now)*$|^(what's|what is|whats) (playing|this song|the song|the name of (this|the) song|this track)( called| now| right now)*$|^who (sings|is singing|sang|is) this( song)?$|^name (this|that) (song|track)$").IsMatch(s)) return new(VoiceIntentKind.NowPlaying);
        if (Rx(@"^(next|skip)( (song|track|one))?$|\b(next|skip (this|the)?) ?(song|track)\b|^skip( it)?$").IsMatch(s)) return new(VoiceIntentKind.Next);
        if (Rx(@"\b(previous|last|go back a) (song|track)\b|^previous$").IsMatch(s)) return new(VoiceIntentKind.Previous);
        if (Rx(@"^(pause|stop)( (the )?(music|song|track|video|playback|it))?$").IsMatch(s)) return new(VoiceIntentKind.Pause);
        if (Rx(@"^(play|resume|continue)( (the )?(music|song|track|video|playback|it))?$").IsMatch(s)) return new(VoiceIntentKind.Play);
        if (Rx(@"^(play pause|toggle (the )?music)$").IsMatch(s)) return new(VoiceIntentKind.PlayPause);

        // volume
        if (Rx(@"\bunmute\b").IsMatch(s)) return new(VoiceIntentKind.Unmute);
        if (Rx(@"\bmute\b").IsMatch(s)) return new(VoiceIntentKind.Mute);
        var vs = Rx(@"\b(volume|sound)\b.*?\b(to|at)\s+(\S+)( percent| %)?").Match(s);
        if (vs.Success && Number(vs.Groups[3].Value) is int pct and >= 0 and <= 100) return new(VoiceIntentKind.VolumeSet, Number: pct);
        if (Rx(@"^(?:(?:set |put |turn )?(?:the )?(?:volume|sound) (?:to |at |up to |on )?(?:the )?(?:max|maximum|full|highest)|(?:max|maximum|full|highest) (?:volume|sound))$").IsMatch(s)) return new(VoiceIntentKind.VolumeSet, Number: 100);
        var v0 = Rx(@"^(?:set |put |turn )?(?:the )?(?:volume|sound)(?: level)? (\S+?)(?: ?percent| ?%)?$").Match(s);      // "volume 40"
        if (v0.Success && Number(v0.Groups[1].Value) is int p0 and >= 0 and <= 100) return new(VoiceIntentKind.VolumeSet, Number: p0);
        if (Rx(@"\b(volume|sound) up\b|\b(turn it|turn the volume|turn the sound|make it) (up|louder)\b|^louder$|\bincrease (the )?volume\b").IsMatch(s)) return new(VoiceIntentKind.VolumeUp);
        if (Rx(@"\b(volume|sound) down\b|\b(turn it|turn the volume|turn the sound|make it) (down|quieter|softer)\b|^(quieter|softer)$|\b(decrease|lower) (the )?volume\b").IsMatch(s)) return new(VoiceIntentKind.VolumeDown);

        if (Rx(@"(turn|switch) off do not disturb|do not disturb off|(disable|end|stop) do not disturb").IsMatch(s)) return new(VoiceIntentKind.DndOff);
        if (Rx(@"do not disturb|don't disturb me|focus mode").IsMatch(s)) return new(VoiceIntentKind.DndOn);

        // screens of the island
        if (Rx(@"\b(show|open)( me)? (my |the )?clipboard\b").IsMatch(s)) return new(VoiceIntentKind.ShowClipboard);
        if (Rx(@"\b(show|open)( me)? (my |the )?notes\b").IsMatch(s)) return new(VoiceIntentKind.ShowNotes);
        if (Rx(@"\b(show|open)( me)? (the )?(system monitor|cpu|memory|performance|system stats)\b|\bhow (busy|hot) is (my|the) (pc|computer|cpu)\b").IsMatch(s)) return new(VoiceIntentKind.ShowMonitor);
        if (Rx(@"\b(show|open)( me)? (my |the )?(apps|app launcher|launcher)\b").IsMatch(s)) return new(VoiceIntentKind.ShowApps);
        if (Rx(@"\b(show|open)( me)? (my |the )?(shelf|file shelf)\b").IsMatch(s)) return new(VoiceIntentKind.ShowShelf);

        // notes
        var note = Rx(@"^(take a note|make a note|note|write down|remember)( to (?:self|myself))?(?: that| to)?[,:]?\s+(.+)$").Match(s);
        if (note.Success) return new(VoiceIntentKind.Note, Arg: Tidy(raw, note.Groups[3].Value));

        if (Rx(@"\b(take|grab) a screenshot\b|^screenshot$|\bscreen ?shot\b|\bsnip\b|^(?:take|capture) (?:a )?(?:picture|photo|pic|image) of (?:my |the |this )?screen$").IsMatch(s)) return new(VoiceIntentKind.Screenshot);
        if (OtherTime(raw)) return new(VoiceIntentKind.Unknown, Arg: raw.Trim());
        if (Rx(@"\bwhat( is|'s) the time\b|\bwhat time is it\b|^time$").IsMatch(s)) return new(VoiceIntentKind.Time);
        if (Rx(@"\bwhat( is|'s) (the |today's )?date\b|\bwhat day is (it|today)\b").IsMatch(s)) return new(VoiceIntentKind.Date);

        var open = Rx(@"^(open|launch|start|run)\s+(the )?(.+?)( app)?$").Match(s);
        // "open that file", "open it", "open something": no name to look for. Matching it to an app opened
        // "File Explorer.lnk" (2026-12-08); left Unknown, the AI asks which one.
        if (open.Success && Rx(@"^(that|this|it|something|anything|some|a|one|those|these)( (file|thing|one|document|doc|stuff|folder|app|program|window|pdf|picture|photo|video))?$").IsMatch(open.Groups[3].Value))
            return new(VoiceIntentKind.Unknown);
        // "open calculator, work out 125 divided by 5 and tell me the answer" opened Calculator and stopped (2026-12-09):
        // an app name with more to do after it goes to the AI
        if (open.Success && Rx(@"\b(and|then|after that|work out|calculate|tell me|type|press|click|search|play|write|find)\b").IsMatch(open.Groups[3].Value))
            return new(VoiceIntentKind.Unknown, Arg: raw.Trim());
        if (open.Success) return new(VoiceIntentKind.OpenApp, Arg: open.Groups[3].Value);
        var close = Rx(@"^(close|quit|exit)\s+(the |my |your )?(.+?)( app)?$").Match(s);
        if (close.Success) return Call("close_app", ("app", close.Groups[3].Value));   // asks first (M3)

        return new(VoiceIntentKind.Unknown, Arg: raw.Trim());
    }

    /// <summary>Lower case, no punctuation, no "hey Bolt" / "please" / "can you".</summary>
    public static string Normalise(string raw)
    {
        string s = raw.ToLowerInvariant().Replace('’', '\'');
        s = Rx(@"[^\w\s'%-]").Replace(s, " ");
        s = Rx(@"\s+").Replace(s, " ").Trim();
        // The wake word again, as speech to text actually writes it when it's said fast:
        // "Hey, Bolt", "Hey bold", "Hey vault", "Heybolt", "Bolt?". Sound-alikes only count after a greeting, so a
        // command can still start with "both" or "bold".
        s = Rx(@"^((hey|hi|hay|here|hear|okay|ok|oh|a) )(bolt|bolts|boult|bold|boat|bolt's|volt|vault|bowl|both|bot|bot's|bort|burt|bert|board|bored)\b ?").Replace(s, "");
        s = Rx(@"^(bolt|bolts|boult|heybolt|hebolt|abolt)\b ?").Replace(s, "");
        s = Rx(@"\b(yt|you tube)\b").Replace(s, "youtube");
        for (bool again = true; again;)
        {
            again = false;
            foreach (var p in new[] { "hey bolt ", "hi bolt ", "okay bolt ", "ok bolt ", "bolt ","please ", "can you ", "could you ", "would you ", "i want to ", "i'd like to ", "go ahead and ", "just " })
                if (s.StartsWith(p)) { s = s[p.Length..]; again = true; }
        }
        foreach (var p in new[] { " please", " for me", " bolt", " now" })
            if (s.EndsWith(p)) s = s[..^p.Length];
        return s.Trim();
    }

    /// <summary>
    /// "search for the mail of major league hacking in gmail and show me the latest": Gmail's own search, newest first. That was a Google web search
    /// once (2026-12-31), and the AI clicking its way through Gmail ran into its limits.
    /// </summary>
    static VoiceIntent? Mail(string s)
    {
        const string mails = @"(?:e-?mails?|e mails?|mails?)", box = @"(?:gmail|g mail|google mail|inbox|mailbox|e-?mails?|mails?)", newest = @"(?:latest|newest|last|recent|most recent|new|unread)";
        s = Rx(@"^(?:ok|okay|okk|so|now|like|and) ").Replace(s, "");
        int before = s.Length;
        s = Rx(@"^(?:open|go to|go in|check)(?: up)?(?: (?:google )?chrome(?: and)?(?: then)?(?: open| go to)?)? (?:my )?(?:gmail|g mail|google mail)(?: com)?(?: and then| and| then)? ").Replace(s, "");
        bool gmail = s.Length < before || Rx(@"g ?mail").IsMatch(s);
        // "... and show me the latest email of that": the newest is on top anyway
        s = Rx($@" (?:and then|and|then) (?:show|shoe|open|get|give|read|tell)(?: me)?(?: the| its| his| her| their)? ?{newest}(?: one| {mails})?(?: (?:of|from|by) (?:that|it|them|this))?$").Replace(s, "");
        const string verb = @"(?:search|find|look|look up|check|show|shoe|get|open|give|read|bring|see)(?: me)?(?: up)?(?: for)?";
        var m = Rx($@"^{verb}(?: (?:my|the|all|any|a|an|if there (?:is|are)))*(?<n>(?: {newest})*) {mails} (?<p>of|from|by|about|like|regarding|on) (?<q>.+)$").Match(s);
        // "show me the email of john" may well mean his address
        if (m.Success && m.Groups["p"].Value == "of" && !gmail && m.Groups["n"].Length == 0 && !Rx(@"^(?:search|look)|mails").IsMatch(s)) return null;
        if (!m.Success) m = Rx($@"^(?:search|look|find|check)(?: in| through)?(?: my)? {box} (?<p>for|from|about) (?<q>.+)$").Match(s);
        if (!m.Success) m = Rx($@"^(?:search|find|look up|look for|look)(?: for)? (?<q>.+?) (?:in|on|inside)(?: my| the)? {box}$").Match(s);
        if (!m.Success) m = Rx($@"^{verb}(?: my| the)? (?<q>.+?)(?:'s)?(?: the)? {newest} {mails}(?: (?:in|on|from)(?: my)? {box})?$").Match(s);
        if (!m.Success) m = Rx($@"^(?:is there|are there|do i have|have i got|did i get)(?: any| a| an)?(?: new| unread| recent)? {mails} (?<p>from|of|about|like|by) (?<q>.+)$").Match(s);
        if (!m.Success) return null;
        string q = Rx(@"(?: (?:in|on|from|at)(?: my| the)? (?:gmail|g mail|google mail|inbox|mailbox)(?: com)?| com)$").Replace(m.Groups["q"].Value.Trim(), "").Trim();
        q = Rx(@"^(?:the|my|a|an) |'s$").Replace(q, "");
        if (q.Length < 2 || q.Split(' ').Length > 7 || Rx(@"\b(?:and|then|address|reply|delete|send|forward|it|that|them|him|her|me|today|yesterday|week|month|year|gmail)\b").IsMatch(q)) return null;
        if (Rx($@"^(?:{newest}|my|any|all)$").IsMatch(q)) return null;
        string ask = m.Groups["p"].Value is "from" or "by" ? $"from:({q})" : q;
        return Url("https://mail.google.com/mail/u/0/#search/" + Uri.EscapeDataString(ask), $"Gmail · {q}, newest first");
    }

    static VoiceIntent Google(string q) => Url("https://www.google.com/search?q=" + Uri.EscapeDataString(q), $"Google · {q}");

    static VoiceIntent Url(string url, string label) => new(VoiceIntentKind.OpenUrl, Arg: url, Label: label);

    /// <summary>Websites Bolt opens by name. "open X" uses these only when no installed app is called X.</summary>
    static readonly Dictionary<string, (string Url, string Label)> Sites = new()
    {
        ["youtube"] = ("https://www.youtube.com/", "YouTube"), ["google"] = ("https://www.google.com/", "Google"),
        ["gmail"] = ("https://mail.google.com/", "Gmail"), ["my email"] = ("https://mail.google.com/", "Gmail"),
        ["my mail"] = ("https://mail.google.com/", "Gmail"), ["my inbox"] = ("https://mail.google.com/", "Gmail"),
        ["google drive"] = ("https://drive.google.com/", "Google Drive"), ["drive"] = ("https://drive.google.com/", "Google Drive"),
        ["google maps"] = ("https://maps.google.com/", "Google Maps"), ["maps"] = ("https://maps.google.com/", "Google Maps"),
        ["github"] = ("https://github.com/", "GitHub"), ["wikipedia"] = ("https://www.wikipedia.org/", "Wikipedia"),
        ["reddit"] = ("https://www.reddit.com/", "Reddit"), ["netflix"] = ("https://www.netflix.com/", "Netflix"),
        ["instagram"] = ("https://www.instagram.com/", "Instagram"), ["facebook"] = ("https://www.facebook.com/", "Facebook"),
        ["twitter"] = ("https://x.com/", "X"), ["x"] = ("https://x.com/", "X"), ["linkedin"] = ("https://www.linkedin.com/", "LinkedIn"),
        ["whatsapp"] = ("https://web.whatsapp.com/", "WhatsApp Web"), ["whatsapp web"] = ("https://web.whatsapp.com/", "WhatsApp Web"),
        ["amazon"] = ("https://www.amazon.com/", "Amazon"), ["outlook"] = ("https://outlook.live.com/", "Outlook"),
        ["chatgpt"] = ("https://chatgpt.com/", "ChatGPT"), ["claude"] = ("https://claude.ai/", "Claude"),
    };

    /// <summary>"a justin bieber song" → "justin bieber": the words a music search needs.</summary>
    static string Query(string q)
    {
        q = Rx(@"'s\b").Replace(q.Trim(), "");   // "justin bieber's song" → "justin bieber song"
        q = Rx(@"^(a|an|some|the|any|me|my)\s+").Replace(q, "");
        q = Rx(@"\s+(song|songs|track|tracks|music|playlist|album)$").Replace(q, "");
        q = Rx(@"^(song|songs|music|track) (by|from)\s+").Replace(q, "");
        return q.Trim();
    }

    /// <summary>
    /// Parses the parts of a chain. A part that names no app takes the one opened just before it:
    /// "open spotify and play a justin bieber song" → open Spotify, then search Spotify for "justin bieber".
    /// </summary>
    public static List<VoiceIntent> ParseChain(List<string> parts)
    {
        var list = new List<VoiceIntent>();
        string app = "";
        foreach (var part in parts)
        {
            var i = Parse(part);
            if (i.Kind == VoiceIntentKind.Unknown && app is "spotify" or "youtube" && StartsWithVerb(part))
                i = Parse($"{Normalise(part)} on {app}");
            if (i.Kind == VoiceIntentKind.OpenApp) app = Rx(@"[^a-z]").Replace(i.Arg.ToLowerInvariant(), "");
            else if (i.Kind == VoiceIntentKind.OpenUrl && i.Label.StartsWith("YouTube")) app = "youtube";
            list.Add(i);
        }
        return list;
    }

    static bool StartsWithVerb(string part) => Rx(@"^(play|search|find|put on|look up|watch)\b").IsMatch(Normalise(part));

    /// <summary>A known website by spoken name ("youtube", "you tube dot com"), or null.</summary>
    static readonly Regex Domain = new(@"^\W*(?:(?:hey|ok|okay) )?(?:bolt\W+)?(?:(?:please|can you|could you)\W+)*(?:open|go to|visit|launch|show(?: me)?|take me to)(?: the)?(?: website| site| page)? (?:https?://)?(?:www\.)?(?<d>(?:[a-z0-9-]{1,40}\.){1,3}(?:com|org|net|in|io|co|gov|edu|ai|app|dev|tv|me|uk|us|au|ca|info))(?:/)?(?: (?:website|site|page))?(?: please)?[.!?]?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"open flipkart.com", "go to flipkart dot com": the address that was said, or null.</summary>
    public static string? NamedSite(string raw) => Domain.Match(Rx(@"\s+dot\s+").Replace(raw, ".")) is { Success: true } m ? m.Groups["d"].Value.ToLowerInvariant() : null;

    /// <summary>
    /// "I'm bored", "I had a long day": the user is only talking. The AI once put music on for "I'm feeling stressed today" (2026-12-26), so for
    /// these it gets no tools: it answers, and may offer something.
    /// </summary>
    public static bool IsSmallTalk(string raw) => Talk.IsMatch(raw.Replace('’', '\'').Trim().TrimEnd('.', '!', ' '));
    static readonly Regex Talk = new(@"^(?:(?:oh|well|ugh|hey|hi|bolt|man|god|honestly|okay|ok)[ ,]+)*(?:(?:i'm|i am|i feel|we're|i've been|i was|today was|it was|my day was|today has been|feeling)(?: (?:so|very|really|a bit|a little|feeling|just|kind of|kinda|too|quite|pretty|not|still|all|been))* (?:bored|boring|sad|stressed(?: out)?|tired|sleepy|lonely|alone|happy|excited|angry|mad|upset|anxious|nervous|worried|depressed|sick|ill|down|low|well|unwell|exhausted|scared|afraid|good|great|fine|okay|ok|proud|frustrated|overwhelmed|heartbroken|awful|terrible|horrible|amazing|a (?:bad|rough|long|hard|tough|good|great|terrible|busy|boring) (?:day|week|night))|i (?:had|have had|am having|'m having) a (?:very |really )?(?:bad|rough|long|hard|tough|good|great|terrible|busy|boring) (?:day|week|night)|i (?:can't|cannot) sleep|i miss (?:my )?[a-z]+|(?:nobody|no one) (?:likes|loves|understands) me)(?: (?:today|tonight|right now|now|lately|again|at the moment|these days|(?:about|because|of|with) .{1,60}))*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static VoiceIntent? Site(string spoken)
    {
        string k = Rx(@"( dot com|[. ]com| website| site)$").Replace(spoken.Trim().ToLowerInvariant(), "");
        return Sites.TryGetValue(k, out var v) ? Url(v.Url, v.Label) : null;
    }

    /// <summary>"go to my youtube profile", "youtube subscriptions", "search lofi on youtube", "play lofi on youtube".</summary>
    static VoiceIntent? YouTube(string s)
    {
        var q = Rx(@"^(search|look up|find|play|watch|show me)( for)? (.+?) (on|in) youtube$").Match(s);
        if (!q.Success) q = Rx(@"^(search youtube|youtube search|search on youtube|search in youtube)( for)? (.+)$").Match(s);
        // "play / watch X on youtube" plays the top video; "search / find X on youtube" shows the results
        if (q.Success && q.Groups[1].Value is "play" or "watch")
            return Url("youtube:play:" + Uri.EscapeDataString(q.Groups[3].Value), $"YouTube · {q.Groups[3].Value}");
        if (q.Success) return Url("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(q.Groups[3].Value), $"YouTube · {q.Groups[3].Value}");
        if (!Rx(@"\byoutube\b").IsMatch(s) || !Rx(@"^(go to|open|show( me)?|take me to|visit|navigate to)?\b").IsMatch(s)) return null;
        if (Rx(@"^(close|quit|exit)\b").IsMatch(s)) return null;
        if (Rx(@"\b(profile|channel|account|my page|you page)\b").IsMatch(s)) return Url("https://www.youtube.com/feed/you", "YouTube · You");
        if (Rx(@"\bsubscri").IsMatch(s)) return Url("https://www.youtube.com/feed/subscriptions", "YouTube · Subscriptions");
        if (Rx(@"\b(history|watched)\b").IsMatch(s)) return Url("https://www.youtube.com/feed/history", "YouTube · History");
        if (Rx(@"\bwatch later\b").IsMatch(s)) return Url("https://www.youtube.com/playlist?list=WL", "YouTube · Watch later");
        if (Rx(@"\bliked\b").IsMatch(s)) return Url("https://www.youtube.com/playlist?list=LL", "YouTube · Liked videos");
        return null;   // plain "open youtube" stays OpenApp (installed app first, then the site)
    }

    /// <summary>"5 minutes", "an hour and a half", "1 hour 30 minutes", "90 seconds", "half an hour" → seconds.</summary>
    public static int Duration(string s)
    {
        if (Rx(@"\bhalf an hour\b").IsMatch(s)) return 1800;
        if (Rx(@"\ban hour and a half\b").IsMatch(s)) return 5400;
        int total = 0;
        foreach (Match m in Rx(@"(\S+)\s*(hours?|hrs?|minutes?|mins?|seconds?|secs?)\b").Matches(s))
        {
            if (Number(m.Groups[1].Value) is not int n || n <= 0) continue;
            string u = m.Groups[2].Value;
            total += u.StartsWith('h') ? n * 3600 : u.StartsWith('m') ? n * 60 : n;
        }
        if (total > 0 && Rx(@"\band a half\b").IsMatch(s)) total += Rx(@"hours? and a half").IsMatch(s) ? 1800 : Rx(@"minutes? and a half").IsMatch(s) ? 30 : 0;
        return Math.Min(total, 24 * 3600);
    }

    static int? Number(string w)
    {
        w = w.Trim().TrimEnd('%');
        if (int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n;
        return Words.TryGetValue(w, out int v) && v > 0 ? v : null;
    }

    /// <summary>The note text with its original capitals (the match was made on the lower-cased copy).</summary>
    static string Tidy(string raw, string lowered)
    {
        int i = raw.IndexOf(lowered, StringComparison.OrdinalIgnoreCase);
        string t = i >= 0 ? raw.Substring(i, lowered.Length) : lowered;
        t = t.Trim().TrimEnd('.');
        return t.Length > 0 ? char.ToUpper(t[0]) + t[1..] : t;
    }

    static readonly Dictionary<string, Regex> _rx = new();
    static Regex Rx(string p)
    {
        lock (_rx)
        {
            if (!_rx.TryGetValue(p, out var r)) _rx[p] = r = new Regex(p, RegexOptions.CultureInvariant);
            return r;
        }
    }

    /// <summary>Best Start-menu match for a spoken app name ("open spotify", "open v s code"), or null.</summary>
    /// <summary>What people say → the Start menu name (squashed).</summary>
    static readonly Dictionary<string, string> Aliases = new()
    {
        ["vscode"] = "visualstudiocode", ["code"] = "visualstudiocode", ["explorer"] = "fileexplorer", ["files"] = "fileexplorer",
        ["browser"] = "microsoftedge", ["cmd"] = "commandprompt", ["calc"] = "calculator", ["store"] = "microsoftstore",
    };

    public static AppEntry? MatchApp(string spoken, IReadOnlyList<AppEntry> apps)
    {
        string q = Squash(spoken);
        if (Aliases.TryGetValue(q, out var alias)) q = alias;
        if (q.Length == 0) return null;
        AppEntry? best = null; int bestScore = 0;
        foreach (var a in apps)
        {
            string n = Squash(a.Name);
            int score = n == q ? 100
                : n.StartsWith(q) ? 80 - Math.Min(30, n.Length - q.Length)
                : Acronym(a.Name) == q ? 75
                : n.Contains(q) ? 60 - Math.Min(30, n.Length - q.Length)
                : q.Contains(n) && n.Length >= 4 ? 50
                : 0;
            if (Rx(@"uninstall|readme|help|documentation|release notes").IsMatch(a.Name.ToLowerInvariant())) score -= 40;
            if (score > bestScore) { bestScore = score; best = a; }
        }
        return bestScore >= 40 ? best : null;
    }

    /// <summary>The same name once spaces and punctuation are ignored ("Visual Studio Code" = "visual studio code").</summary>
    public static bool SameName(string a, string b) => Squash(a) == Squash(b);

    /// <summary>
    /// "open chrome and go to my youtube profile, then close the tab" → its parts. The caller runs them as steps only
    /// if every part is understood on its own; otherwise the sentence is read whole.
    /// </summary>
    public static List<string> SplitChain(string raw)
    {
        // "put Chrome on the left and Claude on the right": the second half has no verb of its own
        if (new Regex(@"^\W*(?:(?:hey|ok|okay) )?(?:bolt\W+)?(?:please )?(?:put|snap|move|place|keep) (?<a>.+?)(?: window)? (?:on|to|at) (?:the |my )?(?<x>left|right)(?:[ -](?:hand )?side)?,? (?:and |then )+(?:put |snap |move |place )?(?<b>.+?)(?: window)? (?:on|to|at) (?:the |my )?(?<y>left|right)(?:[ -](?:hand )?side)?(?: of the screen)?\W*$",
                RegexOptions.IgnoreCase).Match(raw) is { Success: true } two && !two.Groups["x"].Value.Equals(two.Groups["y"].Value, StringComparison.OrdinalIgnoreCase))
            return [$"put {two.Groups["a"].Value} on the {two.Groups["x"].Value.ToLowerInvariant()}", $"put {two.Groups["b"].Value} on the {two.Groups["y"].Value.ToLowerInvariant()}"];
        if (Mail(Normalise(raw)) is not null) return [raw];      // "... in gmail and show me the latest" is one thing
        var parts = Rx(@"\s*(?:,\s*)?\b(?:and then|and after that|after that|then|and also|and)\b\s*")
            .Split(raw.Trim().TrimEnd('.', '!', '?'))
            .Select(p => p.Trim(' ', ',', '.')).Where(p => p.Length > 0).ToList();
        return parts.Count is >= 2 and <= 5 ? SameVerb(parts) : [raw];
    }

    static string Squash(string s) => Rx(@"[^a-z0-9]").Replace(s.ToLowerInvariant(), "");
    static string Acronym(string s) => string.Concat(Rx(@"[A-Za-z0-9]+").Matches(s).Select(m => char.ToLowerInvariant(m.Value[0])));
}
