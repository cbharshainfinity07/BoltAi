using System.Runtime.InteropServices;

namespace Bolt.Shell.Sense;

/// <summary>
/// Whether the PC is locked (the sign-in screen). Bolt still hears "Hey Bolt" then, and whoever says it may be anybody, so it only does
/// what a stranger may do too: timers, music, volume, the time, sums (VoiceCommands.OkWhenLocked). Asked from Windows when needed.
/// </summary>
public static class LockedPc
{
    public static bool Now
    {
        get
        {
            if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 25 /* WTSSessionInfoEx */, out var p, out int size)) return false;
            try { return size >= 20 && Marshal.ReadInt32(p, 0) == 1 && Marshal.ReadInt32(p, 16) == 0; }   // SessionFlags: 0 locked, 1 unlocked, -1 unknown
            finally { WTSFreeMemory(p); }
        }
    }

    [DllImport("wtsapi32", CharSet = CharSet.Unicode, EntryPoint = "WTSQuerySessionInformationW")]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int what, out IntPtr buffer, out int size);
    [DllImport("wtsapi32")] static extern void WTSFreeMemory(IntPtr p);
}
