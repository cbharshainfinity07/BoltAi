using System.Text.RegularExpressions;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

/// <summary>
/// M4 without AI: Wi-Fi / Bluetooth, brightness, dark mode, Settings pages, and simple "type …", "press …", "click …"
/// in apps. Longer requests ("open notepad and type a shopping list") go to the AI, which calls the same tools.
/// </summary>
public static partial class VoiceCommands
{
    static VoiceIntent? SystemAction(string s)
    {
        // Wi-Fi and Bluetooth
        const string R = @"(?<r>wi ?-?fi|wifi|wireless|bluetooth)";
        var radio = Rx($@"^(turn|switch|put) (?<st>on|off)( the| my)? {R}$|^(turn|switch|put)( the| my)? {R} (?<st>on|off)$|^{R} (?<st>on|off)$").Match(s);
        if (radio.Success) return Call("set_radio", ("radio", Radio(radio.Groups["r"].Value)), ("state", radio.Groups["st"].Value));
        var en = Rx($@"^(?<v>enable|disable|connect|disconnect)( the| my)? {R}$").Match(s);
        if (en.Success) return Call("set_radio", ("radio", Radio(en.Groups["r"].Value)), ("state", en.Groups["v"].Value is "enable" or "connect" ? "on" : "off"));

        // brightness
        var lvl = Rx(@"^(set|change|make|put|turn)?( the)?( screen| display)? ?brightness( level)? (to|at) (?<n>\S+)( percent| %)?$|^brightness (?<n>\S+)( percent| %)?$").Match(s);
        if (lvl.Success && Number(lvl.Groups["n"].Value) is int b and >= 0 and <= 100) return Call("set_brightness", ("level", b.ToString()));
        if (Rx(@"^(turn up|increase|raise|more)( the)?( screen)? brightness$|^brightness up$|^(make )?(the |my )?(screen|display|it) brighter$|^brighter$").IsMatch(s))
            return Call("set_brightness", ("change", "up"));
        if (Rx(@"^(turn down|decrease|lower|reduce|less)( the)?( screen)? brightness$|^brightness down$|^(make )?(the |my )?(screen|display|it) (dimmer|darker)$|^(dim|dimmer)( the screen)?$").IsMatch(s))
            return Call("set_brightness", ("change", "down"));

        // dark / light mode
        if (Rx(@"^((turn|switch) on|enable|use|switch to|go to|change to)( the)? dark (mode|theme)$|^dark (mode|theme)( on)?$").IsMatch(s)) return Call("set_theme", ("mode", "dark"));
        if (Rx(@"^((turn|switch) off|disable)( the)? dark (mode|theme)$|^((turn|switch) on|enable|use|switch to|go to|change to)( the)? light (mode|theme)$|^light (mode|theme)( on)?$|^dark mode off$").IsMatch(s))
            return Call("set_theme", ("mode", "light"));

        // M5: a picture of the window in front (asks first)
        if (Rx(@"^(look at|check|read)( my| the| this)? (screen|window)$|^what('s| is) on (my|the|this) (screen|window)$|^what am i looking at$|^(describe|explain) (my|the|this) (screen|window)$").IsMatch(s))
            return Call("look_at_window", ("question", "Briefly describe what this window shows."));

        // Settings pages
        var set = Rx(@"^(open|show|go to|take me to|bring up)( me)?( the| my)? (?<p>.+?) settings$|^(?<p>.+?) settings$").Match(s);
        if (Rx(@"^(open|show|go to)( the)? (my |windows |pc |computer |laptop )?settings( app| page| menu)?$|^settings$").IsMatch(s)) return Call("open_settings");   // first: the rule below took "open" for the page
        if (set.Success && !Rx(@"\b(chrome|browser|spotify|whatsapp|discord|steam|zoom|teams|vs code|word|excel|game)\b").IsMatch(set.Groups["p"].Value))
            return Call("open_settings", ("page", set.Groups["p"].Value));
        return null;
    }

    static string Radio(string w) => w.Contains("blue") ? "bluetooth" : "wifi";

    /// <summary>"type hello world in notepad", "press ctrl s", "save it", "click the equals button in calculator".</summary>
    static VoiceIntent? UiAction(string s, string raw)
    {
        // an app named at the end counts only if it is open ("type I'm in the office" has no app called office)
        (string Text, string App) SplitApp(string text, bool always = false)
        {
            var m = Rx(@"^(?<rest>.+?) (in|into|on) (the |my )?(?<app>[a-z0-9 ]+?)( app| window)?$").Match(text);
            return m.Success && (always || WindowTools.Find(m.Groups["app"].Value) is not null) ? (m.Groups["rest"].Value, m.Groups["app"].Value) : (text, "");
        }

        var type = Rx(@"^type( out)? (?<t>.+)$").Match(s);
        if (type.Success)
        {
            var (text, app) = SplitApp(type.Groups["t"].Value);
            return Call("type_text", ("text", RawPart(raw, text)), ("app", app));
        }

        if (Rx(@"^save( (it|this|that|the file|the document|my work|my file))?$").IsMatch(s)) return Call("press_keys", ("keys", "ctrl+s"));

        const string Keys = @"((ctrl|control|alt|shift|win|windows)( plus)? \S+( plus \S+)?|enter|return|escape|esc|tab|space|backspace|delete|f\d{1,2}|page up|page down|up|down|left|right|home|end)";
        var key = Rx($@"^(press|hit|tap)( the)? (?<k>{Keys})( key| button)?( (in|on) (the )?(?<app>[a-z0-9 ]+?)( app| window)?)?$").Match(s);
        if (key.Success)
        {
            string k = Rx(@" plus |\s+").Replace(key.Groups["k"].Value.Replace("page up", "pageup").Replace("page down", "pagedown"), "+");
            return Call("press_keys", ("keys", k), ("app", key.Groups["app"].Value));
        }

        var press = Rx(@"^(press|click|tap|hit|click on|tap on)( the)? (?<n>.+)$").Match(s);
        if (press.Success && !Rx(@"^(play|pause|next|previous|it|that|this|here)$").IsMatch(press.Groups["n"].Value))
        {
            var (name, app) = SplitApp(press.Groups["n"].Value, always: true);   // "press 7 in calculator" with Calculator closed: say so, never press in the window in front
            name = Rx(@"\s+(button|tab|link|option|menu|item|key)$").Replace(name, "");
            return Call("press_button", ("name", name), ("app", app));
        }
        return null;
    }

    /// <summary>
    /// M5 memory without AI: "remember my city is Hyderabad", "what do you remember", "forget my city",
    /// "when I say work mode, open VS Code and Chrome", "remove the shortcut work mode". "Remember to …" stays a note.
    /// </summary>
    /// <summary>
    /// "When X happens, do Y", "tell me when …", "remind me at …": a Bolt Watch for the AI to set up, never a command to
    /// run now. "When character map opens, restart the PC" was split at the comma and both halves ran straight away
    /// (2026-12-09). "When I say …" is a voice shortcut, not a watch.
    /// </summary>
    public static bool IsWatchRequest(string text)
    {
        string s = Normalise(text);
        s = Rx(@"^(hey |ok |okay )?bolt,? ").Replace(s, "");
        s = Rx(@"^(please|can you|could you|will you)\s+").Replace(s, "");
        if (Rx(@"^(when|whenever|if) i say\b").IsMatch(s)) return false;
        return Rx(@"^((let|tell|notify|alert|ping|warn) me( know)?|remind me|give me a (shout|heads up)|wake me)\b").IsMatch(s)
            || Rx(@"^(when|whenever|once|as soon as|every time|each time|the moment|if (my|the|a|any|someone|somebody|anyone))\b").IsMatch(s);
    }

    /// <summary>Bolt Watch, the parts that need no AI: listing and stopping watches ("tell me when …" goes to the AI once).</summary>
    static VoiceIntent? WatchAction(string s)
    {
        if (Rx(@"^what (are|r) you (watching|waiting)( for| on)?$|^(show|list|tell)( me)?( all)? (my |your |the )?watch(es|ing)?( list)?$|^what('s| is) (bolt )?watching$").IsMatch(s))
            return Call("list_watches");
        if (Rx(@"^(what|which|show|list|tell me|do i have|are there)( me)?( are)?( my| any| all| the)* (alarms?|reminders?)( do i have| are (set|there)| have i set| set)?$").IsMatch(s)) return Call("list_watches");
        // "cancel my alarm", "delete all my reminders", "turn off the 6 am alarm"
        var off = Rx(@"^(?:cancel|delete|remove|stop|clear|turn off|switch off)(?<all> all)?(?: of)?(?: my| the| that| this)*(?: (?<w>[^ ].*?))? (?<k>alarm|reminder)(?<s>s)?$").Match(s);
        if (off.Success) return Call("remove_watch", ("which", off.Groups["w"].Length > 0 ? off.Groups["w"].Value : $"{(off.Groups["all"].Success ? "all " : "")}{off.Groups["k"].Value}{off.Groups["s"].Value}"));
        var stop = Rx(@"^(stop|cancel|remove|delete|end|forget)( the| my)? (watching|watch(es)?|waiting)( for| on| about)? ?(?<w>.*)$").Match(s);
        if (stop.Success)
        {
            string w = stop.Groups["w"].Value.Trim();
            if (w.Length == 0 && !Rx(@"watches").IsMatch(s)) return null;   // "stop watching" alone is ambiguous (a video?)
            return Call("remove_watch", ("which", w.Length == 0 || Rx(@"^(all|everything|every ?thing|all of (them|it))$").IsMatch(w) ? "all" : w));
        }
        var allStop = Rx(@"^(stop|cancel|remove|delete|clear) (all|every)( of)?( the| my)? watch(es)?$").Match(s);
        if (allStop.Success) return Call("remove_watch", ("which", "all"));
        return null;
    }

    static VoiceIntent? MemoryAction(string s, string raw)
    {
        var rem = Rx(@"^remember (that )?my (?<k>.+?) (is|are|is called) (?<v>.+)$").Match(s);
        if (rem.Success) return Call("remember", ("key", rem.Groups["k"].Value), ("value", RawPart(raw, rem.Groups["v"].Value)));
        if (Rx(@"^what do you (remember|know)( about me)?$|^what (have you|did you) (saved|save|remembered|remember)( about me)?$|^(show|list|tell)( me)? (my |your )?(memory|memories|shortcuts|saved shortcuts)$").IsMatch(s))
            return Call("recall");
        var cutOff = Rx(@"^(remove|delete|forget)( the| my)? (voice )?shortcut (called )?(?<p>.+)$").Match(s);
        if (cutOff.Success) return Call("remove_shortcut", ("phrase", cutOff.Groups["p"].Value));
        var fg = Rx(@"^forget (about )?(my |the )(?<k>.+)$").Match(s);
        if (fg.Success) return Call("forget", ("key", fg.Groups["k"].Value));
        var cut = Rx(@"^(when|whenever|if) i say (?<p>.+?),? (you should |please |do |then |just )?(?<d>(open|play|turn|set|show|close|start|launch|search|go to|switch|minimi[sz]e|maximi[sz]e|snap|type|press|lock|mute|unmute|pause|dim|make|put|snap)\b.*)$").Match(s);
        if (cut.Success) return Call("add_shortcut", ("phrase", cut.Groups["p"].Value), ("does", RawPart(raw, cut.Groups["d"].Value)));
        return null;
    }

    /// <summary>The words as heard, with their capitals and punctuation, when they can be found in the raw sentence.</summary>
    static string RawPart(string raw, string lowered)
    {
        int i = raw.IndexOf(lowered, StringComparison.OrdinalIgnoreCase);
        if (i >= 0) return raw.Substring(i, lowered.Length).Trim();
        // punctuation was dropped while normalising: take the same words from the raw sentence by position
        var words = lowered.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var m = Regex.Match(raw, string.Join(@"[\s\p{P}]+", words.Select(Regex.Escape)) + @"[.!?]?", RegexOptions.IgnoreCase);
        return m.Success ? m.Value.Trim() : lowered;
    }
}
