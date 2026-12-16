using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>An app from the Start menu's "All apps" (desktop and Store apps alike). Id = its shell:AppsFolder name.</summary>
public sealed record AppEntry(string Name, string Id);

/// <summary>Lists Start menu apps, gets their icons from Windows, and launches them the way the Start menu does.</summary>
public static class AppCatalog
{
    /// <summary>All apps (slow-ish: call once when Settings opens, not per frame).</summary>
    public static List<AppEntry> All()
    {
        var list = new List<AppEntry>();
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            if (t is null) return list;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name, id = item.Path;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(id)) list.Add(new AppEntry(name, id));
            }
            Marshal.ReleaseComObject(shell);
        }
        catch (Exception ex) { Log.Warning(ex, "Apps: couldn't list the Start menu apps"); }
        return list.DistinctBy(a => a.Id).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool Launch(AppEntry app)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Id}") { UseShellExecute = true });
            Log.Information("Apps: launched {Name}", app.Name);
            return true;
        }
        catch (Exception ex) { Log.Warning(ex, "Apps: couldn't launch {Name}", app.Name); return false; }
    }

    static int _version = 2_000_000;

    /// <summary>The app's icon as Windows draws it (premultiplied BGRA, square), or null.</summary>
    public static Artwork? Icon(AppEntry app, int size = 64) => ShellImage($"shell:AppsFolder\\{app.Id}", size, iconOnly: true);

    /// <summary>
    /// What Explorer shows for a file or shell item: its thumbnail (photos, screenshots) or its icon, centre-cropped
    /// to a square. Works on any thread.
    /// </summary>
    public static Artwork? ShellImage(string parsingName, int size, bool iconOnly)
    {
        IntPtr hbm = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var factory);
            int hr = factory.GetImage(new SIZE { cx = size, cy = size }, (iconOnly ? SIIGBF_ICONONLY : 0) | SIIGBF_BIGGERSIZEOK, out hbm);
            Marshal.ReleaseComObject(factory);
            if (hr < 0 || hbm == IntPtr.Zero) return null;
            return FromHBitmap(hbm);
        }
        catch (Exception ex) { Log.Debug(ex, "No shell image for {Item}", Path.GetFileName(parsingName)); return null; }
        finally { if (hbm != IntPtr.Zero) DeleteObject(hbm); }
    }

    static Artwork? FromHBitmap(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0) return null;
        int w = bm.bmWidth, h = bm.bmHeight, n = Math.Min(w, h);
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var px = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        // centre-crop to a square; premultiply if Windows handed back straight alpha (a colour above its alpha gives it away)
        var sq = new byte[n * n * 4];
        bool straight = false;
        int ox = (w - n) / 2, oy = (h - n) / 2;
        for (int y = 0; y < n; y++)
            Buffer.BlockCopy(px, ((y + oy) * w + ox) * 4, sq, y * n * 4, n * 4);
        // photo thumbnails can come back with no alpha at all: treat them as opaque
        bool anyAlpha = false;
        for (int i = 3; i < sq.Length; i += 4) if (sq[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) { for (int i = 3; i < sq.Length; i += 4) sq[i] = 255; return new Artwork(Interlocked.Increment(ref _version), n, sq, []); }
        for (int i = 0; i < sq.Length; i += 4)
            if (sq[i] > sq[i + 3] || sq[i + 1] > sq[i + 3] || sq[i + 2] > sq[i + 3]) { straight = true; break; }
        if (straight)
            for (int i = 0; i < sq.Length; i += 4)
            {
                int a = sq[i + 3];
                sq[i] = (byte)(sq[i] * a / 255); sq[i + 1] = (byte)(sq[i + 1] * a / 255); sq[i + 2] = (byte)(sq[i + 2] * a / 255);
            }
        return new Artwork(Interlocked.Increment(ref _version), n, sq, []);
    }

    const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItemImageFactory ppv);
    [DllImport("gdi32")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32")] static extern int GetDIBits(IntPtr dc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
