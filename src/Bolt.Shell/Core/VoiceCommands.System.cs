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

        // Settings pages: things only Windows' own page can switch
        if (Rx(@"^(?:(?:turn|switch) (?:on|off)|enable|disable|open)(?: the| my)? (?:night (?:light|mode|shift)|blue light filter)$|^(?:night light|blue light filter)(?: on| off)?$").IsMatch(s)) return Call("open_settings", ("page", "night light"));
        if (Rx(@"^(?:make|increase|decrease|change|enlarge|raise|reduce)(?: the| my| all)* (?:text|fonts?|letters|words|writing)(?: size)?(?: (?:on|of|in) (?:my |the |this )?(?:screen|pc|laptop|computer|windows))?(?: (?:bigger|larger|smaller|easier to read))?$|^(?:the |my )?(?:text|font|letters)(?: size)? (?:is|are) too (?:small|big|large)$|^i can'?t read the (?:text|screen)$").IsMatch(s)) return Call("open_settings", ("page", "text size"));
        if (Rx(@"^(?:(?:turn|switch|put) (?:on|off)|enable|disable|open)(?: the| my)? (?:airplane|aeroplane|flight) mode$|^(?:airplane|aeroplane|flight) mode(?: on| off)?$").IsMatch(s)) return Call("open_settings", ("page", "airplane mode"));
        if (Rx(@"^(?:connect|pair)(?: to| with)?(?: my| the| a)?(?: new| bluetooth| wireless)* (?:head ?phones?|ear ?buds?|air ?pods?|ear ?phones?|headset|buds|speakers?|keyboard|mouse|controller|device)$").IsMatch(s)) return Call("open_settings", ("page", "bluetooth"));
        if (Rx(@"^(?:check for|look for|get|install|run|any)(?: the| new| windows| latest)* updates?(?: available)?$|^(?:is|are) (?:my (?:pc|computer|laptop)|windows) up to date$|^update (?:windows|my (?:pc|computer|laptop))$").IsMatch(s)) return Call("open_settings", ("page", "windows update"));
        if (Rx(@"^(?:uninstall|remove) (?:an app|a program|apps|programs)$|^(?:show|list)(?: me)?(?: my| the| all)* installed (?:apps|programs)$").IsMatch(s)) return Call("open_settings", ("page", "installed apps"));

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
        // "when does India play next" is a question: as a watch it wasn't allowed to search the web, and failed (2026-12-26)
        if (Rx(@"^(tell me |let me know )?when('s|'re| is| are| was| were| does| do| did| will| would| can| could| should| has| have)\b").IsMatch(s)) return false;
        if (Rx(@"^(tell me|let me know) when .+ (is|was|were|are)$").IsMatch(s)) return false;       // "tell me when Diwali is"
        // "tell me a story" and "tell me about Mysuru" are no watches: only with something to wait for (2026-12-26)
        if (Rx(@"^(tell me|let me know)\b").IsMatch(s))
            return Rx(@"\b(when|whenever|once|as soon as|every time|each time|the moment|if (?!it\b|it's|there|he\b|she\b|they|i\b|i'm|you|we\b|my name)|at (\d|noon|midnight|half)|in \S+ (minutes?|hours?|seconds?)|every (day|morning|evening|night|hour|\w+day))\b").IsMatch(s)
                && !Rx(@"^(tell me|let me know) (about|a|an|the|what|who|why|how|where|which|something|some|more)\b").IsMatch(s);
        return Rx(@"^((notify|alert|ping|warn|remind|wake) me|give me a (shout|heads up))\b").IsMatch(s)
            || Rx(@"^(when|whenever|once|as soon as|every time|each time|the moment|if (my|the|a|any|someone|somebody|anyone))\b").IsMatch(s);
    }

    /// <summary>A question about the world that stands on its own ("how tall is Mount Everest"): nothing about this PC, the user, or what was said before.</summary>
    public static bool IsFactQuestion(string text)
    {
        string s = Rx(@"^(hey |ok |okay )?bolt,? |^(please|can you tell me|could you tell me|tell me|do you know)\s+").Replace(Normalise(text), "");
        if (s.Split(' ').Length is < 3 or > 16) return Rx(@"^((what's|what is|what are|give me|show me|read( me)?) )?(the )?((latest|today's|top|world|sports|cricket) )*(news|headlines)( today| right now)?$").IsMatch(s);
        if (Rx(@"\b(my|me|i|i'm|we|our|us|you|your|this|that|these|those|it|its|here|he|she|they|him|her|his|their|there|pc|laptop|computer|files?|folders?|documents?|pdf|windows?|apps?|tabs?|timer|alarm|reminder|volume|battery|wi-?fi|bluetooth|bolt|screen|notes?|downloads?|downloaded|photos?|pictures?|open|opened|meeting|calendar|say|spell|translate|weather|time in|same)\b").IsMatch(s)) return false;
        if (Rx(@"\b(and|then) (then )?(open|close|play|pause|set|remind|send|turn|make|create|save|write|type|show|put|add|tell|search|find)\b").IsMatch(s)) return false;
        return Rx(@"^(who('s| is| was| are| were| won| invented| wrote| discovered| painted| founded| directed| sang| sings| plays| played| built| made| owns| runs)\b" +
                  @"|how (tall|old|high|deep|big|large|far|long|heavy|fast|much (is|does|do|are|did)|many)\b" +
                  @"|when('s| did| was| were| is| does| do| will| are)\b" +
                  @"|(what|which) (day|date) (is|was|does|did|will) (?!it\b|today|tomorrow|yesterday|the \d|\d)[a-z]" +
                  @"|(which|what) (country|city|team|movie|film|player|year|planet|state|river|company|animal|language|currency)\b" +
                  @"|(what's|what is|what are|what was|what were) the (price|cost|population|capital|height|distance|score|result|latest|speed|length|age|size|area|meaning|name|currency|record|value|history|date of|difference between|[a-z]+est)\b" +
                  @"|(what's|what is) [a-z .&'-]+ (price|stock price|share price|score|population|age|net worth)( today| now| right now)?$" +
                  @"|((what's|what is|what are|how's|how is|how are|check) )?(the )?([a-z .&'-]+ )?((stock|share|gold|silver|petrol|diesel|fuel) (price|prices|rate|rates)|stock market|sensex|nifty)( (of|for|in) [a-z .&'-]+)?( doing)?( today| now| right now)?$" +
                  @"|(what's|what is|what are|give me|show me) (the )?((latest|today's|top|world|sports|cricket) )*(news|headlines|score)\b)").IsMatch(s);
    }

    /// <summary>Bolt Watch, the parts that need no AI: listing and stopping watches ("tell me when …" goes to the AI once).</summary>
    static VoiceIntent? WatchAction(string s)
    {
        if (Rx(@"^what (are|r) you (watching|waiting)( for| on)?$|^(show|list|tell)( me)?( all)? (my |your |the )?watch(es|ing)?( list)?$|^what('s| is) (bolt )?watching$").IsMatch(s))
            return Call("list_watches");
        if (Rx(@"^(what|which|show|list|tell me|do i have|are there)( me)?( are)?( my| any| all| the)* (alarms?|reminders?)( do i have| are (set|there)| have i set| set)?( for (today|tomorrow))?$").IsMatch(s))
            return Call("list_watches", ("kind", s.Contains("alarm") ? "alarm" : "reminder"));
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
        if (NameToLearn(s, raw) is { } name) return Call("learn_name", ("name", name));
        var noName = Rx(@"^(?:forget|remove|delete) the name (?<n>.+)$").Match(s);
        if (noName.Success) return Call("forget", ("key", $"name {noName.Groups["n"].Value}"));
        var rem = Rx(@"^remember (that )?my (?<k>.+?) (is|are|is called) (?<v>.+)$").Match(s);
        if (!rem.Success) rem = Rx(@"^my (?<k>birthday) (?:is|falls)(?: on)? (?<v>(?:the )?(?:\d|jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec).{2,24})$").Match(s);       // told, not asked: worth keeping
        if (rem.Success) return Call("remember", ("key", rem.Groups["k"].Value), ("value", RawPart(raw, rem.Groups["v"].Value)));
        if (Rx(@"^what do you (remember|know)( about me)?$|^what (have you|did you) (saved|save|remembered|remember)( about me)?$|^(show|list|tell)( me)? (my |your )?(memory|memories|shortcuts|saved shortcuts)$").IsMatch(s))
            return Call("recall");
        var cutOff = Rx(@"^(remove|delete|forget)( the| my)? (voice )?shortcut (called )?(?<p>.+)$").Match(s);
        if (cutOff.Success) return Call("remove_shortcut", ("phrase", cutOff.Groups["p"].Value));
        var fg = Rx(@"^forget (about )?(my |the )(?<k>.+)$").Match(s);
        if (!fg.Success) fg = Rx(@"^(forget|delete|remove) (?<k>[a-z' -]{2,30}s (number|email))$").Match(s);
        if (fg.Success) return Call("forget", ("key", fg.Groups["k"].Value));
        var cut = Rx(@"^(when|whenever|if) i say (?<p>.+?),? (you should |please |do |then |just )?(?<d>(open|play|turn|set|show|close|start|launch|search|go to|switch|minimi[sz]e|maximi[sz]e|snap|type|press|lock|mute|unmute|pause|dim|make|put|snap)\b.*)$").Match(s);
        if (cut.Success) return Call("add_shortcut", ("phrase", cut.Groups["p"].Value), ("does", RawPart(raw, cut.Groups["d"].Value)));
        return null;
    }

    /// <summary>
    /// "Learn the name Sahaj", "remember my friend Sahaj", and best "learn the name Sahaj, S A H A J": spelled out, it can't be misheard as "Saj".
    /// </summary>
    public static string? NameToLearn(string s, string raw)
    {
        var m = Rx(@"^(?:please )?(?:(?:learn|remember|save|add|know) (?:the |this |a |my friend's )?name(?: is| called| of)?|remember my (?:best |close )?(?:friend|brother|sister|wife|husband|cousin|boss|teacher|roommate)(?:'s name)?(?: is| called)?) (?<n>[^0-9]{2,60})$").Match(s);
        if (!m.Success) return null;
        var letters = Rx(@"(?:^|[\s,.:-])(?:(?:spelled|spelt|spelling|that's|it's)[\s,:]+)?(?<l>[a-z](?:[\s,.-]+[a-z]){2,20})[\s.!]*$").Match(raw.ToLowerInvariant());
        if (letters.Success) { var l = Rx(@"[^a-z]").Replace(letters.Groups["l"].Value, ""); return char.ToUpper(l[0]) + l[1..]; }
        string n = RawPart(raw, m.Groups["n"].Value).Trim(' ', '.', ',', '!', '?');
        return n.Split(' ').Length > 3 || Rx(@"\b(is|are|to|that|of|for|the|when|who)\b").IsMatch(n) ? null : string.Join(' ', n.Split(' ').Select(w => char.ToUpper(w[0]) + w[1..]));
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
