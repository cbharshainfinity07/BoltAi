using System.Globalization;
using System.Text;

namespace Bolt.Shell.Core;

/// <summary>
/// Names people say that the place service doesn't know, or knows somewhere else: "Bangalore" was a place in Pakistan for it, "Goa" was Genoa
/// in Italy, "Kerala" a village in Finland (2026-12-26). States and regions stand for the city people mean by them, their capital.
/// </summary>
public static class PlaceNames
{
    /// <summary>What was said → what to look up, and the name to say back when it isn't that city's own.</summary>
    static readonly Dictionary<string, (string Search, string Say)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        // India: names from before
        ["bangalore"] = ("Bengaluru, Karnataka", ""), ["bengalore"] = ("Bengaluru, Karnataka", ""), ["mysore"] = ("Mysuru, Karnataka", ""), ["mangalore"] = ("Mangaluru, Karnataka", ""),
        ["belgaum"] = ("Belagavi, Karnataka", ""), ["gulbarga"] = ("Kalaburagi, Karnataka", ""), ["bijapur"] = ("Vijayapura, Karnataka", ""), ["bellary"] = ("Ballari, Karnataka", ""),
        ["shimoga"] = ("Shivamogga, Karnataka", ""), ["tumkur"] = ("Tumakuru, Karnataka", ""), ["hospet"] = ("Hosapete, Karnataka", ""), ["chikmagalur"] = ("Chikkamagaluru, Karnataka", ""),
        ["bombay"] = ("Mumbai, Maharashtra", ""), ["poona"] = ("Pune, Maharashtra", ""), ["calcutta"] = ("Kolkata, West Bengal", ""), ["madras"] = ("Chennai, Tamil Nadu", ""),
        ["trichy"] = ("Tiruchirappalli, Tamil Nadu", ""), ["tanjore"] = ("Thanjavur, Tamil Nadu", ""), ["tuticorin"] = ("Thoothukudi, Tamil Nadu", ""), ["pondicherry"] = ("Puducherry", ""), ["pondy"] = ("Puducherry", ""),
        ["trivandrum"] = ("Thiruvananthapuram, Kerala", ""), ["cochin"] = ("Kochi, Kerala", ""), ["calicut"] = ("Kozhikode, Kerala", ""), ["alleppey"] = ("Alappuzha, Kerala", ""), ["trichur"] = ("Thrissur, Kerala", ""), ["quilon"] = ("Kollam, Kerala", ""), ["palghat"] = ("Palakkad, Kerala", ""),
        ["gurgaon"] = ("Gurugram, Haryana", ""), ["allahabad"] = ("Prayagraj, Uttar Pradesh", ""), ["banaras"] = ("Varanasi, Uttar Pradesh", ""), ["benares"] = ("Varanasi, Uttar Pradesh", ""), ["kashi"] = ("Varanasi, Uttar Pradesh", ""), ["simla"] = ("Shimla, Himachal Pradesh", ""),
        ["manali"] = ("Manali, Himachal Pradesh", ""),
        // India: states and regions
        ["goa"] = ("Panjim, Goa", "Goa"), ["coorg"] = ("Madikeri, Karnataka", "Coorg"), ["kodagu"] = ("Madikeri, Karnataka", "Kodagu"), ["kashmir"] = ("Srinagar, Kashmir", "Srinagar, Kashmir"), ["jammu and kashmir"] = ("Srinagar, Kashmir", "Srinagar, Kashmir"),
        ["ladakh"] = ("Leh, Ladakh", "Leh, Ladakh"), ["sikkim"] = ("Gangtok, Sikkim", ""), ["kerala"] = ("Thiruvananthapuram, Kerala", ""), ["karnataka"] = ("Bengaluru, Karnataka", ""), ["tamil nadu"] = ("Chennai, Tamil Nadu", ""),
        ["andhra pradesh"] = ("Vijayawada, Andhra Pradesh", ""), ["telangana"] = ("Hyderabad, Telangana", ""), ["maharashtra"] = ("Mumbai, Maharashtra", ""), ["gujarat"] = ("Ahmedabad, Gujarat", ""), ["rajasthan"] = ("Jaipur, Rajasthan", ""),
        ["assam"] = ("Guwahati, Assam", ""), ["bihar"] = ("Patna, Bihar", ""), ["west bengal"] = ("Kolkata, West Bengal", ""), ["odisha"] = ("Bhubaneswar, Odisha", ""), ["uttar pradesh"] = ("Lucknow, Uttar Pradesh", ""), ["madhya pradesh"] = ("Bhopal, Madhya Pradesh", ""),
        ["himachal"] = ("Shimla, Himachal Pradesh", ""), ["himachal pradesh"] = ("Shimla, Himachal Pradesh", ""), ["uttarakhand"] = ("Dehradun, Uttarakhand", ""), ["haryana"] = ("Gurugram, Haryana", ""), ["jharkhand"] = ("Ranchi, Jharkhand", ""), ["chhattisgarh"] = ("Raipur, Chhattisgarh", ""), ["meghalaya"] = ("Shillong, Meghalaya", ""),
        // elsewhere
        ["nyc"] = ("New York", ""), ["new york city"] = ("New York", ""), ["la"] = ("Los Angeles", ""), ["sf"] = ("San Francisco", ""), ["washington dc"] = ("Washington, District of Columbia", ""), ["dc"] = ("Washington, District of Columbia", ""),
        ["peking"] = ("Beijing", ""), ["saigon"] = ("Ho Chi Minh City", ""), ["rangoon"] = ("Yangon", ""),
    };

    /// <summary>"Bangalore" → "Bengaluru, Karnataka"; a name with its state or country ("Madras, Oregon") is left alone unless that is India or the state itself.</summary>
    public static (string Search, string Say) For(string place)
    {
        var parts = place.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !Known.TryGetValue(parts[0], out var k)) return (place, "");
        string hint = string.Join(' ', parts.Skip(1));
        return hint.Length == 0 || hint.Equals("India", StringComparison.OrdinalIgnoreCase) || k.Search.Contains(hint, StringComparison.OrdinalIgnoreCase) ? k : (place, "");
    }

    static readonly Lazy<string[]> Cities = new(() =>
    {
        using var f = typeof(PlaceNames).Assembly.GetManifestResourceStream("places.txt");
        if (f is null) return [];
        using var r = new System.IO.StreamReader(f);
        return [.. r.ReadToEnd().Split('\n').Where(l => !l.StartsWith('#')).SelectMany(l => l.Split(',')).Select(p => p.Trim()).Where(p => p.Length > 0)];
    });

    /// <summary>"Hyder about" → "Hyderabad": the one well-known city whose letters are nearest to a name that no list knows; null when none is, or two are.</summary>
    public static string? Nearest(string heard)
    {
        static string Letters(string s) => string.Concat(Plain(s).Where(char.IsLetter));
        string said = Letters(heard.Split(',')[0]);
        if (said.Length < 5) return null;
        var near = Cities.Value.Select(c => (City: c, Off: Apart(said, Letters(c)))).Where(x => x.Off <= Math.Max(1, said.Length / 4) || Letters(x.City).StartsWith(said[..3]) && x.Off <= said.Length * 2 / 5).OrderBy(x => x.Off).Take(2).ToList();
        return near.Count == 0 || near.Count == 2 && near[0].Off == near[1].Off ? null : near[0].City;
    }

    /// <summary>How many letters have to be added, dropped or changed to turn one into the other.</summary>
    static int Apart(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++) (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[b.Length];
    }

    /// <summary>"Shīmla" → "shimla".</summary>
    public static string Plain(string s) => string.Concat(s.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant().Trim();

    /// <summary>How likely this is the place meant: big ones first, those of the user's own country before others, airports and hills last.</summary>
    public static double Score(string asked, string name, string country, double population, string kind, string home)
    {
        double s = Math.Max(population, 500);
        if (Plain(name) == Plain(asked)) s *= 3;
        if (country.Equals(home, StringComparison.OrdinalIgnoreCase)) s *= 10;
        if (!(kind.StartsWith("PPL") || kind.StartsWith("ADM") || kind.StartsWith("PCL") || kind.StartsWith("ISL"))) s *= .001;
        return s;
    }
}
