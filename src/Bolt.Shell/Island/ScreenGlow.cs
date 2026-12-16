using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Bolt.Shell.Island;

/// <summary>
/// A glowing, slowly turning border in Bolt's orb colours around the app window Bolt is looking at or working in
/// (pictures for the AI, clicks, typing, button presses), so it's clear when Bolt has the controls. Click-through,
/// never takes the focus, follows the window if it moves, and is left out of screenshots (so it never ends up in the
/// picture the AI sees). Shown only while a tool runs, then fades.
/// </summary>
public sealed class ScreenGlow : Window
{
    static ScreenGlow? _one;
    static int _holds;
    static DateTime _shownAt;

    /// <summary>Bolt's orb colours (ContentPainter.OrbColours).</summary>
    static readonly Color[] Colours =
    [
        Color.FromRgb(0xFF, 0x8A, 0x65), Color.FromRgb(0xFF, 0xD1, 0x66), Color.FromRgb(0x6F, 0xCF, 0x97),
        Color.FromRgb(0x5A, 0xC8, 0xD8), Color.FromRgb(0xF2, 0x8F, 0xB0), Color.FromRgb(0xFF, 0x8A, 0x65),
    ];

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

        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), RelativeTransform = _spin };
        for (int i = 0; i < Colours.Length; i++) brush.GradientStops.Add(new GradientStop(Colours[i], i / (double)(Colours.Length - 1)));

        var grid = new Grid { Margin = new Thickness(8) };
        grid.Children.Add(new Border   // soft glow
        {
            BorderBrush = brush, BorderThickness = new Thickness(7), CornerRadius = new CornerRadius(12), Opacity = 0.85,
            Effect = new BlurEffect { Radius = 14 },
        });
        grid.Children.Add(new Border   // crisp line
        {
            BorderBrush = brush, BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(10), Margin = new Thickness(2),
        });
        Content = grid;

        _spin.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(3)) { RepeatBehavior = RepeatBehavior.Forever });

        SourceInitialized += (_, _) =>
        {
            _me = new WindowInteropHelper(this).Handle;
            SetWindowLong(_me, GWL_EXSTYLE, GetWindowLong(_me, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
            SetWindowDisplayAffinity(_me, WDA_EXCLUDEFROMCAPTURE);   // never in screenshots, so never in what the AI sees
            Place();
        };
        _follow.Tick += (_, _) => { if (IsWindow(_target)) Place(); else { _follow.Stop(); BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200))); } };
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
        int pad = (int)Math.Round(8 * scale);   // the grid's margin: the line sits right on the window's edge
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
