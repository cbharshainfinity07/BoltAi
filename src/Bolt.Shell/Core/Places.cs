using System.Text.Json;

namespace Bolt.Shell.Core;

/// <summary>Where the places the user asked about are, so each is looked up once. The last forty, encrypted for this Windows user like the memory; "Forget everything" clears it.</summary>
public static class Places
{
    public sealed record Spot(string Name, double Lat, double Lon, string Zone);

    static readonly object Gate = new();
    static List<KeyValuePair<string, Spot>>? _kept;

    static List<KeyValuePair<string, Spot>> Load()
    {
        if (_kept is not null) return _kept;
        try { return _kept = Secrets.Load("places") is { } json ? JsonSerializer.Deserialize<List<KeyValuePair<string, Spot>>>(json) ?? [] : []; }
        catch (JsonException) { return _kept = []; }
    }

    public static Spot? Get(string key) { lock (Gate) return Load().Where(p => p.Key == key).Select(p => p.Value).FirstOrDefault(); }

    public static void Keep(string key, Spot spot)
    {
        lock (Gate)
        {
            var l = Load();
            l.RemoveAll(p => p.Key == key);
            l.Add(new(key, spot));
            if (l.Count > 40) l.RemoveAt(0);
            try { Secrets.Save("places", JsonSerializer.Serialize(l)); } catch (System.IO.IOException) { }      // it's only a shortcut
        }
    }

    public static void Clear() { lock (Gate) { _kept = []; Secrets.Save("places", null); } }
}
