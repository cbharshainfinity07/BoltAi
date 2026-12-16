using System.IO;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace Bolt.Shell.Core;

/// <summary>
/// Secrets the user pastes in (their own Groq key): encrypted with Windows DPAPI for this Windows user, in
/// %LOCALAPPDATA%\Bolt\&lt;name&gt;.secret. Never in settings.json, never logged, never shipped with Bolt.
/// </summary>
public static class Secrets
{
    static readonly byte[] Salt = "Bolt.Secrets.v1"u8.ToArray();

    static string FileFor(string name) => Path.Combine(SettingsStore.DataDir, name + ".secret");

    public static bool Has(string name) => File.Exists(FileFor(name));

    public static string? Load(string name)
    {
        try
        {
            if (!File.Exists(FileFor(name))) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FileFor(name)), Salt, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            Log.Warning("Secrets: {Name} can't be read ({Err}) — paste it again in Settings", name, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Saves the value, or removes it when empty.</summary>
    public static void Save(string name, string? value)
    {
        var f = FileFor(name);
        if (string.IsNullOrWhiteSpace(value)) { if (File.Exists(f)) File.Delete(f); Log.Information("Secrets: {Name} removed", name); return; }
        File.WriteAllBytes(f, ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), Salt, DataProtectionScope.CurrentUser));
        Log.Information("Secrets: {Name} saved (encrypted for this Windows user)", name);
    }
}
