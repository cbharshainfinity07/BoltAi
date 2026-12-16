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
    public static IEnumerable<ITool> All() => [new Weather()];

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    sealed class Weather : ITool
    {
        public string Name => "weather";
        public string Description => "Current weather and today's / tomorrow's forecast for a place, from a weather service (use this, not web_answer, for weather and temperature). Empty place = the user's saved city.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("place", "City, optionally with state or country, e.g. \"Mysuru, Karnataka\"; empty for the saved city"),
            new("day", "Which day", Choices: ["today", "tomorrow"]),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string place = c.Arg("place");
            var saved = Memory.Facts().FirstOrDefault(f => f.Key is "city" or "home city" or "location" or "town");
            if (place.Length == 0) place = saved?.Value ?? "";
            if (place.Length == 0) return ToolResult.Fail("Which city are you in?", "No place named and no city saved");
            try
            {
                var spot = await Find(place);
                if (spot is null)
                    return ToolResult.Fail($"I couldn't find “{place}”", "Not in the weather service's place list — check the spelling");
                var (name, lat, lon) = spot.Value;
                FixSaved(saved, name);
                bool metric = RegionInfo.CurrentRegion.IsMetric;
                string url = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +
                    "&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code" +
                    "&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max,weather_code&forecast_days=2&timezone=auto" +
                    (metric ? "" : "&temperature_unit=fahrenheit&wind_speed_unit=mph");
                var j = JsonNode.Parse(await Http.GetStringAsync(url));
                string t = metric ? "°C" : "°F", w = metric ? "km/h" : "mph";
                int R(JsonNode? n) => (int)Math.Round(n?.GetValue<double>() ?? 0);
                var cur = j?["current"]; var day = j?["daily"];
                int d = c.Arg("day") == "tomorrow" ? 1 : 0;
                string forecast = $"{(d == 0 ? "Today" : "Tomorrow")} {R(day?["temperature_2m_min"]?[d])}–{R(day?["temperature_2m_max"]?[d])} {t}, " +
                                  $"{Sky(R(day?["weather_code"]?[d]))}, {R(day?["precipitation_probability_max"]?[d])}% chance of rain";
                string now = $"Now {R(cur?["temperature_2m"])} {t} (feels like {R(cur?["apparent_temperature"])} {t}), {Sky(R(cur?["weather_code"]))}, " +
                             $"humidity {R(cur?["relative_humidity_2m"])}%, wind {R(cur?["wind_speed_10m"])} {w}, measured {cur?["time"]?.GetValue<string>()?[11..]} local time";
                return new ToolResult(true, $"Weather in {name}", d == 0 ? $"{now}. {forecast}." : $"{forecast}.");
            }
            catch (Exception ex)
            {
                Log.Warning("Weather: failed ({Err})", ex.Message);
                return ToolResult.Fail("I couldn't get the weather", "The weather service didn't answer");
            }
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
        static async Task<(string Name, double Lat, double Lon)?> Find(string place)
        {
            var parts = place.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string name = parts[0], hint = string.Join(" ", parts.Skip(1)).ToLowerInvariant();
            var j = JsonNode.Parse(await Http.GetStringAsync(
                $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(name)}&count=10&language=en&format=json"));
            if (j?["results"] is not JsonArray { Count: > 0 } list) return null;
            var best = list.OrderByDescending(r =>
                    hint.Length > 0 && $"{r?["admin1"]} {r?["country"]}".ToLowerInvariant().Contains(hint) ? 1 : 0)
                .ThenByDescending(r => r?["population"]?.GetValue<double>() ?? 0)
                .First();
            string label = string.Join(", ", new[] { best?["name"]?.ToString(), best?["admin1"]?.ToString() }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
            return (label, best!["latitude"]!.GetValue<double>(), best["longitude"]!.GetValue<double>());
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
