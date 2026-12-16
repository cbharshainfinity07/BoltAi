using System.Diagnostics;
using System.IO;
using Bolt.Shell.Core;
using Bolt.Shell.Native;
using Serilog;

namespace Bolt.Shell.Island;

/// <summary>Phase 5: the file shelf (drop files on the island), and the download / screenshot cards.</summary>
public sealed partial class IslandWindow
{
    public FileShelf Shelf { get; } = new();
    DropTarget? _drop;
    string? _dragPath;          // file under the pointer when the button went down (shelf item or file card)
    int _dragX, _dragY;         // where it went down, device pixels
    static readonly System.Windows.Controls.Border DragSource = new();

    /// <summary>Registers the island as a drop target only while the shelf is on (off = nothing registered).</summary>
    void EnableShelf(bool on)
    {
        if (on && _drop is null)
        {
            DropTarget.OleInitialize(IntPtr.Zero);   // already done by WPF on this thread; harmless if so
            _drop = new DropTarget(OnDragEnter, OnDragLeave, OnDrop);
            int hr = DropTarget.RegisterDragDrop(_hwnd, _drop);
            Log.Information(hr == 0 ? "Shelf: drop target on" : "Shelf: couldn't register the drop target ({Hr:X})", hr);
            if (hr != 0) _drop = null;
        }
        else if (!on && _drop is not null)
        {
            DropTarget.RevokeDragDrop(_hwnd);
            _drop = null;
            Shelf.Clear();
            Log.Information("Shelf: off, cleared");
        }
    }

    bool OnDragEnter()
    {
        ShowContent(IslandContent.ForDropZone());
        return true;
    }

    void OnDragLeave()
    {
        if (_content.Id == IslandStateId.DropZone) ShowRest();
    }

    void OnDrop(string[] files)
    {
        int n = Shelf.Add(files);
        Log.Information("Shelf: {N} item(s) dropped, {Total} on the shelf", n, Shelf.Items.Count);
        ShowShelf();
    }

    public void ShowShelf()
    {
        if (!_settings.Current.UtilShelf) return;
        Shelf.Prune();
        ShowContent(ShelfCard());
    }

    IslandContent ShelfCard()
    {
        var items = Shelf.Items.Take(6).Select(p => new LaunchItem(Path.GetFileName(p.TrimEnd('\\')), Shelf.Icon(p))).ToList();
        return IslandContent.ForShelf(items, Shelf.Items.Count);
    }

    /// <summary>The resting pill when only the shelf has something.</summary>
    IslandContent? ShelfRest() => _settings.Current.UtilShelf && Shelf.Items.Count > 0
        ? IslandContent.Compact(IslandStateId.ShelfCompact, Shelf.Items.Count.ToString(), flag: true)
        : null;

    /// <summary>The file under the pointer on the shelf or a file card (for dragging it out), or null.</summary>
    string? FileAt(float x, float y)
    {
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        if (_content.Id == IslandStateId.Shelf)
        {
            int n = Math.Min(6, Shelf.Items.Count);
            var slots = UtilRects.AppSlots(bx, by, bw, bh, n);
            for (int i = 0; i < n; i++) if (Hit(slots[i], x, y, 3)) return Shelf.Items[i];
            return null;
        }
        if (_content.Id == IslandStateId.FileSaved && !Hit(UtilRects.FileCard(bx, by, bw, bh).Chip, x, y, 4)) return _content.FilePath;
        return null;
    }

    /// <summary>Button down then moved: drag the file out to Explorer, a chat, an upload box… (as a copy).</summary>
    void MaybeStartDrag(int px, int py)
    {
        if (_dragPath is null) return;
        if (Math.Abs(px - _dragX) < 6 && Math.Abs(py - _dragY) < 6) return;
        var path = _dragPath; _dragPath = null; _clickArmed = false; _pressed = false;
        if (!File.Exists(path) && !Directory.Exists(path)) { Shelf.Prune(); return; }
        _activityTimer.Stop();   // don't let the card vanish mid-drag
        var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { path });
        var result = System.Windows.DragDrop.DoDragDrop(DragSource, data, System.Windows.DragDropEffects.Copy);
        Log.Information("Shelf: dragged out ({Result})", result);
        if (!_hover) ShowRest();
    }

    void ClickShelf(float x, float y)
    {
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var head = OutputRects.For(bx, by, bw, bh, 0);
        if (Hit(head.More, x, y, 6) && Shelf.Items.Count > 0) { Shelf.Clear(); Log.Information("Shelf: cleared"); ShowRest(); return; }
        if (FileAt(x, y) is { } p) { Open(p); ShowRest(); return; }
        ShowRest();
    }

    void ClickFile(float x, float y)
    {
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var path = _content.FilePath;
        if (Hit(UtilRects.FileCard(bx, by, bw, bh).Chip, x, y, 4)) ShowInFolder(path);
        else Open(path);
        ShowRest();
    }

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warning(ex, "Couldn't open a file"); }
    }

    static void ShowInFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warning(ex, "Couldn't show the file in Explorer"); }
    }

    static void OpenDownloads()
    {
        if (Sense.KnownFolders.DownloadsPath is { } d) Open(d);
    }
}
