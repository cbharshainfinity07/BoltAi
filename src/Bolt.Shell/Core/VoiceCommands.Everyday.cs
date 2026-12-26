using System.Globalization;

namespace Bolt.Shell.Core;

/// <summary>
/// Short everyday sentences, whole ones only, read before the wider rules below them. Several of these used to do something else
/// (2026-12-23): "exit full screen" tried to close an app called "full screen", "open word and excel" looked for a file, "make the
/// text bigger" maximised a window.
/// </summary>
public static partial class VoiceCommands
{
    static readonly HashSet<string> KnownApps = ["word", "excel", "powerpoint", "outlook", "onenote", "teams", "chrome", "edge", "firefox", "brave", "notepad",
        "calculator", "paint", "spotify", "whatsapp", "telegram", "discord", "zoom", "settings", "file explorer", "explorer", "vs code", "visual studio code",
        "camera", "photos", "terminal", "youtube", "gmail", "task manager", "calendar", "clock", "steam", "vlc"];

    /// <summary>The AI has to work this out: no rule below may take it.</summary>
    static VoiceIntent Think(string s) => new(VoiceIntentKind.Unknown, Arg: s);

    static VoiceIntent? Everyday(string s)
    {
        // which file is "the last screenshot"? A search by name would look for one called "last"
        if (Rx(@"^(delete|remove|trash|recycle|bin|throw away|get rid of|move|copy|rename|duplicate)( (the|my|that|this))? (last|latest|newest|most recent|recent|previous|oldest|first|biggest|largest|smallest)\b").IsMatch(s)) return Think(s);
        if (Rx(@"^make (the |my |this )?(text|font|letters|words|writing|icons|cursor|mouse|pointer|screen|taskbar)\b.* (bigger|larger|smaller)$").IsMatch(s) && !Rx(@"\b(?:text|font|letters|words|writing)\b.* (?:on|of|in) (?:my |the |this )?(?:screen|pc|laptop|computer|windows)\b").IsMatch(s)) return Think(s);
        if (Rx(@"^(close|quit|exit|shut) (all|every|the other|other)\b.*\btabs?$").IsMatch(s)) return Think(s);

        // the window in front
        if (Rx(@"^((go |make it |enter |exit |leave |close |get out of |turn (on|off) )?(the )?full ?screen( mode)?|(go |make it )full ?screen)$").IsMatch(s)) return Keys("f11");
        if (Rx(@"^(open )?(a )?new window$").IsMatch(s)) return Keys("ctrl+n");
        if (Rx(@"^select (all|everything)$").IsMatch(s)) return Keys("ctrl+a");
        if (Rx(@"^redo( (that|it|this))?$").IsMatch(s)) return Keys("ctrl+y");
        if (Rx(@"^save (this|the|my) (file|document|page|work|sheet|presentation)$|^save my work$").IsMatch(s)) return Keys("ctrl+s");
        if (Rx(@"^print( (this|it|that))?( (page|document|file))?$").IsMatch(s)) return Keys("ctrl+p");

        if (Rx(@"^(start |begin |make |take )?(a |the )?(screen recording|recording (of )?(my |the )?screen)$|^(record|capture) (my |the )?screen$").IsMatch(s)) return new(VoiceIntentKind.OpenApp, Arg: "snipping tool");

        // music and sound
        if (Rx(@"^(speak|talk) (louder|up)$|^(i can't|can't) hear you$").IsMatch(s)) return new(VoiceIntentKind.VolumeUp);
        if (Rx(@"^(speak|talk) (quieter|softer|more quietly|more softly)$").IsMatch(s)) return new(VoiceIntentKind.VolumeDown);
        if (Rx(@"^(stop|pause) (playing|playback|(the |this )?(song|music|video)( now)?)$|^(turn|switch|shut) off( the| this)? (music|song|video)$|^(turn|switch|shut)( the| this)? (music|song|video) off$").IsMatch(s)) return new(VoiceIntentKind.Pause);
        if (Rx(@"^(play |go to |skip to )?(the )?next (one|video|song|track)$").IsMatch(s)) return new(VoiceIntentKind.Next);
        if (Rx(@"^(?:turn|crank|bring|put) (?<d>up|down)(?: the| my)? (?:volume|sound|music|song|audio)(?: a bit| a little)?$|^(?:turn|crank|bring|put)(?: the| my)? (?:music|song|audio|volume|sound) (?<d>up|down)(?: a bit| a little)?$").Match(s) is { Success: true } ud)
            return new(ud.Groups["d"].Value == "up" ? VoiceIntentKind.VolumeUp : VoiceIntentKind.VolumeDown);
        if (Rx(@"^(?:it's |that's |this is )?too (?<l>loud|quiet)$").Match(s) is { Success: true } tl) return new(tl.Groups["l"].Value == "loud" ? VoiceIntentKind.VolumeDown : VoiceIntentKind.VolumeUp);
        if (Rx(@"^(be quiet|quiet|shut up|stop talking|hush|silence)$").IsMatch(s)) return new(VoiceIntentKind.Cancel);
        var part = Rx(@"^(?:(?:set |put |turn |change )?(?:the |my )?(?:screen )?(?<w>volume|sound|brightness)(?: up| down)? (?:to |at )?(?:the )?(?<n>zero|half|halfway|max|maximum|full|highest|min|minimum|lowest)|(?:the )?(?<n2>half|max|maximum|full|highest|min|minimum|lowest) (?<w2>volume|sound|brightness))$").Match(s);
        if (part.Success)
        {
            string how = part.Groups["n"].Value + part.Groups["n2"].Value;
            bool light = (part.Groups["w"].Value + part.Groups["w2"].Value) == "brightness";
            int level = how.StartsWith("half") ? 50 : how is "zero" or "min" or "minimum" or "lowest" ? (light ? 5 : 0) : 100;   // brightness 0 can be a black screen
            return light ? Call("set_brightness", ("level", level.ToString())) : new(VoiceIntentKind.VolumeSet, Number: level);
        }

        // "go to facebook": the app if there is one, otherwise the website
        var to = Rx(@"^(?:go to|take me to) (?<x>.+)$").Match(s);
        if (to.Success && Site(to.Groups["x"].Value) is not null && !to.Groups["x"].Value.Contains("youtube")) return new(VoiceIntentKind.OpenApp, Arg: to.Groups["x"].Value);

        // "search amazon for shoes", "search for shoes on amazon"
        var shop = Rx(@"^(?:search|look|find|check) (?:on |in )?(?<w>amazon|flipkart|wikipedia|github|reddit) for (?<q>.+)$").Match(s);
        if (!shop.Success) shop = Rx(@"^(?:search for|search|find|look up|look for) (?<q>.+) (?:on|in) (?<w>amazon|flipkart|wikipedia|github|reddit)$").Match(s);
        if (shop.Success && !Rx(@"\b(and|then)\b").IsMatch(shop.Groups["q"].Value))
        {
            string q = Uri.EscapeDataString(shop.Groups["q"].Value.Trim()), w = shop.Groups["w"].Value;
            string url = w switch
            {
                "amazon" => $"https://www.amazon.{Amazon}/s?k={q}", "flipkart" => $"https://www.flipkart.com/search?q={q}",
                "wikipedia" => $"https://en.wikipedia.org/w/index.php?search={q}", "github" => $"https://github.com/search?q={q}", _ => $"https://www.reddit.com/search/?q={q}",
            };
            return Url(url, $"{char.ToUpperInvariant(w[0])}{w[1..]} · {shop.Groups["q"].Value.Trim()}");
        }
        return null;
    }

    /// <summary>The Amazon of the country set in Windows.</summary>
    static string Amazon => RegionInfo.CurrentRegion.TwoLetterISORegionName switch
    {
        "IN" => "in", "GB" => "co.uk", "CA" => "ca", "AU" => "com.au", "DE" => "de", "FR" => "fr", "IT" => "it", "ES" => "es", "JP" => "co.jp", "BR" => "com.br", "MX" => "com.mx", "AE" => "ae", _ => "com",
    };

    static bool SeveralApps(string s) => Rx(@"^(open|launch|start|close|quit|minimi[sz]e|maximi[sz]e) (.+)$").Match(s) is { Success: true } m
        && m.Groups[2].Value.Split(" and ") is { Length: > 1 } names && names.All(KnownApps.Contains);

    /// <summary>"open word and excel" → "open word", "open excel": the verb counts for both, when every name is an app everybody knows.</summary>
    static List<string> SameVerb(List<string> parts)
    {
        var first = Rx(@"^(?<v>open|launch|start|close|quit|minimi[sz]e|maximi[sz]e) (?<a>.+)$").Match(Normalise(parts[0]));
        if (!first.Success || !KnownApps.Contains(first.Groups["a"].Value) || !parts.Skip(1).All(p => KnownApps.Contains(Normalise(p)))) return parts;
        return [.. parts.Select((p, i) => i == 0 ? p : $"{first.Groups["v"].Value} {p}")];
    }
}
