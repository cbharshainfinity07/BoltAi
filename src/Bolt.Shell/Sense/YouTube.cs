using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// "Play X on YouTube": the first video of YouTube's own search page, so it plays instead of leaving a results list
/// (2026-12-08). The same page a browser would load; no account or key. Null when it can't be read (offline, a
/// consent page, a layout change): the caller opens the search page instead.
/// </summary>
public static class YouTube
{
    static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(6) };

    public sealed record Video(string Id, string Title)
    {
        public string Url => $"https://www.youtube.com/watch?v={Id}";
    }

    public static async Task<Video?> TopVideoAsync(string query)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query));
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            using var res = await Http.SendAsync(req);
            string html = await res.Content.ReadAsStringAsync();
            var m = Regex.Match(html, @"var ytInitialData\s*=\s*(\{.+?\});\s*</script>", RegexOptions.Singleline);
            if (!m.Success)
            {
                // the page isn't always laid out the same way (2026-12-08): find the first video entry directly
                var id = Regex.Match(html, @"""videoRenderer"":\{""videoId"":""([\w-]{11})""");
                var title = id.Success ? Regex.Match(html[id.Index..], @"""title"":\{""runs"":\[\{""text"":""((?:[^""\\]|\\.)*)""") : Match.Empty;
                Log.Information("YouTube: page read the simple way ({Status}): {Found}", (int)res.StatusCode, id.Success ? id.Groups[1].Value : "nothing");
                return id.Success ? new Video(id.Groups[1].Value, title.Success ? Regex.Unescape(title.Groups[1].Value) : "the top video") : null;
            }
            using var doc = JsonDocument.Parse(m.Groups[1].Value);
            // the first plain video in the results; ads ("adSlotRenderer"), Shorts and playlists use other names
            var v = FirstVideo(doc.RootElement);
            Log.Information("YouTube: top video for {Q}: {Title} ({Ms} ms)", query, v?.Title ?? "none", clock.ElapsedMilliseconds);
            return v;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Warning("YouTube: search page failed ({Err})", ex.GetType().Name);
            return null;
        }
    }

    static Video? FirstVideo(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (p.NameEquals("videoRenderer") && p.Value.TryGetProperty("videoId", out var id))
                    {
                        string title = p.Value.TryGetProperty("title", out var t) && t.TryGetProperty("runs", out var runs) && runs.GetArrayLength() > 0
                            ? runs[0].GetProperty("text").GetString() ?? "" : "";
                        return new Video(id.GetString()!, title);
                    }
                    if (FirstVideo(p.Value) is { } found) return found;
                }
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray()) if (FirstVideo(x) is { } found) return found;
                break;
        }
        return null;
    }
}
