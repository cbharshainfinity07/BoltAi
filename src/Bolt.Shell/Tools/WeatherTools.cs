using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// Weather from Open-Meteo (open-meteo.com: free, no key, no account; data CC BY 4.0). A web search said a city was
/// "32 °C now" at 7:49 am when it was 20 °C — it read the day's high (2026-12-09). This reads the current measurement.
/// Only the place name and its coordinates are sent; nothing about the user.
/// </summary>
public static class WeatherTools
{
    public static IEnumerable<ITool> All() => [new Weather(), new TimeIn()];

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, string Text)> Kept = new();

    /// <summary>The service's answer, kept for ten minutes in memory (its own numbers change every fifteen): "and tomorrow?" needs no second trip.</summary>
    static async Task<string> Get(string url)
    {
        if (Kept.TryGetValue(url, out var k) && DateTime.UtcNow - k.At < TimeSpan.FromMinutes(10)) return k.Text;
        string text = await SteadyHttp.GetAsync(url);
        if (Kept.Count > 30) Kept.Clear();
        Kept[url] = (DateTime.UtcNow, text);
        return text;
    }

    /// <summary>The clock somewhere else. "What time is it in New York" used to say the time here (2026-12-23).</summary>
    sealed class TimeIn : ITool
    {
        public string Name => "time_in";
        public string Description => "The current time and date in another city or country (use this for \"what time is it in ...\"; never work it out yourself). For a country with several time zones, pass its best known city.";
        public IReadOnlyList<ToolParam> Params => [new("place", "City, optionally with country, e.g. \"New York\"", Required: true), new("than", "for a time difference: the other place; empty = here")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string place = c.Arg("place");
            try
            {
                if (await Weather.Find(place) is not { } spot) return ToolResult.Fail($"I couldn't find “{place}”", "Check the spelling");
                var zone = TimeZoneInfo.FindSystemTimeZoneById(spot.Zone);
                var there = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
                string than = c.Arg("than");
                var other = than.Length == 0 || than == "here" ? TimeZoneInfo.Local : await Weather.Find(than) is { } b ? TimeZoneInfo.FindSystemTimeZoneById(b.Zone) : null;
                if (other is null) return ToolResult.Fail($"I couldn't find “{than}”", "Check the spelling");
                var gap = zone.GetUtcOffset(DateTime.UtcNow) - other.GetUtcOffset(DateTime.UtcNow);
                if (than.Length > 0)
                {
                    string size = $"{(int)Math.Abs(gap.TotalHours)} hour{(Math.Abs((int)gap.TotalHours) == 1 ? "" : "s")}{(gap.Minutes == 0 ? "" : $" and {Math.Abs(gap.Minutes)} minutes")}", its = spot.Name.Split(',')[0];
                    string which = than == "here" ? "here" : char.ToUpperInvariant(than[0]) + than[1..];
                    return new ToolResult(true, gap == TimeSpan.Zero ? $"{its} has the same time as {which}" : $"{its} is {size} {(gap > TimeSpan.Zero ? "ahead of" : "behind")} {which}", $"It's {there.ToString("h:mm tt", CultureInfo.InvariantCulture)} in {its} now");
                }
                string apart = gap == TimeSpan.Zero ? "the same as here"
                    : $"{(int)Math.Abs(gap.TotalHours)} h{(gap.Minutes == 0 ? "" : $" {Math.Abs(gap.Minutes)} min")} {(gap > TimeSpan.Zero ? "ahead of" : "behind")} here";
                return new ToolResult(true, $"It's {there.ToString("h:mm tt", CultureInfo.InvariantCulture)} in {spot.Name}", $"{there.ToString("dddd d MMMM", CultureInfo.InvariantCulture)}, {apart}");
            }
            catch (Exception ex)
            {
                Log.Warning("Time in a place: failed ({Err})", ex.Message);
                return ToolResult.Fail("I couldn't look up the time there", "The place service didn't answer");
            }
        }
    }

    sealed class Weather : ITool
    {
        public string Name => "weather";
        public string Description => "Current weather, sunrise, sunset, air quality and the forecast up to 7 days ahead for a place, from a weather service (use this, not web_answer). Empty place = the user's saved city.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("place", "City, optionally with state or country, e.g. \"Mysuru, Karnataka\"; empty for the saved city"),
            new("day", "today, tonight, tomorrow, weekend, or a date like 2026-12-26 (at most 7 days ahead); add morning, afternoon or evening for that part (\"tomorrow morning\")"),
            new("ask", "\"air\" for the air quality instead", Choices: ["air"]),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string place = c.Arg("place");
            var saved = Memory.Facts().FirstOrDefault(f => f.Key is "city" or "home city" or "location" or "town");
            if (place.Length == 0) place = saved?.Value ?? "";
            if (place.Length == 0) return ToolResult.Fail("Which city are you in?", "Say: remember my city is Hyderabad, or: weather in Hyderabad");
            try
            {
                var spot = await Find(place);
                if (spot is null && PlaceNames.Nearest(place) is { } meant)          // speech to text splits names it doesn't know: "Hyder about"
                {
                    Log.Information("Weather: no place “{Heard}”, taken as {City}", place, meant);
                    spot = await Find(meant);
                }
                if (spot is null)
                    return ToolResult.Fail($"I couldn't find “{place}”", "Not in the weather service's place list — check the spelling");
                var (name, lat, lon, _) = spot.Value;
                FixSaved(saved, name);
                if (c.Arg("ask") == "air") return await Air(name, lat, lon);
                bool metric = RegionInfo.CurrentRegion.IsMetric;
                string url = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +
                    "&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code" +
                    "&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max,weather_code,sunrise,sunset,uv_index_max,wind_speed_10m_max,apparent_temperature_min&hourly=temperature_2m,precipitation_probability,weather_code&forecast_days=8&timezone=auto" +
                    (metric ? "" : "&temperature_unit=fahrenheit&wind_speed_unit=mph");
                var j = JsonNode.Parse(await Get(url));
                string t = metric ? "°C" : "°F", w = metric ? "km/h" : "mph";
                int R(JsonNode? n) => (int)Math.Round(n?.GetValue<double>() ?? 0);
                var cur = j?["current"]; var day = j?["daily"];
                string asked = c.Arg("day").Trim().ToLowerInvariant();
                var named = System.Text.RegularExpressions.Regex.Match(asked, @"\b(tonight|night|morning|afternoon|evening)\b");
                string part = named.Value == "night" ? "tonight" : named.Value;
                asked = part.Length == 0 ? asked : asked.Replace(named.Value, "").Replace("this", "").Trim();
                var first = DateTime.Parse(day!["time"]![0]!.GetValue<string>(), CultureInfo.InvariantCulture);      // today, there
                int d = asked switch
                {
                    "tomorrow" => 1,
                    "weekend" or "this weekend" => first.DayOfWeek == DayOfWeek.Sunday ? 0 : DayOfWeek.Saturday - first.DayOfWeek,
                    _ => DateTime.TryParse(asked, CultureInfo.InvariantCulture, out var on) ? (on.Date - first).Days : 0,
                };
                if (d is < 0 or > 7) return ToolResult.Fail("I can only see 7 days ahead", "Pick a day in the coming week");
                string Day(int d) => $"{(d == 0 ? "Today" : d == 1 ? "Tomorrow" : first.AddDays(d).ToString("dddd d MMMM", CultureInfo.InvariantCulture))} {R(day?["temperature_2m_min"]?[d])}–{R(day?["temperature_2m_max"]?[d])} {t}, " +
                                  $"{Sky(R(day?["weather_code"]?[d]))}, {R(day?["precipitation_probability_max"]?[d])}% chance of rain";
                string forecast = Day(d);
                if (asked.Contains("weekend") && first.AddDays(d).DayOfWeek == DayOfWeek.Saturday && d < 7) forecast += ". " + Day(d + 1);
                // a part of the day has its own hours: the whole day's range said "21 to 31 °C tonight" (2026-12-23)
                var (h0, h1, clock) = part switch { "morning" => (6, 12, "6 AM to noon"), "afternoon" => (12, 17, "noon to 5 PM"), "evening" => (17, 22, "5 to 10 PM"), _ => (18, 24, "6 PM to midnight") };
                var hours = Enumerable.Range(d * 24 + h0, h1 - h0).ToList();
                int Lo() => hours.Min(h => R(j?["hourly"]?["temperature_2m"]?[h]));
                int Hi() => hours.Max(h => R(j?["hourly"]?["temperature_2m"]?[h]));
                int Wet() => hours.Max(h => R(j?["hourly"]?["precipitation_probability"]?[h]));
                string date = d == 0 ? "today" : d == 1 ? "tomorrow" : "on " + first.AddDays(d).ToString("dddd", CultureInfo.InvariantCulture);
                string whenPart = part == "tonight" ? (d == 0 ? "tonight" : $"{date} night") : d == 0 ? $"this {part}" : $"{date} {part}";
                if (part.Length > 0)
                    forecast = $"{char.ToUpperInvariant(whenPart[0])}{whenPart[1..]}, {clock}: {Lo()}–{Hi()} {t}, {Sky(R(j?["hourly"]?["weather_code"]?[hours[hours.Count / 2]]))}, {Wet()}% chance of rain";
                string Sun(string which) => DateTime.Parse(day![which]![d]!.GetValue<string>(), CultureInfo.InvariantCulture).ToString("h:mm tt", CultureInfo.InvariantCulture);
                forecast += $", sunrise {Sun("sunrise")}, sunset {Sun("sunset")}";
                // asked without the AI (OwnRequests): one sentence that answers the question itself
                string? Plain()
                {
                    string ask = c.Arg("ask"), where = name.Split(',')[0], when = part.Length > 0 ? whenPart : date;
                    if (ask.Length == 0) return null;
                    if (ask is "sunrise" or "sunset") return $"{(ask == "sunrise" ? "Sunrise" : "Sunset")} is at {Sun(ask)} {date} in {where}";
                    int rain = part.Length > 0 ? Wet() : R(day?["precipitation_probability_max"]?[d]);
                    int code = R(cur?["weather_code"]);
                    if (ask == "raining") return $"{(code is >= 51 and < 70 or >= 80 and < 85 or >= 95 ? "Yes" : "No")}, it's {Sky(code)} in {where} now";
                    if (ask is "rain" or "umbrella")
                    {
                        string yes = ask == "rain" ? "Probably, yes" : "Yes, take one", maybe = ask == "rain" ? "Maybe" : "It could help", no = ask == "rain" ? "Probably not" : "No, you won't need one";
                        bool both = asked.Contains("weekend") && first.AddDays(d).DayOfWeek == DayOfWeek.Saturday && d < 7;          // on a Saturday it answered for that day alone
                        int sunday = both ? R(day?["precipitation_probability_max"]?[d + 1]) : 0, saturday = rain;
                        rain = Math.Max(rain, sunday);
                        if (both) return $"{(rain >= 55 ? yes : rain >= 25 ? maybe : no)}: {saturday}% chance of rain on Saturday and {sunday}% on Sunday in {where}";
                        return $"{(rain >= 55 ? yes : rain >= 25 ? maybe : no)}: {rain}% chance of rain in {where} {when}";
                    }
                    if (ask == "humid")
                    {
                        int wet = R(cur?["relative_humidity_2m"]);
                        return $"It's {(wet >= 75 ? "humid" : wet >= 40 ? "not too humid" : "dry")} in {where} now, at {wet}%";
                    }
                    if (ask == "wind")
                    {
                        int blows = R(d == 0 ? cur?["wind_speed_10m"] : day?["wind_speed_10m_max"]?[d]), most = R(day?["wind_speed_10m_max"]?[d]);
                        double kmh = metric ? blows : blows * 1.609;
                        string how = kmh < 12 ? "calm" : kmh < 29 ? "a bit windy" : kmh < 50 ? "windy" : "very windy";
                        return d == 0 ? $"It's {how} in {where}: {blows} {w} now, up to {Math.Max(blows, most)} today" : $"It will be {how} in {where} {date}, with up to {blows} {w}";
                    }
                    if (ask == "uv")
                    {
                        int uv = R(day?["uv_index_max"]?[d]);
                        string word = uv < 3 ? "low, no sunscreen needed" : uv < 6 ? "moderate, sunscreen helps" : uv < 8 ? "high, wear sunscreen" : uv < 11 ? "very high, wear sunscreen and stay in the shade at noon" : "extreme, stay out of the sun at noon";
                        return $"The UV index in {where} goes up to {uv} {date}: {word}";
                    }
                    if (ask is "high" or "low")
                    {
                        int top = part.Length > 0 ? Hi() : R(day?["temperature_2m_max"]?[d]), bottom = part.Length > 0 ? Lo() : R(day?["temperature_2m_min"]?[d]);
                        return ask == "high" ? $"It gets up to {top} {t} in {where} {when}" : $"It goes down to {bottom} {t} in {where} {when}";
                    }
                    if (ask == "jacket")
                    {
                        int low = part.Length > 0 ? Lo() : R(day?["temperature_2m_min"]?[d]);
                        double c0 = metric ? low : (low - 32) / 1.8;
                        return $"{(c0 < 15 ? "Yes, take one" : c0 < 20 ? "A light one could help" : "No, you won't need one")}: it goes down to {low} {t} in {where} {when}{(rain >= 55 ? $", and rain is likely ({rain}%)" : "")}";
                    }
                    if (ask == "week")
                    {
                        int low = Enumerable.Range(0, 7).Min(i => R(day?["temperature_2m_min"]?[i])), top = Enumerable.Range(0, 7).Max(i => R(day?["temperature_2m_max"]?[i]));
                        string sky = Enumerable.Range(0, 7).GroupBy(i => Sky(R(day?["weather_code"]?[i]))).OrderByDescending(g => g.Count()).First().Key;
                        var wetDays = Enumerable.Range(0, 7).Where(i => R(day?["precipitation_probability_max"]?[i]) >= 50).Select(i => i == 0 ? "today" : i == 1 ? "tomorrow" : first.AddDays(i).ToString("dddd", CultureInfo.InvariantCulture)).ToList();
                        string rains = wetDays.Count switch { 0 => "no rain expected", 7 => "rain likely every day", 1 => $"rain likely {(wetDays[0][0] is 't' ? "" : "on ")}{wetDays[0]}", _ => $"rain likely {string.Join(", ", wetDays.SkipLast(1))} and {wetDays[^1]}" };
                        if ((metric ? low : (low - 32) / 1.8) < 1) rains = rains.Replace("rain", "rain or snow");
                        return $"The next 7 days in {where}: {low} to {top} {t}, mostly {sky}, {rains}";
                    }
                    if (asked.Contains("weekend")) return $"{where}: {forecast[..forecast.LastIndexOf(", sunrise")]}";
                    if (part.Length > 0) return $"{where} {whenPart}: {Sky(R(j?["hourly"]?["weather_code"]?[hours[hours.Count / 2]]))}, {Lo()} to {Hi()} {t}, {Wet()}% chance of rain";
                    return d == 0 ? $"It's {R(cur?["temperature_2m"])} {t} and {Sky(code)} in {where}, with a high of {R(day?["temperature_2m_max"]?[0])} and {rain}% chance of rain today"
                                  : $"{where} {when}: {Sky(R(day?["weather_code"]?[d]))}, {R(day?["temperature_2m_min"]?[d])} to {R(day?["temperature_2m_max"]?[d])} {t}, {rain}% chance of rain";
                }
                string now = $"Now {R(cur?["temperature_2m"])} {t} (feels like {R(cur?["apparent_temperature"])} {t}), {Sky(R(cur?["weather_code"]))}, " +
                             $"humidity {R(cur?["relative_humidity_2m"])}%, wind {R(cur?["wind_speed_10m"])} {w}, measured {cur?["time"]?.GetValue<string>()?[11..]} local time";
                return new ToolResult(true, Plain() ?? $"Weather in {name}", d == 0 ? $"{now}. {forecast}." : $"{forecast}.");
            }
            catch (Exception ex)
            {
                Log.Warning("Weather: failed ({Err})", ex.Message);
                return ToolResult.Fail("I couldn't get the weather", "The weather service didn't answer");
            }
        }

        /// <summary>The air right now, on the US scale (India's own has other steps), with what it means.</summary>
        static async Task<ToolResult> Air(string name, double lat, double lon)
        {
            var j = JsonNode.Parse(await Get($"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}&current=us_aqi,pm2_5&timezone=auto"));
            if (j?["current"]?["us_aqi"]?.GetValue<double>() is not { } index) return ToolResult.Fail("I couldn't get the air quality", "The weather service has none for that place");
            string word = index switch { <= 50 => "good", <= 100 => "okay", <= 150 => "bad for sensitive people", <= 200 => "unhealthy", <= 300 => "very unhealthy", _ => "hazardous" };
            return new ToolResult(true, $"The air in {name.Split(',')[0]} is {word} right now, with an index of {index:0}", $"US air quality index; fine dust PM2.5: {j["current"]?["pm2_5"]?.GetValue<double>():0} µg/m³");
        }

        /// <summary>
        /// Speech to text saved a city with one letter wrong, which the weather service can't find, so every request failed once
        /// before the AI retried with the right spelling (2026-12-09). When a place found here is the saved city with a letter or two
        /// different, the saved spelling is corrected.
        /// </summary>
        static void FixSaved(Memory.Fact? saved, string found)
        {
            if (saved is null) return;
            string a = saved.Value.Split(',')[0].Trim().ToLowerInvariant(), b = found.Split(',')[0].Trim().ToLowerInvariant();
            if (a == b || Distance(a, b) > 2) return;
            if (Memory.Remember(saved.Key, found).Ok) Log.Information("Weather: corrected the saved {Key}'s spelling", saved.Key);
        }

        static int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        /// <summary>"Mysuru, Karnataka" → the best match, preferring one whose state or country has the extra words.</summary>
        internal static async Task<(string Name, double Lat, double Lon, string Zone)?> Find(string place)
        {
            string home = RegionInfo.CurrentRegion.TwoLetterISORegionName, key = $"{home} {PlaceNames.Plain(place)}";
            if (Places.Get(key) is { } known) return (known.Name, known.Lat, known.Lon, known.Zone);
            var (search, say) = PlaceNames.For(place);
            var parts = search.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string name = parts[0], hint = string.Join(" ", parts.Skip(1)).ToLowerInvariant();
            // everywhere, and in the user's own country, which a common name can push out of the first ten
            string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(name)}&count=10&language=en&format=json";
            var found = await Task.WhenAll(Get(url), Get($"{url}&countryCode={home}"));
            var list = found.SelectMany(t => JsonNode.Parse(t)?["results"] as JsonArray ?? []).ToList();
            if (list.Count == 0) return null;
            var best = list.OrderByDescending(r =>
                    hint.Length > 0 && $"{r?["admin1"]} {r?["country"]}".ToLowerInvariant().Contains(hint) ? 1 : 0)
                .ThenByDescending(r => PlaceNames.Score(name, r?["name"]?.ToString() ?? "", r?["country_code"]?.ToString() ?? "", r?["population"]?.GetValue<double>() ?? 0, r?["feature_code"]?.ToString() ?? "", home))
                .First();
            string label = string.Join(", ", new[] { best?["name"]?.ToString(), best?["admin1"]?.ToString() }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
            if (say.Length > 0) label = say;
            var spot = new Places.Spot(label, best!["latitude"]!.GetValue<double>(), best["longitude"]!.GetValue<double>(), best["timezone"]?.ToString() ?? "");
            Places.Keep(key, spot);
            return (spot.Name, spot.Lat, spot.Lon, spot.Zone);
        }

        /// <summary>WMO weather codes as words.</summary>
        static string Sky(int code) => code switch
        {
            0 => "clear sky",
            1 => "mainly clear",
            2 => "partly cloudy",
            3 => "overcast",
            45 or 48 => "foggy",
            51 or 53 or 55 or 56 or 57 => "drizzle",
            61 or 63 or 66 => "rain",
            65 or 67 => "heavy rain",
            71 or 73 or 75 or 77 => "snow",
            80 or 81 => "rain showers",
            82 => "heavy rain showers",
            85 or 86 => "snow showers",
            95 => "thunderstorms",
            96 or 99 => "thunderstorms with hail",
            _ => "mixed weather",
        };
    }
}
