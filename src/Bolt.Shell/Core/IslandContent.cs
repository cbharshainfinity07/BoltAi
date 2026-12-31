namespace Bolt.Shell.Core;

/// <summary>What the island shows. Preview states are mock layouts and are always labelled PREVIEW on screen.</summary>
public enum IslandStateId
{
    Idle,
    Clock,              // real: current time and date (opened by clicking the island)
    PreviewCompact,     // mock
    PreviewSplit,       // mock: compact + second-activity bubble
    PreviewExpanded84,  // mock
    PreviewExpanded124, // mock
    PreviewExpanded160, // mock

    // Phase 2 — Bolt Media (real media sessions). Not transient: it stays while something plays.
    MediaCompact, MediaExpanded, MediaOutputs,

    // Phase 5 — Utilities. Not transient: a running timer or stopwatch stays on the island.
    TimerSetup, TimerCompact, TimerExpanded, TimerDone, StopwatchCompact, StopwatchExpanded,
    ClipHistory, Notes, SysMonitor, Launcher,
    Watching,           // what Bolt Watch is waiting for, each with a × to stop it
    ShelfCompact,       // files on the shelf: the resting pill when nothing else is going on

    // Phase 6 — Bolt Voice: the AI states (driven by the voice session, not by hover timers)
    AiWake, AiListening, AiUnderstanding, AiThinking, AiExecuting, AiSpeaking, AiConfirm, AiDone, AiFailed, AiCancelled,

    // Phase 1 — Bolt Sense (real system events)
    Charging, OnBattery, FullyCharged, LowBattery, BatterySaver,
    Volume, Brightness, NightLight,
    WifiConnected, EthernetConnected, Offline, Vpn, Airplane, WifiRadio, BluetoothRadio, Hotspot,
    BluetoothConnected, BluetoothDisconnected,
    UsbAdded, UsbRemoved,

    // Phase 4 — Bolt Notify (real Windows notifications; transient)
    Notification, NotifyHistory,

    // Phase 5 — file and calendar events (transient)
    FileSaved, Downloading, CalendarAlert, DropZone, Shelf,

    // a phone sees and controls this PC: who, with Stop
    PhoneControl,
}

/// <summary>
/// One island state. Line1–3 are display text; Value is a 0–1 level (battery, volume, brightness, signal);
/// Flag is a state-specific switch (muted, Night light on, VPN on…); Badge is an optional trailing figure (battery %).
/// </summary>
public sealed record IslandContent(IslandStateId Id, ShapeKind Kind, double ExpandedH, bool Split, bool IsPreview,
    string Line1 = "", string Line2 = "", string Line3 = "", double Value = 0, bool Flag = false, string Badge = "",
    int Variant = 0)
{
    /// <summary>Now-playing data for media states (and the second-activity bubble while media plays).</summary>
    public MediaInfo? Media { get; init; }

    /// <summary>A phone sees and controls this PC: a red dot, whatever the island shows.</summary>
    public bool Live { get; init; }

    /// <summary>Output devices for the media player's picker (MediaOutputs).</summary>
    public IReadOnlyList<AudioOutput>? Outputs { get; init; }

    public const int MaxOutputRows = 4;

    /// <summary>A running timer or stopwatch: its own states, or the second bubble beside media / a system pill.</summary>
    public UtilView? Util { get; init; }

    /// <summary>Bolt Watch is waiting for something: its mark in the bubble of a resting island, when nothing else needs the bubble.</summary>
    public WatchMark? Watch { get; init; }

    /// <summary>A list card (clipboard, notes): rows, Value = first row shown (scroll), Line1 title, Line2 action, Line3 empty text.</summary>
    public IReadOnlyList<ListRow>? Rows { get; init; }

    public static IslandContent ForList(IslandStateId id, string title, string action, string empty, IReadOnlyList<ListRow> rows, int offset) =>
        new(id, ShapeKind.Expanded, Math.Min(160, 58 + Math.Min(MaxOutputRows, Math.Max(1, rows.Count)) * 30), false, false, title, action, empty, Value: offset)
        { Rows = rows };

    /// <summary>System monitor reading (null until the first sample).</summary>
    public Sense.SysStats? Stats { get; init; }
    /// <summary>Pinned apps on the launcher card.</summary>
    public IReadOnlyList<LaunchItem>? Apps { get; init; }

    /// <summary>The file a FileSaved card is about (download or screenshot).</summary>
    public string FilePath { get; init; } = "";

    /// <summary>Downloaded file (variant 0) or new screenshot (variant 1): thumbnail, title, file name.</summary>
    public static IslandContent ForFile(IslandStateId id, string title, string name, string path, Artwork? thumb, int variant) =>
        new(id, ShapeKind.Expanded, 84, false, false, title, name, "", Variant: variant) { FilePath = path, Icon = thumb };

    public static IslandContent ForDropZone() =>
        new(IslandStateId.DropZone, ShapeKind.Expanded, 84, false, false, "Drop to keep it on the shelf", "Bolt keeps a link — nothing is copied or moved");

    public static IslandContent ForShelf(IReadOnlyList<LaunchItem> items, int total) =>
        new(IslandStateId.Shelf, ShapeKind.Expanded, 124, false, false, total > items.Count ? $"Shelf · {total}" : "Shelf", total > 0 ? "Clear" : "",
            "Drag files onto the island to keep them here.", total) { Apps = items };

    /// <summary>
    /// An AI state. Wake and Listening are compact pills (orb + live voice bars); the rest are cards with the orb
    /// (or a tick / cross), a title and a line of detail. Confirm is taller, with Allow and Cancel.
    /// </summary>
    public static IslandContent ForAi(IslandStateId id, string title = "", string detail = "") => id switch
    {
        IslandStateId.AiWake or IslandStateId.AiListening => new(id, ShapeKind.Compact, 0, false, false, title, detail),
        IslandStateId.AiConfirm => new(id, ShapeKind.Expanded, 124, false, false, title, detail),
        _ => new(id, ShapeKind.Expanded, 84, false, false, title, detail),
    };

    public static IslandContent ForMonitor(Sense.SysStats? s) =>
        new(IslandStateId.SysMonitor, ShapeKind.Expanded, 124, false, false) { Stats = s };

    public static IslandContent ForLauncher(IReadOnlyList<LaunchItem> apps) =>
        new(IslandStateId.Launcher, ShapeKind.Expanded, 124, false, false, "Apps", "Edit", "Pin up to 6 apps in Settings (Edit).") { Apps = apps };

    /// <summary>Timer setup: Value = minutes.</summary>
    public static IslandContent ForTimerSetup(int minutes) =>
        new(IslandStateId.TimerSetup, ShapeKind.Expanded, 124, false, false, Value: minutes);

    public static IslandContent ForUtil(UtilView v, bool expanded) => (v.Kind, expanded) switch
    {
        (UtilKind.Timer, false) => new(IslandStateId.TimerCompact, ShapeKind.Compact, 0, false, false) { Util = v },
        (UtilKind.Timer, true) => new(IslandStateId.TimerExpanded, ShapeKind.Expanded, 124, false, false) { Util = v },
        (_, false) => new(IslandStateId.StopwatchCompact, ShapeKind.Compact, 0, false, false) { Util = v },
        _ => new(IslandStateId.StopwatchExpanded, ShapeKind.Expanded, 124, false, false) { Util = v },
    };

    /// <summary>A finished timer, an alarm, or a reminder that waits for the user to come back.</summary>
    public static IslandContent ForRing(string title, string label) =>
        new(IslandStateId.TimerDone, ShapeKind.Expanded, 84, false, false, title, label);

    /// <summary>App icon for a notification (Notification).</summary>
    public Artwork? Icon { get; init; }

    /// <summary>Recent notifications, newest first (NotifyHistory).</summary>
    public IReadOnlyList<NotifyItem>? History { get; init; }

    /// <summary>A notification card: icon · app (and "+n" when grouped) / title / body.</summary>
    public static IslandContent ForNotification(NotifyItem n, int more) =>
        new(IslandStateId.Notification, ShapeKind.Expanded, 84, false, false, n.App, n.Title, n.Body,
            Flag: n.Hidden, Badge: more > 0 ? $"+{more}" : "") { Icon = n.Icon };

    /// <summary>The history list: header plus up to 4 rows (within the 160 pt limit).</summary>
    public static IslandContent ForHistory(IReadOnlyList<NotifyItem> items) =>
        new(IslandStateId.NotifyHistory, ShapeKind.Expanded, Math.Min(160, 58 + Math.Min(MaxOutputRows, Math.Max(1, items.Count)) * 30), false, false)
        { History = items };

    /// <summary>The output picker: header plus one row per device (up to 4, so it stays within the 160 pt limit).</summary>
    public static IslandContent ForOutputs(MediaInfo m, IReadOnlyList<AudioOutput> outputs) =>
        new(IslandStateId.MediaOutputs, ShapeKind.Expanded, Math.Min(160, 58 + Math.Min(MaxOutputRows, Math.Max(1, outputs.Count)) * 30), false, false)
        { Media = m, Outputs = outputs };

    public static IslandContent ForMedia(MediaInfo m, bool expanded) => expanded
        ? new(IslandStateId.MediaExpanded, ShapeKind.Expanded, 160, false, false) { Media = m }
        : new(IslandStateId.MediaCompact, ShapeKind.Compact, 0, false, false) { Media = m };

    public static IslandContent For(IslandStateId id, DateTime now) => id switch
    {
        IslandStateId.Clock => new(id, ShapeKind.Expanded, 84, false, false,
            now.ToString("t"), now.ToString("dddd"), now.ToString("d MMMM")),
        IslandStateId.PreviewCompact => new(id, ShapeKind.Compact, 0, false, true),
        IslandStateId.PreviewSplit => new(id, ShapeKind.Compact, 0, true, true),
        IslandStateId.PreviewExpanded84 => new(id, ShapeKind.Expanded, 84, false, true, "Expanded · 408 × 84", "Mock layout for size testing"),
        IslandStateId.PreviewExpanded124 => new(id, ShapeKind.Expanded, 124, false, true, "Expanded · 408 × 124", "Mock layout for size testing"),
        IslandStateId.PreviewExpanded160 => new(id, ShapeKind.Expanded, 160, false, true, "Expanded · 408 × 160", "Mock layout for size testing"),
        _ => new(IslandStateId.Idle, ShapeKind.Idle, 0, false, false),
    };

    public static IslandContent Card(IslandStateId id, string title, string subtitle = "", double value = 0, bool flag = false, string badge = "", int variant = 0)
        => new(id, ShapeKind.Expanded, 84, false, false, title, subtitle, "", value, flag, badge, variant);

    public static IslandContent Compact(IslandStateId id, string trailing, double value = 0, bool flag = false)
        => new(id, ShapeKind.Compact, 0, false, false, trailing, "", "", value, flag);
}

/// <summary>Album art scaled to a small square, premultiplied BGRA, plus colours taken from it.</summary>
public sealed record Artwork(int Version, int Size, byte[] Bgra, uint[] Palette)
{
    /// <summary>Content hash, so a re-sent identical thumbnail isn't treated as new artwork.</summary>
    public ulong Hash { get; init; }
}

/// <summary>
/// One Windows media session as the island shows it. Position is sampled at PositionTs (Stopwatch ticks) and
/// advances at Rate while Playing, so progress can be drawn live without asking the app again.
/// </summary>
public sealed record MediaInfo(
    string SessionId, string App, string Title, string Artist, bool Playing,
    TimeSpan Position, TimeSpan Duration, long PositionTs, double Rate,
    bool CanPrev, bool CanNext, bool CanPlayPause, bool CanSeek,
    Artwork? Art, int SessionCount, string Output)
{
    /// <summary>A second player that is also playing (shown in the second-activity bubble, like Apple's split island).</summary>
    public MediaInfo? Other { get; init; }

    public TimeSpan PositionNow()
    {
        if (!Playing || Duration <= TimeSpan.Zero) return Position;
        double s = (System.Diagnostics.Stopwatch.GetTimestamp() - PositionTs) / (double)System.Diagnostics.Stopwatch.Frequency;
        var p = Position + TimeSpan.FromSeconds(s * (Rate <= 0 ? 1 : Rate));
        return p > Duration ? Duration : p;
    }
}

/// <summary>An audio output device (active render endpoint).</summary>
public sealed record AudioOutput(string Id, string Name, bool IsDefault);

/// <summary>
/// One notification as Bolt shows it. Body is already replaced with "Preview hidden" when Hidden (sensitive content
/// or the user's setting); the original text is not kept. History lives in memory only and is gone when Bolt closes.
/// </summary>
public sealed record NotifyItem(uint Id, DateTime Time, string AppId, string App, string Title, string Body, bool Hidden, Artwork? Icon);

/// <summary>One row of a list card. Detail sits on the right; Accent shows it green (e.g. "Copied").</summary>
public sealed record ListRow(string Text, string Detail, bool Dim = false, bool Accent = false);

/// <summary>When = the kind of watch made last (picks the icon), Count = how many there are.</summary>
public sealed record WatchMark(string When, int Count);

public sealed record LaunchItem(string Name, Artwork? Icon);
