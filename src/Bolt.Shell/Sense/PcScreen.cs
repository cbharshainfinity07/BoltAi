using System.Runtime.InteropServices;
using Bolt.Shell.Remote;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Sense;

/// <summary>The main screen, the mouse and the keyboard, for a phone that controls this PC (Remote/PhoneScreen.cs). Plain Windows drawing, so it works on every PC.</summary>
public sealed class PcScreen : IPcScreen
{
    IntPtr _dc, _bitmap, _old, _bits;
    int _w, _h;
    Picture? _last;

    static (int W, int H) Size => (Math.Max(1, GetSystemMetrics(0)), Math.Max(1, GetSystemMetrics(1)));

    public Picture? Look(int width)
    {
        if (LockedPc.Now) return null;
        if (BlackScreen.Hiding && _last is { } kept) return kept;
        SetThreadExecutionState(3);      // the screen stays on while somebody looks at it from afar
        var (sw, sh) = Size;
        int w = Math.Min(width, sw), h = Math.Max(1, (int)Math.Round((double)sh * w / sw));
        if (w != _w || h != _h) Make(w, h);
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        try
        {
            SetStretchBltMode(_dc, 4);      // HALFTONE: small letters stay readable
            if (!StretchBlt(_dc, 0, 0, w, h, screen, 0, 0, sw, sh, 0x00CC0020)) return null;
            GdiFlush();
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
        if (BlackScreen.Hiding && _last is { } before) return before;      // it began while this one was taken
        var px = new byte[w * h * 4];
        Marshal.Copy(_bits, px, 0, px.Length);
        return _last = new(w, h, px);
    }

    void Make(int w, int h)
    {
        Free();
        _dc = CreateCompatibleDC(IntPtr.Zero);
        var info = new BITMAPINFO { size = 40, width = w, height = -h, planes = 1, bits = 32 };
        _bitmap = CreateDIBSection(_dc, ref info, 0, out _bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero) { Free(); throw new InvalidOperationException("No memory for the picture"); }
        _old = SelectObject(_dc, _bitmap);
        (_w, _h) = (w, h);
    }

    void Free()
    {
        if (_old != IntPtr.Zero) SelectObject(_dc, _old);
        if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
        if (_dc != IntPtr.Zero) DeleteDC(_dc);
        _old = _bitmap = _dc = IntPtr.Zero; _w = _h = 0;
    }

    public (double X, double Y) Cursor()
    {
        var (w, h) = Size;
        return GetCursorPos(out var p) ? (Math.Clamp((double)p.X / w, 0, 1), Math.Clamp((double)p.Y / h, 0, 1)) : (0.5, 0.5);
    }

    public void Move(double x, double y) => Keyboard.Mouse(0x8001, (int)Math.Round(x * 65535), (int)Math.Round(y * 65535));      // MOVE | ABSOLUTE

    public void Button(bool right, bool down)
    {
        if (GetSystemMetrics(23) != 0) right = !right;      // the buttons are swapped in Windows: a click stays a click
        Keyboard.Mouse(right ? down ? 0x08u : 0x10u : down ? 0x02u : 0x04u);
    }

    public void Wheel(double notches) => Keyboard.Mouse(0x0800, data: (int)Math.Round(notches * 120));

    static readonly Dictionary<string, ushort> Keys = new()
    {
        ["ctrl"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["enter"] = 0x0D, ["backspace"] = 0x08, ["tab"] = 0x09, ["esc"] = 0x1B, ["delete"] = 0x2E,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
    };

    public void Key(string keys)
    {
        if (BlackScreen.Shows(keys)) return;
        var list = new List<ushort>();
        foreach (var k in keys.Split('+'))
            if (Keys.TryGetValue(k, out var vk)) list.Add(vk);
            else if (k.Length == 1 && char.ToUpperInvariant(k[0]) is >= 'A' and <= 'Z' or >= '0' and <= '9') list.Add(char.ToUpperInvariant(k[0]));
            else return;
        Keyboard.Press([.. list]);
    }

    public void Type(string text) => Keyboard.Type(string.Concat(text.Where(c => !char.IsControl(c))));

    public void Dispose() => Free();

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFO { public int size, width, height; public short planes, bits; public int compression, image, xppm, yppm, used, important, colours; }
    [DllImport("user32")] static extern int GetSystemMetrics(int i);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint use, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32")] static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, uint how);
    [DllImport("gdi32")] static extern bool GdiFlush();
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint flags);
}
