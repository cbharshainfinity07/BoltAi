using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace Bolt.Shell.Core;

public sealed class BoltSettings
{
    public PlacementMode Placement { get; set; } = PlacementMode.MacNotch;
    public MotionPreset Motion { get; set; } = MotionPreset.Apple;
    public bool HideInFullscreen { get; set; } = true;
    /// <summary>The resting notch slides away while an app window is under it, so browser tabs there can be seen and clicked.</summary>
    public bool MakeRoom { get; set; } = true;
    /// <summary>Collapse the expanded island this many seconds after the pointer leaves it.</summary>
    public double CollapseDelaySeconds { get; set; } = 1.2;

    // Phase 1 — which system events the island shows
    public bool SenseBattery { get; set; } = true;
    public bool SenseVolume { get; set; } = true;
    public bool SenseBrightness { get; set; } = true;
    public bool SenseNetwork { get; set; } = true;
    public bool SenseBluetooth { get; set; } = true;
    public bool SenseUsb { get; set; } = true;

    // Phase 2 — now playing from apps that use Windows media controls
    public bool SenseMedia { get; set; } = true;

    // Phase 4 — notifications from other apps (needs the packaged build and the user's permission in Windows)
    public bool SenseNotifications { get; set; } = true;
    /// <summary>A short sound for a new message; the file is the user's own choice, empty = Bolt's chime.</summary>
    public bool MessageSound { get; set; } = true;
    public string MessageSoundFile { get; set; } = "";
    /// <summary>Do Not Disturb: notifications still go to history but don't pop on the island.</summary>
    public bool DoNotDisturb { get; set; }
    /// <summary>Phase 7 M2: requests the quick commands don't know go to the AI planner (needs the user's own Groq key).</summary>
    public bool AiPlanner { get; set; } = true;
    /// <summary>Groq model for the planner. gpt-oss-20b is the faster, smaller choice.</summary>
    public string AiModel { get; set; } = "openai/gpt-oss-120b";
    /// <summary>When Bolt isn't sure what it heard, the AI gets up to three versions of the sentence and takes the one that makes sense.</summary>
    public bool AiChoosesWords { get; set; } = true;

    /// <summary>Phone control (docs/phone.md): off until switched on. The relay passes the locked messages along; empty = none set.</summary>
    public bool PhoneControl { get; set; }
    public string PhoneRelay { get; set; } = "";
    /// <summary>A phone may also see the screen and use the mouse and keyboard; its PIN is asked every time.</summary>
    public bool PhoneScreen { get; set; }
    /// <summary>While a phone is connected and the PC is plugged in, don't let it fall asleep by itself.</summary>
    public bool PhoneKeepAwake { get; set; } = true;
    public PreviewMode NotifyPreviews { get; set; } = PreviewMode.HideSensitive;
    /// <summary>Apps (display names) whose notifications Bolt ignores.</summary>
    public string[] MutedApps { get; set; } = [];

    // Phase 5 — utilities. Off = no button, no menu item, no timer running.
    public bool UtilTimer { get; set; } = true;
    public bool UtilStopwatch { get; set; } = true;
    public bool UtilNotes { get; set; } = true;
    /// <summary>Clipboard history is opt-in (like Windows' own): off until you turn it on.</summary>
    public bool UtilClipboard { get; set; }
    public bool UtilMonitor { get; set; } = true;
    public bool UtilLauncher { get; set; } = true;
    /// <summary>Drop files on the island to keep them handy (references only, in memory).</summary>
    public bool UtilShelf { get; set; } = true;
    public bool UtilDownloads { get; set; } = true;
    public bool UtilScreenshots { get; set; } = true;
    public bool UtilCalendar { get; set; } = true;

    // Phase 6 — Bolt Voice (all on this PC; Ctrl+Alt+Space, or "Hey Bolt" once its model is trained)
    public bool Voice { get; set; } = true;
    public bool VoiceReplies { get; set; } = true;
    /// <summary>Voice for spoken replies, by its id ("" = Heart (natural) when installed, else Zira, else Windows' default; "natural:af_bella" = a natural voice).</summary>
    public string ReplyVoice { get; set; } = "";
    public bool VoiceWake { get; set; } = true;
    /// <summary>Starts / cancels listening. If another app already owns it, Bolt falls back to Ctrl+Alt+M, then Alt+Shift+M.</summary>
    public string VoiceHotkey { get; set; } = "Ctrl+Alt+Space";
    /// <summary>Apps on the launcher card (up to 6), by their Start menu id.</summary>
    public Sense.AppEntry[] PinnedApps { get; set; } = [];
    /// <summary>Last timer length picked, in minutes.</summary>
    public int TimerMinutes { get; set; } = 5;

    public BoltSettings Clone() => (BoltSettings)MemberwiseClone();
}

public enum PreviewMode { Show, HideSensitive, HideAll }

/// <summary>JSON settings in %LOCALAPPDATA%\Bolt\settings.json.</summary>
public sealed class SettingsStore
{
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bolt");
    static string FilePath => Path.Combine(DataDir, "settings.json");

    /// <summary>
    /// Dev only: the tests are on for 12 hours after somebody made the file voice-tests.on. Then a voice-test.txt runs as if spoken, and shutting
    /// down, locking and the like are only pretended. It was a setting until a forgotten one kept a real PC from shutting down (2026-12-27).
    /// </summary>
    public static bool Testing => TestsOn(TestsEnd, DateTime.UtcNow);
    public static bool TestsOn(DateTime end, DateTime now) => end - now is { Ticks: > 0, TotalHours: <= 12 };
    public static DateTime TestsEnd => File.GetLastWriteTimeUtc(Path.Combine(DataDir, "voice-tests.on")).AddHours(12);   // no such file: the year 1601

    /// <summary>
    /// The app was called Mira until 2026-12-08. On the first start as Bolt, copies settings, notes and other files
    /// (not logs) from %LOCALAPPDATA%\Mira, leaving the old folder as it is. Returns how many files were copied.
    /// </summary>
    public static int CarryOverFromMira()
    {
        string old = Path.Combine(Path.GetDirectoryName(DataDir)!, "Mira");
        if (Directory.Exists(DataDir) || !Directory.Exists(old)) return 0;
        int n = 0;
        try
        {
            Directory.CreateDirectory(DataDir);
            foreach (var f in Directory.GetFiles(old))
            {
                File.Copy(f, Path.Combine(DataDir, Path.GetFileName(f)));
                n++;
            }
        }
        catch { /* best effort: Bolt starts with defaults for anything not copied */ }
        return n;
    }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public BoltSettings Current { get; private set; } = new();
    public event Action<BoltSettings>? Changed;

    public void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Current = Read(File.ReadAllText(FilePath));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Settings file unreadable; using defaults");
            Current = new();
            try { File.Copy(FilePath, FilePath + ".unreadable", overwrite: true); } catch { /* the next change writes a new one */ }
        }
    }

    /// <summary>One setting at a time: one that is missing, null or of the wrong kind is its default and costs none of the others.
    /// (Until 2027-01-02 a null kept Bolt from starting, and one wrong value threw all settings away.)</summary>
    public static BoltSettings Read(string json)
    {
        var s = new BoltSettings();
        using var doc = JsonDocument.Parse(json);
        foreach (var p in typeof(BoltSettings).GetProperties())
        {
            if (!p.CanWrite || !doc.RootElement.TryGetProperty(p.Name, out var v)) continue;
            try { if (v.Deserialize(p.PropertyType, Json) is { } x && !(x is Array a && a.Cast<object?>().Contains(null))) p.SetValue(s, x); }
            catch (JsonException) { Log.Warning("Settings: {Name} can't be read, so it's as new", p.Name); }
        }
        s.PinnedApps = [.. s.PinnedApps.Where(a => a.Id is not null && a.Name is not null)];
        s.CollapseDelaySeconds = Math.Clamp(s.CollapseDelaySeconds, 0.2, 60);
        s.TimerMinutes = Math.Clamp(s.TimerMinutes, 1, 24 * 60);
        return s;
    }

    public void Update(Action<BoltSettings> change)
    {
        var next = Current.Clone();
        change(next);
        Current = next;
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Error(ex, "Could not save settings"); }
        Changed?.Invoke(Current);
    }
}
