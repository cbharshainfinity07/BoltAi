using System.Text;
using System.Text.RegularExpressions;

namespace Bolt.Shell.Sense;

/// <summary>
/// "ಶುಭರಾತ್ರಿ" → "shubharaatri": words in an Indian script, written so an English voice can say them. Unicode lays all these scripts out
/// alike (the same letter sits at the same place in each block), so one table reads nine of them.
/// </summary>
public static class IndianScripts
{
    // Devanagari, Bengali, Gurmukhi, Gujarati, Odia, Tamil, Telugu, Kannada, Malayalam: 128 places each from U+0900
    const string Letters = @"[\u0900-\u0D7F]";
    static readonly Regex Run = new($@"{Letters}(?:[\u200C\u200D]|{Letters}|[ ,](?={Letters}))*", RegexOptions.CultureInvariant);

    static readonly Dictionary<int, string> Vowels = new()
    {
        [0x05] = "a", [0x06] = "aa", [0x07] = "i", [0x08] = "ee", [0x09] = "u", [0x0A] = "oo", [0x0B] = "ri", [0x0D] = "e", [0x0E] = "e", [0x0F] = "e",
        [0x10] = "ai", [0x11] = "o", [0x12] = "o", [0x13] = "o", [0x14] = "au",
    };
    static readonly Dictionary<int, string> Signs = new()
    {
        [0x3E] = "aa", [0x3F] = "i", [0x40] = "ee", [0x41] = "u", [0x42] = "oo", [0x43] = "ri", [0x45] = "e", [0x46] = "e", [0x47] = "e", [0x48] = "ai",
        [0x49] = "o", [0x4A] = "o", [0x4B] = "o", [0x4C] = "au", [0x4D] = "",
    };
    static readonly Dictionary<int, string> Consonants = new()
    {
        [0x15] = "k", [0x16] = "kh", [0x17] = "g", [0x18] = "gh", [0x19] = "ng", [0x1A] = "ch", [0x1B] = "chh", [0x1C] = "j", [0x1D] = "jh", [0x1E] = "ny",
        [0x1F] = "t", [0x20] = "th", [0x21] = "d", [0x22] = "dh", [0x23] = "n", [0x24] = "t", [0x25] = "th", [0x26] = "d", [0x27] = "dh", [0x28] = "n", [0x29] = "n",
        [0x2A] = "p", [0x2B] = "ph", [0x2C] = "b", [0x2D] = "bh", [0x2E] = "m", [0x2F] = "y", [0x30] = "r", [0x31] = "r", [0x32] = "l", [0x33] = "l", [0x34] = "zh",
        [0x35] = "v", [0x36] = "sh", [0x37] = "sh", [0x38] = "s", [0x39] = "h", [0x58] = "k", [0x59] = "kh", [0x5A] = "g", [0x5B] = "z", [0x5C] = "r", [0x5D] = "rh",
        [0x5E] = "f", [0x5F] = "y",
    };

    /// <summary>"Good night in Kannada is ಶುಭರಾತ್ರಿ." → "Good night in Kannada is shubharaatri (ಶುಭರಾತ್ರಿ)." Brackets aren't read out, so "Good night
    /// (ಶುಭರಾತ್ರಿ)" becomes "Good night: shubharaatri (ಶುಭರಾತ್ರಿ)", while "shubha raatri (ಶುಭ ರಾತ್ರಿ)" already says it and stays.</summary>
    public static string Readable(string text)
    {
        text = Regex.Replace(text, $@" ?\((?<w>[^()]*{Letters}[^()]*)\)", m =>
        {
            string read = Run.Replace(m.Groups["w"].Value, x => Read(x.Value)).Trim();
            return read.Length == 0 || SoundsLike(text[..m.Index], read) ? m.Value : $"{(m.Index == 0 ? "" : ": ")}{read}{m.Value}";
        });
        return Run.Replace(text, m => InBrackets(text, m.Index) || Read(m.Value) is not { Length: > 0 } r ? m.Value : $"{r} ({m.Value})");
    }

    /// <summary>Whether the words just before end with this reading, spelled a little differently ("station kahaan hai", "steshan kahaan hai").</summary>
    static bool SoundsLike(string before, string read)
    {
        static string Bones(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant().Replace('w', 'v').Replace('c', 'k').Replace('q', 'k'), "[^a-z]|[aeiouhy]", ""), @"(.)\1+", "$1");
        string want = Bones(read), all = Bones(before);
        if (want.Length == 0) return before.TrimEnd(' ', '.', '!', '?').EndsWith(read, StringComparison.OrdinalIgnoreCase);
        string got = all[Math.Max(0, all.Length - want.Length - 1)..];
        var same = new int[want.Length + 1, got.Length + 1];                  // the longest run of sounds both have, in order
        for (int i = 1; i <= want.Length; i++)
            for (int j = 1; j <= got.Length; j++)
                same[i, j] = want[i - 1] == got[j - 1] ? same[i - 1, j - 1] + 1 : Math.Max(same[i - 1, j], same[i, j - 1]);
        return same[want.Length, got.Length] >= Math.Ceiling(want.Length * 0.6);
    }

    static bool InBrackets(string s, int at) => at > 0 && s.LastIndexOf('(', at - 1) is >= 0 and var open && s.IndexOf(')', open) is var close && (close < 0 || close > at);

    public static string Read(string native) => string.Join(' ', native.Split(' ').Select(Word)).Replace(" ,", ",");

    static string Word(string w)
    {
        var o = new StringBuilder();
        bool open = false;                              // the last letter was a consonant, still with its own "a"
        int sounds = 0;
        bool north = false;
        foreach (char c in w)
        {
            if (c is < '\u0900' or > '\u0D7F') { if (open) o.Append('a'); open = false; if (c is not ('\u200C' or '\u200D')) o.Append(c); continue; }
            int k = c - 0x0900, at = k % 0x80;
            north = k / 0x80 <= 3;
            if (Signs.TryGetValue(at, out var sign)) { o.Append(sign); open = false; if (sign.Length > 0) sounds++; continue; }
            if (at == 0x3C || (k / 0x80 == 2 && at == 0x71)) continue;                                  // a dot that changes a letter a little; Punjabi's "double it"
            if (open) { o.Append('a'); sounds++; }
            open = false;
            if (Consonants.TryGetValue(at, out var con)) { o.Append(con); open = true; }
            else if (Vowels.TryGetValue(at, out var v)) { o.Append(v); sounds++; }
            else if (at is 0x01 or 0x02 || (k / 0x80 == 2 && at == 0x70)) o.Append('n');
            else if (at == 0x03) o.Append('h');
            else if (at is >= 0x66 and <= 0x6F) o.Append((char)('0' + at - 0x66));
        }
        if (open && !(north && sounds > 0)) o.Append('a');        // Hindi, Bengali, Punjabi and Gujarati drop the last "a": "raat", not "raata"
        return o.ToString();
    }
}
