using System.IO;

namespace Bolt.Shell.Core;

/// <summary>Files the user would miss: a PC that loses power while Bolt saves keeps the old file or has the new one, never half of one.</summary>
public static class SafeFile
{
    public static void Write(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(bytes);
            f.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>A file Bolt can't read is put aside, as the next change writes a new one in its place.</summary>
    public static void PutAside(string path)
    {
        try { File.Copy(path, path + ".unreadable", overwrite: true); } catch { /* nothing to put aside, or no room for it */ }
    }

    /// <summary>The file with everything that was put aside: what is forgotten is gone.</summary>
    public static void Delete(string path)
    {
        foreach (var f in new[] { path, path + ".tmp", path + ".unreadable" })
            if (File.Exists(f)) File.Delete(f);
    }
}
