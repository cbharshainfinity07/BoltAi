using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Bolt.Shell.Sense;

/// <summary>One reading. Cpu is 0..1 across all cores; Down/Up are bytes per second over all active adapters.</summary>
public sealed record SysStats(double Cpu, double MemUsedGb, double MemTotalGb, double DownBps, double UpBps,
    string Drive, double DiskFreeGb, double DiskTotalGb);

/// <summary>
/// CPU, memory, network and system-drive readings. Usage can only be measured by comparing two samples, so this is
/// sampled — but only while the monitor card is open (the window drives it once a second); closed, it does nothing.
/// </summary>
public sealed class SystemMonitor
{
    long _idle, _kernel, _user, _rx, _tx, _ts;
    bool _primed;

    /// <summary>Takes the baseline so the first reading covers only the time since the card opened.</summary>
    public void Prime()
    {
        GetSystemTimes(out _idle, out _kernel, out _user);
        (_rx, _tx) = NetBytes();
        _ts = System.Diagnostics.Stopwatch.GetTimestamp();
        _primed = true;
    }

    public SysStats Sample()
    {
        if (!_primed) Prime();
        GetSystemTimes(out long idle, out long kernel, out long user);
        long dIdle = idle - _idle, dTotal = (kernel - _kernel) + (user - _user);   // kernel time includes idle
        double cpu = dTotal > 0 ? Math.Clamp(1 - (double)dIdle / dTotal, 0, 1) : 0;
        _idle = idle; _kernel = kernel; _user = user;

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double secs = Math.Max(0.05, (now - _ts) / (double)System.Diagnostics.Stopwatch.Frequency);
        var (rx, tx) = NetBytes();
        double down = Math.Max(0, rx - _rx) / secs, up = Math.Max(0, tx - _tx) / secs;
        _rx = rx; _tx = tx; _ts = now;

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        const double GB = 1024.0 * 1024 * 1024;

        string root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        double free = 0, total = 0;
        try { var d = new DriveInfo(root); free = d.AvailableFreeSpace / GB; total = d.TotalSize / GB; } catch { }

        return new SysStats(cpu, (mem.ullTotalPhys - mem.ullAvailPhys) / GB, mem.ullTotalPhys / GB, down, up,
            root.TrimEnd('\\'), free, total);
    }

    static (long Rx, long Tx) NetBytes()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = n.GetIPStatistics();
                rx += s.BytesReceived; tx += s.BytesSent;
            }
        }
        catch { }
        return (rx, tx);
    }

    public static string Rate(double bps) => bps switch
    {
        >= 1024 * 1024 => $"{bps / 1024 / 1024:0.0} MB/s",
        >= 1024 => $"{bps / 1024:0} KB/s",
        _ => $"{bps:0} B/s",
    };

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
