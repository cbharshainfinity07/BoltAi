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
/// A soft glow of blue, violet, pink and orange light flowing around the app window Bolt is looking at or working in
/// (pictures for the AI, clicks, typing, button presses), so it's clear when Bolt has the controls. Click-through,
/// never takes the focus, follows the window if it moves, and is left out of screenshots (so it never ends up in the
/// picture the AI sees). Shown only while a tool runs, then fades.
/// </summary>
public sealed class ScreenGlow : Window
{
    static ScreenGlow? _one;
    static int _holds;
    static DateTime _shownAt;

    /// <summary>The light, in order around the border: blue, sky, violet, magenta, pink, coral, orange, lilac.</summary>
    static readonly uint[] Colours = [0x3D7BFF, 0x4FC3FF, 0x8B5CFF, 0xD15CFF, 0xFF4F9A, 0xFF6A5C, 0xFFA64D, 0xB98CFF];

    /// <summary>Room around the window for the glow, in device-independent pixels.</summary>
    const int Pad = 22;

    IntPtr _target, _me;
    readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(120) };
    readonly RotateTransform _spin = new(0, 0.5, 0.5), _back = new(140, 0.5, 0.5);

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

        // Two rings of the same light turn against each other, so the colours keep meeting in new places. The soft parts are
        // drawn at a quarter of the size: they're blurred anyway, and it keeps the work small on PCs without a good GPU.
        Brush one = Light(_spin), two = Light(_back);
        var soft = new Grid { CacheMode = new BitmapCache(0.25) };
        soft.Children.Add(Ring(one, 15, 16, Pad - 7, 0.80, 26));
        soft.Children.Add(Ring(two, 8, 14, Pad - 4, 0.85, 10));
        var grid = new Grid();
        grid.Children.Add(soft);
        grid.Children.Add(Ring(one, 2.5, 10, Pad - 1, 1, 0));
        Content = grid;

        Turn(_spin, 0, 360, 7);
        Turn(_back, 140, -220, 11);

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

    static void Turn(RotateTransform t, double from, double to, double seconds)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 30);
        t.BeginAnimation(RotateTransform.AngleProperty, a);
    }

    /// <summary>The colours laid out around a circle (WPF has no such gradient, so it's a small picture), turning with <paramref name="turn"/>.</summary>
    static ImageBrush Light(RotateTransform turn)
    {
        const int n = 160;
        var px = new int[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double at = (Math.Atan2(y - n / 2.0, x - n / 2.0) / (2 * Math.PI) + 1) % 1 * Colours.Length;
                int i = (int)at;
                double f = at - i;
                f = f * f * (3 - 2 * f);   // ease between colours: no hard edges
                uint a = Colours[i % Colours.Length], b = Colours[(i + 1) % Colours.Length];
                int Mix(int shift) => (int)(((a >> shift) & 255) * (1 - f) + ((b >> shift) & 255) * f);
                px[y * n + x] = 255 << 24 | Mix(16) << 16 | Mix(8) << 8 | Mix(0);
            }
        var picture = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgr32, null, px, n * 4);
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
