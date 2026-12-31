// Does the PC's screen go black for whoever is there, while pictures of it, and the phone's clicks and keys, still work?
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bolt.Shell.Sense;
using Serilog;

static class Program
{
    static int _bad;
    static void Check(string what, bool ok, object? got = null) { if (!ok) _bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok ? "" : $"   got: {got}")}"); }
    static bool Until(Func<bool> f, int ms = 4000) { for (int t = 0; t < ms; t += 50) { if (f()) return true; Thread.Sleep(50); } return f(); }

    static int Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args.Contains("lock")) return RealLock();
        int clicks = 0; Form? f = null; TextBox? box = null; var up = new ManualResetEventSlim();
        var ui = new Thread(() =>
        {
            f = new Form { Text = "Under it", FormBorderStyle = FormBorderStyle.None, WindowState = FormWindowState.Maximized, BackColor = Color.FromArgb(240, 180, 60), TopMost = true };
            var b = new Button { Left = 100, Top = 100, Width = 200, Height = 100, BackColor = Color.SteelBlue }; b.Click += (_, _) => clicks++;
            box = new TextBox { Left = 100, Top = 300, Width = 300 };
            f.Controls.AddRange([b, box]); f.Shown += (_, _) => { f.Activate(); up.Set(); };
            Application.Run(f);
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA); ui.Start(); up.Wait(); Thread.Sleep(700);

        int locks = 0, changes = 0; bool locked = false;
        BlackScreen.LockNow = () => { locks++; return true; };
        BlackScreen.IsLocked = () => locked;
        BlackScreen.Changed += () => changes++;
        string Box() => (string)f!.Invoke(() => box!.Text);

        Click(200, 150); Check("(the test window takes clicks)", Until(() => clicks == 1), clicks);
        Click(200, 312); Thread.Sleep(200);
        Cursor.Position = new Point(600, 600); Thread.Sleep(200);
        int light = BlackScreen.Brightest(); long same = Look();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Check("it goes black", BlackScreen.Turn(true) is null && BlackScreen.On && changes == 1, changes);
        Console.WriteLine($"     in {watch.ElapsedMilliseconds} ms");
        Thread.Sleep(600);
        Check("the phone's picture stays the same", BlackScreen.Brightest() == light && Look() == same, $"{light} -> {BlackScreen.Brightest()}");
        Click(200, 150); Check("the phone's click goes through", Until(() => clicks == 2), clicks);
        Click(200, 312); Type('A'); Check("and its keys", Until(() => Box() == "a"), Box());
        Check("nothing of that locks the PC", locks == 0, locks);
        var me = System.Diagnostics.Process.GetCurrentProcess(); var cpu = me.TotalProcessorTime; Thread.Sleep(5000); me.Refresh();
        double took = (me.TotalProcessorTime - cpu).TotalMilliseconds / 50; Console.WriteLine($"     {took:0.0}% of one core while it's on"); Check("it costs next to nothing", took < 5, took);

        BlackScreen.SentCounts = true;      // from here on sent input counts as somebody's hand on this PC
        var at = Cursor.Position; Mouse(0x8001, 5000, 5000); Thread.Sleep(200);
        Check("a bump of the mouse does nothing", locks == 0 && Cursor.Position == at, Cursor.Position);
        Type('B'); Check("a key on the PC locks it", Until(() => locks == 1), locks);
        Thread.Sleep(2200); Mouse(2); Mouse(4); Check("a click locks it", Until(() => locks == 2), locks);
        Thread.Sleep(300); Check("and neither reaches what is under it", Box() == "a" && clicks == 2, Box() + clicks);
        Check("it stays black until Windows is locked", BlackScreen.On);
        BlackScreen.SentCounts = false;
        locked = true; Check("then the lock screen can be seen", Until(() => !BlackScreen.On) && changes == 2, changes);
        Check("a locked PC isn't made black", BlackScreen.Turn(true) == "locked" && !BlackScreen.On); locked = false;

        for (int i = 0; i < 5; i++) { if (BlackScreen.Turn(true) is { } why) Check("on again", false, why); if (BlackScreen.Turn(false) is not null || BlackScreen.On) Check("off again", false); }
        Check("on and off five times, and all is as it was", !BlackScreen.On && Until(() => Look() == same));
        var key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\System";
        var old = Microsoft.Win32.Registry.GetValue(key, "DisableLockWorkstation", null);
        Microsoft.Win32.Registry.SetValue(key, "DisableLockWorkstation", 1);
        Check("not where locking is switched off", BlackScreen.Turn(true) == "nolock");
        Microsoft.Win32.Registry.SetValue(key, "DisableLockWorkstation", old ?? 0);

        BlackScreen.Pictured = true;      // what somebody at the PC sees: now the cover is in pictures too
        BlackScreen.Turn(true); Thread.Sleep(500);
        Check("whoever is there sees nothing at all", BlackScreen.Brightest() == 0, BlackScreen.Brightest());
        f!.Invoke(() => { f.TopMost = false; f.TopMost = true; f.Activate(); }); Thread.Sleep(500);
        Check("nor when a window comes to the front", BlackScreen.Brightest() == 0, BlackScreen.Brightest());
        int kept = 0; BlackScreen.Kept += () => kept++;
        void Seen(string what, Action open, Action close)
        {
            int had = kept; double bright = 0; int looks = 0; var all = System.Diagnostics.Stopwatch.StartNew(); double last = 0;
            open();
            while (all.ElapsedMilliseconds < 2500) { double now = all.Elapsed.TotalMilliseconds; if (BlackScreen.Brightest() > 0) bright += all.Elapsed.TotalMilliseconds - last; last = all.Elapsed.TotalMilliseconds; looks++; }
            Shot(what); close(); Thread.Sleep(900);
            Console.WriteLine($"     {what}: seen for {bright:0} ms ({looks} looks), kept {kept - had} times, pictures are back: {!BlackScreen.Hiding}");
            Check($"{what} is hidden", bright < 150 && !BlackScreen.Hiding, bright);
        }
        Seen("Start menu", () => Type((char)0x5B), () => Type((char)0x5B));
        Seen("quick settings", () => Win('A'), () => Type((char)0x1B));
        Seen("Alt+Tab", () => { Key(0x12, 0); Type((char)9); }, () => Key(0x12, 2));
        using (var tray = new NotifyIcon { Icon = SystemIcons.Information, Visible = true }) Seen("a notification", () => tray.ShowBalloonTip(5000, "Hello", "A message", ToolTipIcon.Info), () => { });
        BlackScreen.Turn(false); BlackScreen.Pictured = false; Thread.Sleep(500);
        Check("and afterwards the screen is as it was", Until(() => Look() == same));
        Console.WriteLine(_bad == 0 ? "All good" : $"{_bad} FAILED");
        return _bad;
    }

    /// <summary>With the real lock: does Windows lock, and is the black gone then?</summary>
    static int RealLock()
    {
        Check("it goes black", BlackScreen.Turn(true) is null);
        BlackScreen.SentCounts = true; Type('B');
        Check("Windows really locks", Until(() => LockedPc.Now, 10000));
        Check("and the lock screen can be seen", Until(() => !BlackScreen.On));
        return _bad;
    }

    static long Look()
    {
        using var b = new Bitmap(480, 280); using (var g = Graphics.FromImage(b)) g.CopyFromScreen(20, 20, 0, 0, b.Size);
        long h = 17; for (int y = 0; y < 270; y += 3) for (int x = 0; x < 480; x += 3) h = h * 31 + b.GetPixel(x, y).ToArgb();
        return h;
    }
    static void Click(int x, int y) { Cursor.Position = new Point(x, y); Thread.Sleep(60); Mouse(2); Mouse(4); Cursor.Position = new Point(600, 600); Thread.Sleep(350); }
    static void Mouse(uint what, int x = 0, int y = 0) => SendInput(1, [new INPUT { type = 0, u = new U { mi = new MI { dx = x, dy = y, flags = what } } }], Marshal.SizeOf<INPUT>());
    static void Key(ushort vk, uint f) => SendInput(1, [new INPUT { type = 1, u = new U { ki = new KI { vk = vk, flags = f } } }], Marshal.SizeOf<INPUT>());
    static void Type(char vk) { Key(vk, 0); Key(vk, 2); }
    static void Win(char vk) { Key(0x5B, 0); Type(vk); Key(0x5B, 2); }
    static void Shot(string name)
    {
        var s = Screen.PrimaryScreen!.Bounds; using var b = new Bitmap(s.Width, s.Height); using (var g = Graphics.FromImage(b)) g.CopyFromScreen(0, 0, 0, 0, b.Size);
        Directory.CreateDirectory("black-shots"); b.Save($"black-shots/{name}.png");
    }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public U u; }
    [StructLayout(LayoutKind.Explicit)] struct U { [FieldOffset(0)] public MI mi; [FieldOffset(0)] public KI ki; }
    [StructLayout(LayoutKind.Sequential)] struct MI { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KI { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [DllImport("user32")] static extern uint SendInput(uint n, INPUT[] i, int size);
}
