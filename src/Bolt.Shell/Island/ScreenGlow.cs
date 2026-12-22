using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Bolt.Shell.Island;

/// <summary>
/// A thin glass edge with white light running along it, split into orange and blue as in a prism, around the app window Bolt is looking at or working in
/// (pictures for the AI, clicks, typing, button presses), so it's clear when Bolt has the controls. Click-through,
/// never takes the focus, follows the window if it moves, and is left out of screenshots (so it never ends up in the
/// picture the AI sees). Shown only while a tool runs, then fades.
/// </summary>
public sealed class ScreenGlow : Window
{
    static ScreenGlow? _one;
    static int _holds;
    static DateTime _shownAt;

    /// <summary>The light: a white middle, with a warm side and a cool side.</summary>
    static readonly Color White = Color.FromRgb(0xFF, 0xFD, 0xF8), Warm = Color.FromRgb(0xFF, 0xA6, 0x62), Peach = Color.FromRgb(0xFF, 0xD8, 0xB4),
        Cool = Color.FromRgb(0x5A, 0x9B, 0xFF), Ice = Color.FromRgb(0xB4, 0xD8, 0xFF), Glass = Color.FromRgb(0xE6, 0xE0, 0xF2);

    /// <summary>Room around the window for the glow, in device-independent pixels.</summary>
    const int Pad = 22;

    IntPtr _target, _me;
    readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(120) };
    readonly RotateTransform _spin = new(0, 0.5, 0.5);

    /// <summary>
    /// Shows the border around this window while the work runs (at least 0.9 s, so it's noticed), then fades it.
    /// Safe to call from any thread.
    /// </summary>
    public static async Task<T> During<T>(Dispatcher ui, IntPtr target, Func<Task<T>> work)
    {
        await ui.InvokeAsync(() => Show(target));
        try { return await work(); }
        finally
        {
            // the result goes back straight away; the border stays at least 0.9 s so it's noticed, then fades
            var left = TimeSpan.FromSeconds(0.9) - (DateTime.Now - _shownAt);
            if (left <= TimeSpan.Zero) await ui.InvokeAsync(Release);
            else _ = Task.Delay(left).ContinueWith(_ => ui.InvokeAsync(Release), TaskScheduler.Default);
        }
    }

    static void Show(IntPtr target)
    {
        if (target == IntPtr.Zero) return;
        _holds++;
        _one ??= new ScreenGlow();
        _one.Point(target);
        if (!_one.IsVisible) { _one.Show(); _shownAt = DateTime.Now; }
        _one.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
    }

    static void Release()
    {
        if (--_holds > 0 || _one is null) return;
        _holds = 0;
        var glow = _one;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(350));
        fade.Completed += (_, _) => { if (_holds == 0) { glow._follow.Stop(); glow.Hide(); } };
        glow.BeginAnimation(OpacityProperty, fade);
    }

    ScreenGlow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Opacity = 0;
        Title = "Bolt is working here";

        // From the back: a dark edge that gives the glass depth, a wide soft bloom, the thin glass rim, then the light itself:
        // orange outside, white in the middle, blue inside, each a little further along than the last. The soft parts are drawn
        // at a quarter of the size: they're blurred anyway, and it keeps the work small on PCs without a good GPU.
        // Without a graphics chip Windows draws all this on the processor, so there it's fewer layers, smaller still.
        bool plain = RenderCapability.Tier >> 16 == 0 || RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;
        var soft = new Grid { CacheMode = new BitmapCache(plain ? 0.125 : 0.25) };
        if (!plain) soft.Children.Add(Ring(Brushes.Black, 9, 14, Pad, 0.55, 14));
        soft.Children.Add(Ring(Light(Warm, 1.25, -9, _spin), 12, 18, Pad - 11, 0.48, 22));
        soft.Children.Add(Ring(Light(Cool, 1.25, 9, _spin), 12, 12, Pad - 1, 0.58, 22));
        if (!plain) soft.Children.Add(Ring(Light(White, 1.0, 0, _spin), 11, 14, Pad - 6, 0.80, 14));
        var light = new Grid { CacheMode = plain ? null : new BitmapCache(0.5) };
        double melt = plain ? 0 : 1;   // the thin colours are only blurred when it's cheap
        light.Children.Add(Ring(Light(Warm, 1.1, -7, _spin), 3.5, 13, Pad - 4.5, 0.95, 4 * melt));
        if (!plain) light.Children.Add(Ring(Light(Peach, 1.0, -4, _spin), 2.5, 12, Pad - 3, 0.95, 3 * melt));
        light.Children.Add(Ring(Light(Cool, 1.1, 7, _spin), 3.5, 9, Pad + 1.5, 0.95, 4 * melt));
        if (!plain) light.Children.Add(Ring(Light(Ice, 1.0, 4, _spin), 2.5, 10, Pad + 0.5, 0.95, 3 * melt));
        var grid = new Grid();
        grid.Children.Add(soft);
        grid.Children.Add(Ring(Rim(), 1.4, 11, Pad - 1, 0.95, 0));
        grid.Children.Add(light);
        grid.Children.Add(Ring(Light(White, 0.9, 0, _spin), 3.4, 11, Pad - 2, 1, 0));
        Content = grid;

        Turn(_spin, 0, 360, 5, plain ? 15 : 30);

        SourceInitialized += (_, _) =>
        {
            _me = new WindowInteropHelper(this).Handle;
            SetWindowLong(_me, GWL_EXSTYLE, GetWindowLong(_me, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
            SetWindowDisplayAffinity(_me, WDA_EXCLUDEFROMCAPTURE);   // never in screenshots, so never in what the AI sees
            Place();
        };
        _follow.Tick += (_, _) => { if (IsWindow(_target)) Place(); else { _follow.Stop(); BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200))); } };
    }

    static Border Ring(Brush light, double width, double corner, double margin, double opacity, double blur) => new()
    {
        BorderBrush = light, BorderThickness = new Thickness(width), CornerRadius = new CornerRadius(corner), Margin = new Thickness(margin),
        Opacity = opacity, Effect = blur > 0 ? new BlurEffect { Radius = blur, RenderingBias = RenderingBias.Performance } : null,
    };

    static void Turn(RotateTransform t, double from, double to, double seconds, int framesPerSecond)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, framesPerSecond);
        t.BeginAnimation(RotateTransform.AngleProperty, a);
    }

    /// <summary>One colour of the light: a long bright sweep and a smaller one opposite, fading to nothing at both ends.</summary>
    static ImageBrush Light(Color c, double length, double ahead, RotateTransform turn) => Around(c, deg =>
    {
        double Sweep(double at, double half) { double d = Math.Abs((deg - ahead - at + 540) % 360 - 180) / (half * length); return d >= 1 ? 0 : Math.Pow(Math.Cos(d * Math.PI / 2), 1.6); }
        return Math.Max(Sweep(90, 62), 0.75 * Sweep(270, 44));
    }, turn);

    /// <summary>The glass edge itself: always there, a little brighter where light would catch it.</summary>
    static ImageBrush Rim() => Around(Glass, deg => 0.42 + 0.33 * Math.Pow(Math.Abs(Math.Cos((deg - 60) * Math.PI / 180)), 3), Transform.Identity);

    /// <summary>A colour whose strength changes around a circle (WPF has no such gradient, so it's a small picture).</summary>
    static ImageBrush Around(Color c, Func<double, double> strength, Transform turn)
    {
        const int n = 192;
        var px = new int[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double a = strength((Math.Atan2(y - n / 2.0, x - n / 2.0) * 180 / Math.PI + 360) % 360);
                px[y * n + x] = (int)(a * 255) << 24 | (int)(c.R * a) << 16 | (int)(c.G * a) << 8 | (int)(c.B * a);
            }
        var picture = BitmapSource.Create(n, n, 96, 96, PixelFormats.Pbgra32, null, px, n * 4);
        picture.Freeze();
        var grow = new TransformGroup { Children = { new ScaleTransform(1.5, 1.5, 0.5, 0.5), turn } };   // so the corners stay covered while it turns
        return new ImageBrush(picture) { Stretch = Stretch.Fill, RelativeTransform = grow };
    }

    void Point(IntPtr target)
    {
        _target = target;
        if (_me != IntPtr.Zero) Place();
        _follow.Start();
    }

    /// <summary>Around the window's visible edges (DWM frame bounds, in physical pixels), with room for the glow.</summary>
    void Place()
    {
        if (_me == IntPtr.Zero || _target == IntPtr.Zero) return;
        if (DwmGetWindowAttribute(_target, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(_target, out r)) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int pad = (int)Math.Round(Pad * scale);   // the line sits right on the window's edge
        SetWindowPos(_me, HWND_TOPMOST, r.Left - pad, r.Top - pad, r.Right - r.Left + 2 * pad, r.Bottom - r.Top + 2 * pad, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000;
    const uint WDA_EXCLUDEFROMCAPTURE = 0x11, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
}
