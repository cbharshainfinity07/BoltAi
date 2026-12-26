using System.IO;
using System.Text.Json;
using Serilog;

namespace Bolt.Shell.Core;

public sealed record NoteItem(Guid Id, DateTime Time, string Text);

/// <summary>Quick notes, saved to %LOCALAPPDATA%\Bolt\notes.json on this PC only (newest first).</summary>
public sealed class NotesStore
{
    public const int Max = 100;
    static string FilePath => Path.Combine(SettingsStore.DataDir, "notes.json");
    readonly List<NoteItem> _notes = new();
    public IReadOnlyList<NoteItem> Items => _notes;
    public event Action? Changed;
    /// <summary>The one the island uses, for lists by voice (Tools/EverydayTools.cs).</summary>
    public static NotesStore? Latest { get; private set; }

    public NotesStore()
    {
        Latest = this;
        try
        {
            if (File.Exists(FilePath))
                _notes.AddRange(JsonSerializer.Deserialize<List<NoteItem>>(File.ReadAllText(FilePath)) ?? []);
        }
        catch (Exception ex) { Log.Warning(ex, "Notes: couldn't read {Path}", FilePath); }
    }

    /// <summary>New note (id null) or an edit. Empty text deletes.</summary>
    public void Save(Guid? id, string text)
    {
        text = text.Trim();
        if (text.Length == 0) { if (id is { } g) Delete(g); return; }
        if (id is { } gid) _notes.RemoveAll(n => n.Id == gid);
        _notes.Insert(0, new NoteItem(id ?? Guid.NewGuid(), DateTime.Now, text));
        if (_notes.Count > Max) _notes.RemoveRange(Max, _notes.Count - Max);
        Write();
    }

    public void Delete(Guid id)
    {
        if (_notes.RemoveAll(n => n.Id == id) > 0) Write();
    }

    void Write()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_notes, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
            Log.Information("Notes: {N} saved", _notes.Count);
        }
        catch (Exception ex) { Log.Warning(ex, "Notes: couldn't save"); }
        Changed?.Invoke();
    }
}
