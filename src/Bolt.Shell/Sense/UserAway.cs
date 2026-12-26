using System.Runtime.InteropServices;

namespace Bolt.Shell.Sense;

/// <summary>Whether somebody is at the PC: how long the mouse and the keyboard have been still, and the moment that ends.</summary>
public sealed class UserAway
{
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput i);

    public static TimeSpan Idle()
    {
        var i = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.Time)) : TimeSpan.Zero;
    }

    /// <summary>Still for this long means the user has left; a short look at the phone doesn't.</summary>
    static readonly TimeSpan Left = TimeSpan.FromMinutes(5);
    static readonly TimeSpan Here = TimeSpan.FromSeconds(6);

    DateTime _last;
    public bool Away { get; private set; }

    /// <summary>Asked every few seconds; true once, when the user is back at an unlocked PC after having left it, locked it or put it to sleep.</summary>
    public bool Returned(DateTime now, TimeSpan idle, bool locked)
    {
        if (locked || idle >= Left || _last != default && now - _last >= Left) Away = true;       // the last one: nobody asked for minutes, so the PC slept
        _last = now;
        if (!Away || locked || idle > Here) return false;
        Away = false;
        return true;
    }
}
