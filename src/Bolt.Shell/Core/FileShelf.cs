using System.IO;

namespace Bolt.Shell.Core;

/// <summary>
/// Files dropped on the island, kept as references (nothing is copied or moved) in memory until cleared or Bolt
/// closes. Newest first; a file dropped again moves to the front.
/// </summary>
public sealed class FileShelf
{
    public const int Max = 12;
    readonly List<string> _paths = new();
    readonly Dictionary<string, Artwork?> _icons = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> Items => _paths;
    public event Action? Changed;

    public int Add(IEnumerable<string> paths)
    {
        int n = 0;
        foreach (var p in paths.Reverse())
        {
            if (!File.Exists(p) && !Directory.Exists(p)) continue;
            _paths.RemoveAll(x => x.Equals(p, StringComparison.OrdinalIgnoreCase));
            _paths.Insert(0, p); n++;
        }
        if (_paths.Count > Max) _paths.RemoveRange(Max, _paths.Count - Max);
        Changed?.Invoke();
        return n;
    }

    /// <summary>Files that were deleted or moved since they were dropped leave the shelf.</summary>
    public void Prune() { if (_paths.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p)) > 0) Changed?.Invoke(); }

    public void Clear() { _paths.Clear(); _icons.Clear(); Changed?.Invoke(); }

    public Artwork? Icon(string path)
    {
        if (!_icons.TryGetValue(path, out var a)) _icons[path] = a = Sense.AppCatalog.ShellImage(path, 96, iconOnly: false);
        return a;
    }
}
