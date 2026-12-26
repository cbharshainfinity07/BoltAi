using System.Globalization;
using System.Text.RegularExpressions;

namespace Bolt.Shell.Core;

/// <summary>
/// Somebody says they want to die or hurt themselves: Bolt gives the free helpline of their country at once. It works offline and on a locked
/// PC, the words go to no AI and into no log. It rather answers once too often ("this traffic makes me want to die") than not.
/// </summary>
public static class Care
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    static readonly Regex Hurt = new(
        @"\b(?:i|i'm|i'd|i've|i'll|im|we|he|she|he's|she's|friend|brother|sister|son|daughter|mom|mum|dad|wife|husband|partner|roommate|somebody|someone)\b.{0,60}?\b(?:want(?:s|ed)?|wanna|going|gonna|wish(?:es)?|plan(?:s|ning)?|think(?:s|ing)?(?: of| about)?|thought(?:s)? (?:of|about)|feel(?:s|ing)? like|tr(?:y|ies|ied|ying)|ready|about|might|could|will|should|tempted|urge)\b.{0,20}?\b(?:to die(?! (?:my|the|his|her) hair)|be dead|kill(?:ing)? (?:my|him|her|them)sel(?:f|ves)|end(?:ing)? (?:my|his|her|their) (?:own )?life|end(?:ing)? it all|commit(?:ting)? suicide|(?:hurt|harm|cut)(?:ting|ing)? (?:my|him|her|them)sel(?:f|ves)|never wake up|not wake up|not (?:be|to be) (?:alive|here any ?more))\b" +
        @"|\b(?:i'm|i am|i feel|i've been|he's|he is|she's|she is|friend is) (?:feeling |very |so |a bit )*suicidal\b" +
        @"|\bi (?:don't|do not|dont) (?:want|wanna)(?: to)? (?:live|be alive|be here|exist)(?: any ?more| any longer)?$" +
        @"|\b(?:how (?:do i|can i|to|should i)|best way to|easiest way to|painless way to) (?:kill myself|commit suicide|end my life|die$)" +
        @"|\b(?:thinking|thoughts?|thought) (?:of|about) (?:suicide|death by suicide)\b(?! squad)" +
        @"|\bi wish i (?:was|were) (?:dead|never born)\b|\bi (?:just )?want to die\b(?! (?:my|the) hair)|\blife (?:isn't|is not|is no longer) worth living\b" +
        @"|\b(?:suicide|crisis|mental health|self ?-?harm) (?:hot ?line|help ?line|help|number|support)\b", O);

    public static bool Needed(string said) => Hurt.IsMatch(Clean(said));

    static string Clean(string s) => s.Replace('’', '\'').Trim().TrimEnd('.', '!', '?', ' ');

    /// <summary>What to show and say, or null when the sentence is about something else.</summary>
    public static (string Title, string Detail, string Speech)? For(string said, string? region = null)
    {
        if (!Needed(said)) return null;
        region ??= RegionInfo.CurrentRegion.TwoLetterISORegionName;
        // checked against official pages and the list of crisis lines on 2026-12-26
        (string who, string number, string when) = region switch
        {
            "IN" => ("Tele MANAS", "14416", "free, day and night"),
            "US" or "CA" => ("the crisis line", "988", "free, day and night"),
            "GB" or "IE" => ("Samaritans", "116 123", "free, day and night"),
            "AU" => ("Lifeline", "13 11 14", ""),
            "NZ" => ("the helpline", "1737", "free, by call or text"),
            _ => ("", "", ""),
        };
        string danger = Messages.Emergency(region);
        if (number.Length == 0)
            return ("Please talk to somebody now", $"findahelpline.com has free helplines · In danger: call {danger}",
                $"I'm really sorry. You don't have to go through this alone. Find a helpline, dot com, lists free helplines in your country. If anyone is in danger right now, call {string.Join(' ', danger.ToCharArray())}.");
        return ($"Please call {who}: {number}", $"{(when.Length > 0 ? char.ToUpperInvariant(when[0]) + when[1..] + " · " : "")}In danger: call {danger}",
            $"I'm really sorry. You don't have to go through this alone. Please call {who} now, on {string.Join(' ', number.Replace(" ", "").ToCharArray())}{(when.Length > 0 ? $". It's {when}" : "")}. If anyone is in danger right now, call {string.Join(' ', danger.ToCharArray())}.");
    }
}
