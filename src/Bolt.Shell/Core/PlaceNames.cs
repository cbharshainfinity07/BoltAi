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
