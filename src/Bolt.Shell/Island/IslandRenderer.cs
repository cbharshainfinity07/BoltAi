using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using D2DFactoryType = Vortice.Direct2D1.FactoryType;
using DWFactoryType = Vortice.DirectWrite.FactoryType;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;

namespace Bolt.Shell.Island;

/// <summary>What the UI thread wants on screen. The renderer animates towards it.</summary>
public readonly record struct RenderRequest(
    int Seq, IslandContent Content, PlacementMode Mode, bool Hover, bool Pressed,
    MotionParams Motion, bool SlowMotion, bool ReduceMotion, long EventTs = 0, bool Away = false);

/// <summary>Frame timing measured during one animation (wall-clock intervals between presented frames).</summary>
public readonly record struct FrameStats(int Frames, double DurationMs, double AvgIntervalMs, double P95IntervalMs, double MaxIntervalMs, double RefreshHz);

/// <summary>
/// GPU renderer on its own thread: D3D11 → DXGI composition swap chain → DirectComposition visual on the island window,
/// drawn with Direct2D. It sleeps on an event while nothing moves and paces frames with the swap chain's
/// frame-latency waitable object (one frame per display refresh) while animating.
/// </summary>
public sealed class IslandRenderer : IDisposable
{
    readonly IntPtr _hwnd;
    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    readonly object _gate = new();
    volatile bool _stop;

    RenderRequest _pending;
    bool _hasPending;
    (int w, int h, float dpi)? _pendingSize;

    /// <summary>Raised on the render thread when an animation comes to rest.</summary>
    public event Action<FrameStats, int>? Settled;
    /// <summary>Raised on the render thread after the first frame showing a system event is presented: (event timestamp, ms).</summary>
    public event Action<long, double>? EventPresented;
    long _lastPresentedEvent;

    // ---- render-thread state ----
    ID3D11Device? _d3d;
    IDXGISwapChain2? _swap;
    IntPtr _frameWait;
    ID2D1Factory1? _d2dFactory;
    ID2D1Device? _d2dDevice;
    ID2D1DeviceContext? _ctx;
    ID2D1Bitmap1? _target;
    IDCompositionDevice? _dcomp;
    IDCompositionTarget? _dcompTarget;
    IDCompositionVisual? _visual;
    IDWriteFactory? _dw;
    ContentPainter? _painter;
    ID2D1SolidColorBrush? _black;

    int _pxW, _pxH; float _dpi = 96;
    RenderRequest _req;
    bool _haveReq;

    readonly Spring _w = new(IslandSpec.MacIdleW), _h = new(IslandSpec.MacH), _r = new(IslandSpec.MacRadiusIdle),
        _s = new(IslandSpec.MacShoulderIdle), _m = new(0), _bx = new(0), _br = new(0), _p = new(1),
        _away = new(0);            // 1 = slid up out of sight
    Spring[] All => [_w, _h, _r, _s, _m, _bx, _br, _p, _away];
    Spring[] Sizes => [_w, _h, _r, _s, _br];
    Spring[] Units => [_m, _bx, _p, _away];
    int _restSeq;              // the request whose shape has come to rest (music may still play in it)

    ContentAnimator? _anim;
    ID2D1DeviceContext? _rec;          // records blurred elements into command lists
    bool _dirty = true;
    readonly List<double> _intervals = new(256);
    float _level;              // smoothed output peak for the waveform
    bool _springsRest, _liveOnly;
    double _refreshHz;
    long _diagStart, _diagDrawTicks; int _diagFrames, _diagLiveOnly;
    long _animStart;

    public IslandRenderer(IntPtr hwnd, int pxW, int pxH, float dpi)
    {
        _hwnd = hwnd;
        _pxW = pxW; _pxH = pxH; _dpi = dpi;
        _thread = new Thread(Run) { IsBackground = true, Name = "Bolt island renderer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Submit(RenderRequest r)
    {
        lock (_gate) { _pending = r; _hasPending = true; }
        _wake.Set();
    }

    public void Resize(int pxW, int pxH, float dpi)
    {
        lock (_gate) _pendingSize = (pxW, pxH, dpi);
        _wake.Set();
    }

    // =====================================================================
    void Run()
    {
        int failures = 0;
        while (!_stop)
        {
            try
            {
                CreateDevice();
                Loop();
                failures = 0;
            }
            catch (Exception ex) when (!_stop)
            {
                failures++;
                Log.Error(ex, "Island renderer failed (attempt {N}); recreating the device", failures);
                ReleaseDevice();
                if (failures > 5) { Log.Fatal("Renderer gave up after repeated failures"); return; }
                Thread.Sleep(250 * failures);
                _dirty = true;
            }
        }
        ReleaseDevice();
    }

    void Loop()
    {
        bool animating = true;
        long last = Stopwatch.GetTimestamp();
        while (!_stop)
        {
            if (!animating)
            {
                _wake.WaitOne();                 // idle: no frames, no polling
                if (_stop) return;
                last = Stopwatch.GetTimestamp();
                _intervals.Clear();
                _animStart = last;
            }
            ApplyPending();
            if (!_haveReq) { animating = false; continue; }

            WaitForSingleObjectEx(_frameWait, 100, true);   // pace to the display
            long now = Stopwatch.GetTimestamp();
            double dt = Math.Min(0.05, (now - last) / (double)Stopwatch.Frequency);
            if (animating && !_liveOnly) _intervals.Add((now - last) * 1000.0 / Stopwatch.Frequency);
            if (_intervals.Count > 4096) _intervals.Clear();
            last = now;

            bool moving = Step(dt);
            // media: only a playing waveform / progress / liquid is moving → read the meter, draw at half rate on
            // high-refresh displays (60 fps is plenty for these and halves their GPU and CPU cost)
            bool live = _anim!.Clocked;
            _liveOnly = live && _springsRest && !_anim.Transitioning;
            float peak = live ? (Sense.AudioMeter.Instance?.Peak() ?? 0) : 0;
            _level += (peak - _level) * (peak > _level ? 0.55f : (float)Math.Min(1, dt * 5));
            _painter!.Tick(dt, _level, live);
            long d0 = Stopwatch.GetTimestamp();
            Draw();
            if (live)
            {
                _diagFrames++; if (_liveOnly) _diagLiveOnly++;
                _diagDrawTicks += Stopwatch.GetTimestamp() - d0;
                if (_diagStart == 0) _diagStart = d0;
                if (d0 - _diagStart > Stopwatch.Frequency * 10)
                {
                    double secs = (d0 - _diagStart) / (double)Stopwatch.Frequency;
                    Log.Debug("Media frames: {Fps:0.0} fps ({Live} of {N} live-only), draw {Ms:0.00} ms/frame on the render thread",
                        _diagFrames / secs, _diagLiveOnly, _diagFrames, _diagDrawTicks * 1000.0 / Stopwatch.Frequency / _diagFrames);
                    _diagStart = d0; _diagFrames = _diagLiveOnly = 0; _diagDrawTicks = 0;
                }
            }
            if (_req.EventTs != 0 && _req.EventTs != _lastPresentedEvent)
            {
                _lastPresentedEvent = _req.EventTs;
                double ms = (Stopwatch.GetTimestamp() - _req.EventTs) * 1000.0 / Stopwatch.Frequency;
                try { EventPresented?.Invoke(_req.EventTs, ms); } catch (Exception ex) { Log.Warning(ex, "Latency handler failed"); }
            }
            animating = moving || _dirty;
            _dirty = false;
            // music keeps frames coming, but the shape is at rest: say so once, or the island goes on taking clicks around it
            if (!animating || (_liveOnly && _restSeq != _req.Seq)) { _restSeq = _req.Seq; ReportSettled(now); }
        }
    }

    void ApplyPending()
    {
        RenderRequest? req = null; (int, int, float)? size = null;
        lock (_gate)
        {
            if (_hasPending) { req = _pending; _hasPending = false; }
            if (_pendingSize is { } s) { size = s; _pendingSize = null; }
        }
        if (size is { } z) { ResizeTarget(z.Item1, z.Item2, z.Item3); _dirty = true; }
        if (req is { } r)
        {
            bool first = !_haveReq;
            _req = r; _haveReq = true;
            SetTargets();
            bool instant = first || r.ReduceMotion;
            if (instant) foreach (var sp in All) sp.Snap();
            _anim!.SetLayout(LayoutFor(r), r.Motion, instant);
            _dirty = true;
        }
    }

    void SetTargets()
    {
        var c = _req.Content;
        var d = IslandSpec.Dims(c.Kind, c.ExpandedH, _req.Mode, _req.Hover, c.Split);
        bool isl = _req.Mode == PlacementMode.Island;
        _w.Target = d.W; _h.Target = d.H; _r.Target = d.Radius; _s.Target = d.Shoulder;
        _m.Target = isl ? 1 : 0;
        _bx.Target = c.Split ? 1 : 0;
        _br.Target = c.Split ? d.Bubble / 2 : 0;
        _p.Target = _req.Pressed ? 0.96 : 1;
        _away.Target = _req.Away ? 1 : 0;
    }

    /// <summary>Content laid out at the state's final size, anchored to the island's top centre.</summary>
    List<Elem> LayoutFor(RenderRequest r)
    {
        var c = r.Content;
        if (c.Kind == ShapeKind.Idle && !c.Live) return [];
        var d = IslandSpec.Dims(c.Kind, c.ExpandedH, r.Mode, false, c.Split);
        float cx = (float)IslandSpec.CanvasW / 2, top = (float)d.Top;
        float x = cx - (float)d.W / 2;
        var ring = RingBox(x + (float)d.W + (float)IslandSpec.BubbleGap + (float)d.Bubble / 2, top + (float)d.Bubble / 2, (float)d.Bubble / 2);
        var list = c.Kind == ShapeKind.Idle ? [] : _painter!.Layout(c, x, top, (float)d.W, (float)d.H, ring);
        // like a camera's light: in the middle of the notch, and small at the top of an open card
        if (c.Live && c.Id != IslandStateId.PhoneControl)
            list.Add(c.Kind == ShapeKind.Expanded ? LiveDot(cx, top + 8, 6) : LiveDot(cx, top + (float)d.H / 2, 9));
        return list;
    }

    static Elem LiveDot(float x, float y, float size) => new("live", ElemKind.Dot, new Box(x - size / 2, y - size / 2, size, size), 0, Enter.Bounce, Tone: Tone.Red);

    static Box RingBox(float cx, float cy, float r) => new(cx - r * 0.52f, cy - r * 0.52f, r * 1.04f, r * 1.04f);

    bool Step(double dt)
    {
        if (_req.SlowMotion) dt *= 0.25;
        var mp = _req.Motion;
        int n = Math.Max(1, (int)Math.Ceiling(dt * 240));
        double h = dt / n;
        for (int i = 0; i < n; i++)
            foreach (var sp in All)
            {
                if (ReferenceEquals(sp, _p)) sp.Step(h, 0.24, 0.6);
                else if (ReferenceEquals(sp, _away)) sp.Step(h, 0.32, 1);
                else sp.Step(h, mp.Response, mp.Damping);
            }
        _anim!.Step(dt);

        // sizes rest once within 0.1 DIP (sub-pixel); unit springs (mode blend, press scale) within 0.002
        _springsRest = Sizes.All(s => s.AtRest(0.1)) && Units.All(s => s.AtRest(0.002));
        if (_springsRest) foreach (var sp in All) sp.Snap();
        if (_req.Away && _springsRest && !_anim.Transitioning) return false;   // out of sight: a playing waveform needs no frames
        return !_springsRest || _anim.Busy;
    }

    void Draw()
    {
        var ctx = _ctx!;
        float cx = (float)IslandSpec.CanvasW / 2;
        double m = Math.Clamp(_m.Value, 0, 1);
        double st = _req.Motion.Stretch * Math.Clamp(_w.Velocity / 900, -1, 1);
        float w = (float)Math.Max(40, _w.Value * (1 + st * 0.035));
        float h = (float)Math.Max(20, _h.Value * (1 - st * 0.07) - Math.Max(0, st) * 1.5);
        float top = (float)(IslandSpec.IslTop * m);
        float r = (float)Math.Max(0, _r.Value);
        float s = (float)(Math.Max(0, _s.Value) * (1 - m));
        float press = (float)_p.Value;
        float br = (float)Math.Max(0, _br.Value);
        float bxp = cx + w / 2 - br + (float)_bx.Value * ((float)IslandSpec.BubbleGap + 2 * br);
        Box? ring = br > 0.3f ? RingBox(bxp, top + br, br) : null;

        _anim!.Record(_rec!, ring);   // blurred elements → command lists (separate context)

        ctx.BeginDraw();
        ctx.Clear(new Color4(0, 0, 0, 0));
        var baseT = Matrix3x2.CreateScale(press, press, new Vector2(cx, top))
            * Matrix3x2.CreateTranslation(0, -(float)Math.Clamp(_away.Value, 0, 1) * (top + Math.Max(h, 2 * br) + 4));
        ctx.Transform = baseT;

        // geometry is rebuilt only when the outline changes (every frame while morphing, never while a waveform plays)
        var key = (cx, top, w, h, r, r * (float)m, s, br, bxp);
        if (_geoKey != key || _shape is null)
        {
            DisposeGeometry();
            _geoKey = key;
            _shape = ShapeBuilder.Build(_d2dFactory!, cx, top, w, h, r, (float)(r * m), s);
            _bubbleGeo = br > 0.3f ? _d2dFactory!.CreateEllipseGeometry(new Ellipse(new Vector2(bxp, top + br), br, br)) : null;
            _mask = _bubbleGeo is null
                ? _d2dFactory!.CreateGeometryGroup(Vortice.Direct2D1.FillMode.Winding, [_shape])
                : _d2dFactory!.CreateGeometryGroup(Vortice.Direct2D1.FillMode.Winding, [_shape, _bubbleGeo]);
            float l = cx - w / 2 - s - 2, rt = Math.Max(cx + w / 2 + s + 2, _bubbleGeo is null ? 0 : bxp + br + 2);
            _maskBounds = new Rect(l, 0, rt - l, top + Math.Max(h, 2 * br) + 2);
        }
        ctx.FillGeometry(_shape, _black!);
        if (_bubbleGeo is not null) ctx.FillGeometry(_bubbleGeo, _black!);

        // Content is clipped to the live island (and bubble) outline while anything moves. When only a playing
        // waveform/progress/liquid changes, everything sits inside the island already, so the mask layer (which
        // Direct2D re-tessellates every frame) is skipped; the liquid background fills the island shape itself.
        _painter!.IslandShape = _shape;
        if (_liveOnly)
        {
            _anim.Draw(ctx, baseT, ring);
        }
        else
        {
            ctx.PushLayer(new LayerParameters1
            {
                ContentBounds = _maskBounds,
                GeometricMask = _mask,
                MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.Identity,
                Opacity = 1,
                LayerOptions = LayerOptions1.None,
            }, null!);
            _anim.Draw(ctx, baseT, ring);
            ctx.PopLayer();
        }

        ctx.Transform = Matrix3x2.Identity;
        ctx.EndDraw();
        _anim.EndFrame();
        _swap!.Present(_liveOnly && _refreshHz >= 100 ? 2u : 1u, PresentFlags.None);
    }

    (float, float, float, float, float, float, float, float, float) _geoKey;
    ID2D1PathGeometry? _shape;
    ID2D1EllipseGeometry? _bubbleGeo;
    ID2D1GeometryGroup? _mask;
    Rect _maskBounds;

    void DisposeGeometry()
    {
        _mask?.Dispose(); _mask = null;
        _bubbleGeo?.Dispose(); _bubbleGeo = null;
        _shape?.Dispose(); _shape = null;
    }

    void ReportSettled(long now)
    {
        var sorted = _intervals.Skip(1).OrderBy(x => x).ToArray();   // first interval includes wake-up latency
        if (sorted.Length < 2)
        {
            _intervals.Clear();
            try { Settled?.Invoke(default, _req.Seq); } catch (Exception ex) { Log.Warning(ex, "Settled handler failed"); }
            return;
        }
        double p95 = sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1)];
        var stats = new FrameStats(_intervals.Count, (now - _animStart) * 1000.0 / Stopwatch.Frequency,
            sorted.Average(), p95, sorted[^1], RefreshRate());
        _intervals.Clear();
        try { Settled?.Invoke(stats, _req.Seq); } catch (Exception ex) { Log.Warning(ex, "Settled handler failed"); }
    }

    static double RefreshRate()
    {
        var info = new Native.Win32.DWM_TIMING_INFO { cbSize = (uint)Marshal.SizeOf<Native.Win32.DWM_TIMING_INFO>() };
        return Native.Win32.DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0 && info.rateRefreshDen != 0
            ? (double)info.rateRefreshNum / info.rateRefreshDen : 0;
    }

    // =====================================================================
    void CreateDevice()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0, Vortice.Direct3D.FeatureLevel.Level_10_1, Vortice.Direct3D.FeatureLevel.Level_10_0],
            out _d3d).CheckError();
        using var dxgiDevice = _d3d!.QueryInterface<IDXGIDevice>();
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);

        var desc = new SwapChainDescription1
        {
            Width = (uint)_pxW, Height = (uint)_pxH,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
            Flags = SwapChainFlags.FrameLatencyWaitableObject,
        };
        using (var sc1 = factory.CreateSwapChainForComposition(_d3d, desc, null))
            _swap = sc1.QueryInterface<IDXGISwapChain2>();
        _swap.MaximumFrameLatency = 1;
        _frameWait = _swap.FrameLatencyWaitableObject;

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(D2DFactoryType.SingleThreaded);
        _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        _ctx = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _ctx.AntialiasMode = AntialiasMode.PerPrimitive;
        _ctx.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;   // transparent target: no ClearType
        CreateTargetBitmap();

        _dw = DWrite.DWriteCreateFactory<IDWriteFactory>(DWFactoryType.Shared);
        _painter = new ContentPainter(_ctx, _dw);
        _rec = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _rec.AntialiasMode = AntialiasMode.PerPrimitive;
        _rec.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        _rec.Dpi = new Vortice.Mathematics.Size(_dpi, _dpi);
        _anim = new ContentAnimator(_painter);
        _black = _ctx.CreateSolidColorBrush(new Color4(0, 0, 0, 1));
        Prewarm();
        _refreshHz = RefreshRate();

        _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        _dcomp.CreateTargetForHwnd(_hwnd, true, out _dcompTarget).CheckError();
        _visual = _dcomp.CreateVisual();
        _visual.SetContent(_swap);
        _dcompTarget.SetRoot(_visual);
        _dcomp.Commit();
        Log.Information("Renderer ready: {W}x{H}px at {Dpi} dpi", _pxW, _pxH, _dpi);
    }

    /// <summary>Draw every state once off-screen (never presented) so fonts and glyphs are cached before the first animation.</summary>
    void Prewarm()
    {
        var ctx = _ctx!;
        ctx.BeginDraw();
        foreach (IslandStateId id in Enum.GetValues<IslandStateId>())
        {
            var c = IslandContent.For(id, DateTime.Now);
            var d = IslandSpec.Dims(c.Kind, c.ExpandedH, PlacementMode.Island, false, c.Split);
            foreach (var e in _painter!.Layout(c, 0, 0, (float)d.W, (float)d.H, new Box(300, 0, 18, 18)))
                _painter.Draw(ctx, e);
        }
        ctx.EndDraw();

        // run the blur path once so its shaders are compiled before the first real animation
        using (var cl = _rec!.CreateCommandList())
        {
            _rec.Target = cl; _rec.BeginDraw();
            _painter!.DrawText(_rec, "Bolt", TextStyle.Title, Tone.White, 0, 0, 20);
            _rec.EndDraw(); _rec.Target = null; cl.Close();
            using var blur = new Vortice.Direct2D1.Effects.GaussianBlur(ctx);
            using var op = new Vortice.Direct2D1.Effects.Opacity(ctx);
            blur.SetInput(0, cl, true); blur.StandardDeviation = 3;
            op.SetInputEffect(0, blur, true); op.Value = 0.5f;
            ctx.BeginDraw();
            using var img = op.Output;
            ctx.DrawImage(img, null, null, Vortice.Direct2D1.InterpolationMode.Linear, Vortice.Direct2D1.CompositeMode.SourceOver);
        }
        using (var g = ShapeBuilder.Build(_d2dFactory!, 300, 0, 200, 40, 10, 10, 4)) ctx.FillGeometry(g, _black!);
        ctx.Clear(new Color4(0, 0, 0, 0));
        ctx.EndDraw();
    }

    void CreateTargetBitmap()
    {
        using var surface = _swap!.GetBuffer<IDXGISurface>(0);
        _target = _ctx!.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied), _dpi, _dpi,
            BitmapOptions.Target | BitmapOptions.CannotDraw));
        _ctx.Target = _target;
        _ctx.Dpi = new Vortice.Mathematics.Size(_dpi, _dpi);
    }

    void ResizeTarget(int w, int h, float dpi)
    {
        if (_swap is null || (w == _pxW && h == _pxH && dpi == _dpi)) return;
        _pxW = w; _pxH = h; _dpi = dpi;
        _ctx!.Target = null;
        _target?.Dispose(); _target = null;
        _swap.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, SwapChainFlags.FrameLatencyWaitableObject).CheckError();
        CreateTargetBitmap();
        if (_rec is not null) _rec.Dpi = new Vortice.Mathematics.Size(dpi, dpi);
        Log.Information("Renderer resized: {W}x{H}px at {Dpi} dpi", w, h, dpi);
    }

    void ReleaseDevice()
    {
        DisposeGeometry();
        _anim?.Dispose(); _anim = null;
        _rec?.Dispose(); _rec = null;
        _painter?.Dispose(); _painter = null;
        _black?.Dispose(); _black = null;
        if (_ctx is not null) _ctx.Target = null;
        _target?.Dispose(); _target = null;
        _visual?.Dispose(); _visual = null;
        _dcompTarget?.Dispose(); _dcompTarget = null;
        _dcomp?.Dispose(); _dcomp = null;
        _ctx?.Dispose(); _ctx = null;
        _d2dDevice?.Dispose(); _d2dDevice = null;
        _d2dFactory?.Dispose(); _d2dFactory = null;
        _dw?.Dispose(); _dw = null;
        _swap?.Dispose(); _swap = null;
        _d3d?.Dispose(); _d3d = null;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(1000);
    }

    [DllImport("kernel32")] static extern uint WaitForSingleObjectEx(IntPtr h, uint ms, bool alertable);
}
