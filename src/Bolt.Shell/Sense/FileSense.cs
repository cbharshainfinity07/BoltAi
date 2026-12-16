using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>Windows' own folder locations (they can be moved, so never assume %USERPROFILE%\Downloads).</summary>
public static class KnownFolders
{
    static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");
    static readonly Guid Screenshots = new("b7bede81-df94-4682-a7d8-57a52620b86f");

    public static string? DownloadsPath => Get(Downloads);
    public static string? ScreenshotsPath => Get(Screenshots);

    static string? Get(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }
    [DllImport("shell32")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}

/// <summary>
/// Finished downloads (and the size of one in progress) from the Downloads folder. Event-driven: a FileSystemWatcher,
/// no scanning. Browsers download into a temporary file (.crdownload, .part, .tmp…) and rename it when done, so a
/// rename away from a temporary name means "finished"; a file that appears directly is shown once it stops changing.
/// Windows reports a growing file's size lazily, so while a temporary download exists its size is read once a second
/// (only then: the timer stops when no download is in progress).
/// </summary>
public sealed class DownloadSense : ISenseSource
{
    static readonly string[] TempExt = [".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload"];
    public string Name => "Downloads";
    /// <summary>A finished download (full path), for Bolt Watch.</summary>
    public static event Action<string>? Finished;
    FileSystemWatcher? _w;
    Action<SenseEvent>? _raise;
    readonly ConcurrentDictionary<string, DateTime> _shown = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _active = new(StringComparer.OrdinalIgnoreCase);
    Timer? _tick;

    static bool IsTemp(string path) => TempExt.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase))
        || Path.GetFileName(path).StartsWith("~$") || Path.GetFileName(path).StartsWith(".");

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        var dir = KnownFolders.DownloadsPath;
        if (dir is null || !Directory.Exists(dir)) { Log.Warning("Downloads: folder not found"); return; }
        _w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size, InternalBufferSize = 32768 };
        _tick = new Timer(_ => Progress(), null, Timeout.Infinite, Timeout.Infinite);
        _w.Renamed += (_, e) =>
        {
            _active.TryRemove(e.OldFullPath, out byte _);
            if (IsTemp(e.FullPath)) Track(e.FullPath);
            else if (IsTemp(e.OldFullPath)) _ = FinishedAsync(e.FullPath, 0);
        };
        _w.Created += (_, e) => { if (IsTemp(e.FullPath)) Track(e.FullPath); else _ = FinishedAsync(e.FullPath, 1500); };
        _w.Changed += (_, e) => { if (IsTemp(e.FullPath)) Track(e.FullPath); };
        _w.Deleted += (_, e) => _active.TryRemove(e.FullPath, out byte _);
        _w.EnableRaisingEvents = true;
        Log.Information("Downloads: watching {Dir} (event-driven)", dir);
    }

    void Track(string path)
    {
        if (_active.TryAdd(path, 0)) _tick?.Change(TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(1));
    }

    /// <summary>Downloads in progress: a compact pill with how much has arrived (browsers don't tell Windows the total).</summary>
    void Progress()
    {
        long total = 0; int n = 0;
        foreach (var p in _active.Keys)
        {
            try { if (!File.Exists(p)) { _active.TryRemove(p, out _); continue; } total += new FileInfo(p).Length; n++; }
            catch { }
        }
        if (n == 0) { _tick?.Change(Timeout.Infinite, Timeout.Infinite); return; }   // nothing downloading: stop
        if (total < 64 * 1024) return;
        var c = IslandContent.Compact(IslandStateId.Downloading, SizeText(total), flag: true);
        _raise?.Invoke(new SenseEvent(Name, c, TimeSpan.FromSeconds(2.5), SenseClock.Now, "Downloading"));
    }

    async Task FinishedAsync(string path, int settleMs)
    {
        try
        {
            if (settleMs > 0)
            {
                // a file written in place: wait until it stops growing and can be opened
                long last = -1;
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(settleMs);
                    if (!File.Exists(path)) return;
                    long len = new FileInfo(path).Length;
                    if (len > 0 && len == last && CanRead(path)) break;
                    last = len;
                    settleMs = 1000;
                }
            }
            if (!File.Exists(path) || new FileInfo(path).Length == 0) return;
            if (_shown.TryGetValue(path, out var t) && (DateTime.UtcNow - t).TotalSeconds < 15) return;
            _shown[path] = DateTime.UtcNow;
            var art = AppCatalog.ShellImage(path, 96, iconOnly: false);
            var c = IslandContent.ForFile(IslandStateId.FileSaved, "Downloaded", Path.GetFileName(path), path, art, variant: 0);
            Log.Information("Downloads: finished ({Ext}, {Size})", Path.GetExtension(path), SizeText(new FileInfo(path).Length));
            try { Finished?.Invoke(path); } catch (Exception ex) { Log.Warning(ex, "A download watcher failed"); }
            _raise?.Invoke(new SenseEvent(Name, c, TimeSpan.FromSeconds(6), SenseClock.Now, "Download finished"));
        }
        catch (Exception ex) { Log.Debug(ex, "Downloads: couldn't read the new file"); }
    }

    internal static bool CanRead(string path)
    {
        try { using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return true; }
        catch { return false; }
    }

    public static string SizeText(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        _ => $"{Math.Max(1, b / 1024)} KB",
    };

    public void Dispose() { _w?.Dispose(); _w = null; _tick?.Dispose(); _tick = null; _active.Clear(); }
}

/// <summary>
/// New screenshots in Pictures\Screenshots (Win+PrtScn, and Snipping Tool when it saves automatically). Event-driven.
/// </summary>
public sealed class ScreenshotSense : ISenseSource
{
    public string Name => "Screenshots";
    FileSystemWatcher? _w;
    Action<SenseEvent>? _raise;

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        var dir = KnownFolders.ScreenshotsPath;
        if (dir is null) { Log.Warning("Screenshots: folder not known"); return; }
        Directory.CreateDirectory(dir);
        _w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName };
        _w.Created += (_, e) => { if (e.FullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || e.FullPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) _ = ShowAsync(e.FullPath); };
        _w.EnableRaisingEvents = true;
        Log.Information("Screenshots: watching {Dir} (event-driven)", dir);
    }

    async Task ShowAsync(string path)
    {
        for (int i = 0; i < 10 && !DownloadSense.CanRead(path); i++) await Task.Delay(100);   // still being written
        await Task.Delay(150);
        var art = AppCatalog.ShellImage(path, 128, iconOnly: false);
        var c = IslandContent.ForFile(IslandStateId.FileSaved, "Screenshot saved", Path.GetFileName(path), path, art, variant: 1);
        Log.Information("Screenshots: new screenshot");
        _raise?.Invoke(new SenseEvent(Name, c, TimeSpan.FromSeconds(6), SenseClock.Now, "Screenshot"));
    }

    public void Dispose() { _w?.Dispose(); _w = null; }
}
