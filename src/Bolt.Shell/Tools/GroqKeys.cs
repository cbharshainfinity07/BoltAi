using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// Up to <see cref="Max"/> Groq keys (each from its own account, so each has its own limits), stored together as one
/// DPAPI secret. Requests take turns across the keys; a key that hits a limit rests until Groq says it is free again
/// (per model: the limits are per model), and a key Groq rejects is skipped until Bolt restarts. Keys are never
/// logged: logs say "key 2".
/// </summary>
public static class GroqKeys
{
    public const int Max = 10;   // 5 until 2026-12-09; friends each give a key from their own account
    const string SecretName = "groq-keys", OldSecretName = "groq-key";

    static readonly object Gate = new();
    static List<string>? _keys;
    static int _turn;
    static readonly Dictionary<(string Key, string Model), DateTime> RestUntil = [];
    static readonly HashSet<string> Rejected = [];

    public static IReadOnlyList<string> All()
    {
        lock (Gate)
        {
            if (_keys is not null) return _keys;
            _keys = (Secrets.Load(SecretName) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // the single key saved before 2026-12-08 becomes key 1
            if (_keys.Count == 0 && Secrets.Load(OldSecretName) is { Length: > 0 } old)
            {
                _keys.Add(old);
                Secrets.Save(SecretName, old);
                Secrets.Save(OldSecretName, null);
                Log.Information("Groq keys: moved the saved key into the key list");
            }
            return _keys;
        }
    }

    public static bool Any => All().Count > 0;

    /// <summary>"Key 2 · …k3Fq": what Settings shows (the last 4 characters only).</summary>
    public static string Label(int i) => All() is var k && i < k.Count ? $"Key {i + 1}  ·  …{k[i][^Math.Min(4, k[i].Length)..]}" : "";

    /// <summary>Adds a key (already checked with Groq). False with a reason if it can't be added.</summary>
    public static (bool Ok, string Why) Add(string key)
    {
        lock (Gate)
        {
            var list = All().ToList();
            if (list.Contains(key)) return (false, "That key is already saved.");
            if (list.Count >= Max) return (false, $"Bolt keeps at most {Max} keys. Remove one first.");
            list.Add(key);
            Save(list);
            return (true, "");
        }
    }

    public static void RemoveAt(int i)
    {
        lock (Gate)
        {
            var list = All().ToList();
            if (i < 0 || i >= list.Count) return;
            list.RemoveAt(i);
            Save(list);
        }
    }

    static void Save(List<string> list)
    {
        Secrets.Save(SecretName, list.Count == 0 ? null : string.Join("\n", list));
        _keys = list;
        Log.Information("Groq keys: {N} saved", list.Count);
    }

    /// <summary>
    /// The next key to use for <paramref name="model"/>, taking turns. Null when none can be used now; then
    /// <paramref name="soonest"/> is how long until a resting key is free (null if no key can be used at all).
    /// </summary>
    public static (string Key, int Number)? Next(string model, out TimeSpan? soonest)
    {
        lock (Gate)
        {
            var keys = All();
            soonest = null;
            var now = DateTime.UtcNow;
            for (int n = 0; n < keys.Count; n++)
            {
                int i = (_turn + n) % keys.Count;
                string k = keys[i];
                if (Rejected.Contains(k)) continue;
                if (RestUntil.TryGetValue((k, model), out var until) && until > now)
                {
                    var wait = until - now;
                    if (soonest is null || wait < soonest) soonest = wait;
                    continue;
                }
                _turn = (i + 1) % keys.Count;
                return (k, i + 1);
            }
            return null;
        }
    }

    /// <summary>Groq said this key hit a limit on this model: don't use it for that long.</summary>
    public static void Rest(string key, string model, TimeSpan howLong)
    {
        lock (Gate) RestUntil[(key, model)] = DateTime.UtcNow + howLong;
    }

    /// <summary>Groq rejected the key (deleted or wrong): skip it until Bolt restarts or the keys change.</summary>
    public static void Reject(string key)
    {
        lock (Gate) Rejected.Add(key);
    }

    /// <summary>How many keys there are and how many Groq has rejected, for Settings.</summary>
    public static (int Count, int Rejected) Status()
    {
        lock (Gate) return (All().Count, All().Count(Rejected.Contains));
    }
}
