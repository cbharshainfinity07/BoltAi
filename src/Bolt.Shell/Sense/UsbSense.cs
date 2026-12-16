using System.IO;
using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Drives arriving / being removed, from the WM_DEVICECHANGE broadcast that the island window receives
/// (DBT_DEVICEARRIVAL / DBT_DEVICEREMOVECOMPLETE with a volume header). No polling.
/// </summary>
public sealed class UsbSense : ISenseSource
{
    public string Name => "USB";
    const int DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_VOLUME = 2;

    Action<SenseEvent>? _raise;
    readonly Dictionary<char, string> _labels = new();

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        foreach (var d in DriveInfo.GetDrives()) if (d.IsReady) _labels[d.Name[0]] = Describe(d).title;
    }

    /// <summary>Called by the island window for WM_DEVICECHANGE (on the UI thread, while lParam is valid).</summary>
    public void OnDeviceChange(IntPtr wParam, IntPtr lParam)
    {
        long ts = SenseClock.Now;
        int evt = (int)wParam;
        if ((evt != DBT_DEVICEARRIVAL && evt != DBT_DEVICEREMOVECOMPLETE) || lParam == IntPtr.Zero) return;
        if (Marshal.ReadInt32(lParam, 4) != DBT_DEVTYP_VOLUME) return;
        uint mask = (uint)Marshal.ReadInt32(lParam, 12);
        for (int i = 0; i < 26; i++)
        {
            if ((mask & (1u << i)) == 0) continue;
            char letter = (char)('A' + i);
            if (evt == DBT_DEVICEARRIVAL) Arrived(letter, ts); else Removed(letter, ts);
        }
    }

    void Arrived(char letter, long ts)
    {
        try
        {
            var d = new DriveInfo(letter + ":\\");
            if (!d.IsReady) return;
            var (title, sub) = Describe(d);
            _labels[letter] = title;
            _raise?.Invoke(new SenseEvent(Name, IslandContent.Card(IslandStateId.UsbAdded, title, sub), TimeSpan.FromSeconds(3), ts, $"{title} connected"));
        }
        catch (Exception ex) { Log.Warning(ex, "Drive {Letter} arrival", letter); }
    }

    void Removed(char letter, long ts)
    {
        string title = _labels.TryGetValue(letter, out var t) ? t : $"Drive ({letter}:)";
        _labels.Remove(letter);
        _raise?.Invoke(new SenseEvent(Name, IslandContent.Card(IslandStateId.UsbRemoved, title, "Removed"), TimeSpan.FromSeconds(2.4), ts, $"{title} removed"));
    }

    static (string title, string sub) Describe(DriveInfo d)
    {
        string kind = d.DriveType == DriveType.Removable ? "USB drive" : d.DriveType == DriveType.CDRom ? "Disc" : "Drive";
        string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? kind : d.VolumeLabel;
        string title = $"{label} ({d.Name[0]}:)";
        string sub = d.TotalSize > 0 ? $"{Size(d.TotalSize)} · {Size(d.AvailableFreeSpace)} free" : "Ready";
        return (title, sub);
    }

    static string Size(long bytes) => bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.#} TB" : $"{bytes / (double)(1L << 30):0.#} GB";

    public void Dispose() => _raise = null;
}
