using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serilog;

namespace Bolt.Shell.Core;

/// <summary>
/// What Bolt remembers about the user (M5): facts ("city" = "Hyderabad") and voice shortcuts ("work mode" = "open VS
/// Code and Chrome"). A small file, %LOCALAPPDATA%\Bolt\memory.dat, encrypted with Windows DPAPI for this Windows user.
/// Facts go to the AI with each request so it doesn't ask again; nothing else reads them. "Forget …" removes one.
/// </summary>
public static class Memory
{
    public sealed record Fact(string Key, string Value, DateTime Saved);
    public sealed record Shortcut(string Phrase, string Does, DateTime Saved);
    sealed record Data(List<Fact> Facts, List<Shortcut> Shortcuts);

    public const int MaxFacts = 40, MaxShortcuts = 30;
    static readonly byte[] Salt = "Bolt.Memory.v1"u8.ToArray();
    static readonly object Gate = new();
    static Data? _data;

    static string FilePath => Path.Combine(SettingsStore.DataDir, "memory.dat");

    /// <summary>Never kept, even when asked: secrets and money details (Bolt says so instead).</summary>
    public static readonly Regex Secret = new(@"\b(passwords?|passcodes?|pin|otp|cvv|card number|credit card|debit card|bank account|account number|ifsc|upi pin|aadhaar|pan number|api key|secret)\b|\b\d{4}[ -]?\d{4}[ -]?\d{4}[ -]?\d{4}\b|\bgsk_\w+",
        RegexOptions.IgnoreCase);

    static Data Load()
    {
        if (_data is not null) return _data;
        try
        {
            if (File.Exists(FilePath))
            {
                var json = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Salt, DataProtectionScope.CurrentUser));
                var d = JsonSerializer.Deserialize<Data>(json);
                _data = new Data([.. (d?.Facts ?? []).Where(f => f is { Key: not null, Value: not null })], [.. (d?.Shortcuts ?? []).Where(s => s is { Phrase: not null, Does: not null })]);
            }
        }
        catch (Exception ex) { Log.Warning("Memory: can't read memory.dat ({Err}) — starting empty", ex.GetType().Name); SafeFile.PutAside(FilePath); }
        return _data ??= new Data([], []);
    }

    static void Save()
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_data));
            SafeFile.Write(FilePath, ProtectedData.Protect(bytes, Salt, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) { Log.Warning(ex, "Memory: couldn't save"); }
    }

    /// <summary>"My City" / "the city" / "city" are the same key.</summary>
    public static string KeyOf(string key) =>
        Regex.Replace(Regex.Replace(key.ToLowerInvariant().Trim(), @"^(my|the|our)\s+", ""), @"\s+", " ").Trim(' ', '.', '?');

    public static IReadOnlyList<Fact> Facts() { lock (Gate) return [.. Load().Facts]; }
    /// <summary>The city the user saved, e.g. "Mysuru, Karnataka"; empty if none.</summary>
    public static string City() => Facts().FirstOrDefault(f => f.Key is "city" or "home city" or "location" or "town")?.Value ?? "";

    // ---- names of people, so Bolt writes "Sahaj" and not "Saj" (agent/names.py). One fact, "names" = "Sahaj, Priya"; the AI isn't told it
    public const string NamesKey = "names";
    public const int MaxNames = 20;
    static readonly Regex Relation = new(@"^((best |close )?friend|brother|sister|wife|husband|mom|mum|mother|dad|father|son|daughter|boss|manager|teacher|girlfriend|boyfriend|partner|roommate|cousin|uncle|aunt)('?s name)?$", RegexOptions.IgnoreCase);

    /// <summary>The names Bolt should expect to hear: the ones it was taught, and "my brother is Naveen".</summary>
    public static IReadOnlyList<string> Names() =>
        [.. Taught().Concat(Facts().Where(f => Relation.IsMatch(f.Key)).SelectMany(f => SplitNames(f.Value))).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxNames)];

    static IEnumerable<string> SplitNames(string s) =>
        Regex.Split(s, @",|&| and ").Select(n => n.Trim(' ', '.')).Where(n => Regex.IsMatch(n, @"^\p{L}[\p{L}'’-]+( \p{L}[\p{L}'’.-]*){0,2}$"));

    static List<string> Taught() => [.. SplitNames(Facts().FirstOrDefault(f => f.Key == NamesKey)?.Value ?? "")];

    /// <summary>Adds one or more names ("Sahaj" or "Sahaj, Priya").</summary>
    public static (bool Ok, string Why) AddNames(string names)
    {
        var add = SplitNames(names).Select(n => char.ToUpper(n[0]) + n[1..]).ToList();
        if (add.Count == 0) return (false, "Say just the name, or type it in Settings › Memory");
        var all = Taught().Where(n => !add.Contains(n, StringComparer.OrdinalIgnoreCase)).Concat(add).ToList();
        if (all.Count > MaxNames) return (false, $"I can learn {MaxNames} names — say \"forget the name …\" to make room");
        var (ok, _, why) = Remember(NamesKey, string.Join(", ", all));
        return (ok, why);
    }

    /// <summary>The name as it was saved, or null if Bolt was never taught it.</summary>
    public static string? RemoveName(string name)
    {
        var all = Taught();
        if (all.FirstOrDefault(n => n.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } gone) return null;
        all.Remove(gone);
        if (all.Count == 0) Forget(NamesKey); else Remember(NamesKey, string.Join(", ", all));
        return gone;
    }

    public static IReadOnlyList<Shortcut> Shortcuts() { lock (Gate) return [.. Load().Shortcuts]; }

    /// <summary>Saves a fact, replacing one with the same key. Returns the old value (null if new), or throws nothing.</summary>
    public static (bool Ok, string? Old, string Why) Remember(string key, string value)
    {
        key = KeyOf(key); value = value.Trim().TrimEnd('.');
        if (key.Length == 0 || value.Length == 0) return (false, null, "Nothing to remember");
        if (Secret.IsMatch(key) || Secret.IsMatch(value)) return (false, null, "secret");
        if (key.Length > 60 || value.Length > 300) return (false, null, "That's too long to remember");
        lock (Gate)
        {
            var d = Load();
            var old = d.Facts.FirstOrDefault(f => f.Key == key);
            if (old is null && d.Facts.Count >= MaxFacts) return (false, null, $"I can remember {MaxFacts} things — say \"forget …\" to make room");
            d.Facts.RemoveAll(f => f.Key == key);
            d.Facts.Add(new Fact(key, value, DateTime.Now));
            Save();
            Log.Information("Memory: remembered {Key}", key);   // the value isn't logged
            return (true, old?.Value, "");
        }
    }

    /// <summary>Removes the fact with this key (or whose key contains these words). Returns what was removed.</summary>
    public static Fact? Forget(string key)
    {
        key = KeyOf(key);
        lock (Gate)
        {
            var d = Load();
            var f = d.Facts.FirstOrDefault(x => x.Key == key) ?? d.Facts.FirstOrDefault(x => x.Key.Contains(key) || key.Contains(x.Key));
            if (f is null) return null;
            d.Facts.Remove(f);
            Save();
            Log.Information("Memory: forgot {Key}", f.Key);
            return f;
        }
    }

    public static (bool Ok, string? Old, string Why) AddShortcut(string phrase, string does)
    {
        phrase = VoiceCommands.Normalise(phrase);
        does = does.Trim().TrimEnd('.');
        if (phrase.Length == 0 || does.Length == 0) return (false, null, "Say the phrase and what it should do");
        if (Secret.IsMatch(does)) return (false, null, "secret");
        if (VoiceCommands.Parse(phrase).Kind is not (VoiceIntentKind.Unknown or VoiceIntentKind.OpenApp))
            return (false, null, $"“{phrase}” is already a command");
        lock (Gate)
        {
            var d = Load();
            var old = d.Shortcuts.FirstOrDefault(s => s.Phrase == phrase);
            if (old is null && d.Shortcuts.Count >= MaxShortcuts) return (false, null, $"I can keep {MaxShortcuts} shortcuts — remove one first");
            d.Shortcuts.RemoveAll(s => s.Phrase == phrase);
            d.Shortcuts.Add(new Shortcut(phrase, does, DateTime.Now));
            Save();
            Log.Information("Memory: shortcut “{Phrase}” → “{Does}”", phrase, does);
            return (true, old?.Does, "");
        }
    }

    /// <summary>Forgets every fact and shortcut and deletes memory.dat (Settings › Memory › Forget everything), and the places asked about.</summary>
    public static void WipeAll()
    {
        lock (Gate)
        {
            _data = new Data([], []);
            Places.Clear();
            try { SafeFile.Delete(FilePath); } catch (Exception ex) { Log.Warning(ex, "Memory: couldn't delete memory.dat"); Save(); }
            Log.Information("Memory: wiped (Settings)");
        }
    }

    public static Shortcut? RemoveShortcut(string phrase)
    {
        phrase = VoiceCommands.Normalise(phrase);
        lock (Gate)
        {
            var d = Load();
            var s = d.Shortcuts.FirstOrDefault(x => x.Phrase == phrase) ?? d.Shortcuts.FirstOrDefault(x => x.Phrase.Contains(phrase));
            if (s is null) return null;
            d.Shortcuts.Remove(s);
            Save();
            Log.Information("Memory: removed shortcut “{Phrase}”", s.Phrase);
            return s;
        }
    }

    /// <summary>What a heard sentence stands for, if it is exactly a saved shortcut ("work mode").</summary>
    public static Shortcut? ShortcutFor(string heard)
    {
        string s = VoiceCommands.Normalise(heard);
        if (s.Length == 0) return null;
        lock (Gate) return Load().Shortcuts.FirstOrDefault(x => x.Phrase == s);
    }

    /// <summary>For the AI's instructions: "city: Hyderabad; work folder: D:\work". Never phone numbers or email addresses.</summary>
    public static string ForPrompt()
    {
        lock (Gate)
        {
            var d = Load();
            var facts = string.Join("; ", d.Facts.Where(f => !Messages.IsPrivate(f) && f.Key != NamesKey).Select(f => $"{f.Key}: {f.Value}"));
            var shortcuts = string.Join("; ", d.Shortcuts.Select(s => $"\"{s.Phrase}\" = {s.Does}"));
            return (facts.Length > 0 ? $"What you know about the user: {facts}." : "You know nothing saved about the user yet.")
                 + (shortcuts.Length > 0 ? $" Their voice shortcuts: {shortcuts}." : "");
        }
    }
}
