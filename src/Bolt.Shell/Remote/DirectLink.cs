using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Serilog;

namespace Bolt.Shell.Remote;

/// <summary>
/// The short way between this PC and a phone that controls its screen: WebRTC, as in video calls (libdatachannel). The two tell each other over the
/// locked connection through the relay where they are and which keys they'll use, so nobody else can take part, the relay neither. When the
/// networks don't allow it, or it breaks, everything goes on through the relay.
/// </summary>
public sealed unsafe class DirectLink : IDisposable
{
    const string Lib = "datachannel";
    static readonly ConcurrentDictionary<int, DirectLink> Links = new();      // by the library's numbers, for its connections and its channels
    static readonly Lazy<bool> Loaded = new(() =>
    {
        try { return NativeLibrary.TryLoad(Lib, typeof(DirectLink).Assembly, null, out _); } catch { return false; }
    });
    /// <summary>False on a PC where the library can't run (it needs Microsoft's C++ runtime, which nearly every PC has).</summary>
    public static bool Works => Loaded.Value;

    readonly Action<object> _signal;
    readonly Action<JsonElement> _message;
    readonly Action<bool> _state;
    readonly int _pc;
    int _channel = -1, _candidates, _over;
    volatile bool _open;

    /// <param name="signal">To the phone, through the relay.</param>
    /// <param name="message">From the phone, the short way.</param>
    /// <param name="state">true: it's open. false: it's over; comes once.</param>
    public DirectLink(Action<object> signal, Action<JsonElement> message, Action<bool> state)
    {
        (_signal, _message, _state) = (signal, message, state);
        byte[] stun = Encoding.UTF8.GetBytes("stun:stun.cloudflare.com:3478\0");      // tells each side its own address on the internet
        fixed (byte* s = stun)
        {
            byte* one = s;
            var how = new Config { Servers = &one, Count = 1 };
            _pc = rtcCreatePeerConnection(&how);
        }
        if (_pc < 0) throw new InvalidOperationException($"No direct connection ({_pc})");
        Links[_pc] = this;
        rtcSetLocalDescriptionCallback(_pc, &OnDescription);
        rtcSetLocalCandidateCallback(_pc, &OnCandidate);
        rtcSetStateChangeCallback(_pc, &OnState);
        rtcSetDataChannelCallback(_pc, &OnChannel);
    }

    /// <summary>What the phone said about itself: its offer, then one address after the other.</summary>
    public void Heard(JsonElement m)
    {
        if (Get(m, "offer", 12000) is { } offer) rtcSetRemoteDescription(_pc, offer, "offer");
        else if (Get(m, "cand", 500) is { } at && ++_candidates <= 40) rtcAddRemoteCandidate(_pc, at, Get(m, "mid", 40) ?? "0");
    }
    static string? Get(JsonElement m, string name, int max) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && s.Length <= max ? s : null;

    public bool Send(ReadOnlySpan<byte> data)
    {
        if (!_open) return false;
        fixed (byte* d = data) return rtcSendMessage(_channel, d, data.Length) >= 0;
    }

    void Over() { _open = false; if (Interlocked.Exchange(ref _over, 1) == 0) _state(false); }

    public void Dispose()
    {
        _open = false; Interlocked.Exchange(ref _over, 1);
        if (!Links.TryRemove(_pc, out _)) return;
        // elsewhere: it waits for the library's own threads, and one of them may be the one that is here
        Task.Run(() => { if (_channel >= 0) { Links.TryRemove(_channel, out _); rtcDeleteDataChannel(_channel); } rtcDeletePeerConnection(_pc); });
    }

    /// <summary>How they found each other, without the addresses: "host" is the same network, "srflx" and "prflx" are over the internet.</summary>
    string Way()
    {
        byte* a = stackalloc byte[300], b = stackalloc byte[300];
        if (rtcGetSelectedCandidatePair(_pc, a, 300, b, 300) < 0) return "?";
        static string Kind(string c) { int i = c.IndexOf(" typ ", StringComparison.Ordinal); return i < 0 ? "?" : c[(i + 5)..].Split(' ')[0]; }
        return $"{Kind(Text(a))}, {Kind(Text(b))}";
    }

    // ---- from the library's threads. Nothing may be thrown back into it.

    static string Text(byte* s) => Marshal.PtrToStringUTF8((IntPtr)s) ?? "";
    static void Safely(int id, Action<DirectLink> what)
    {
        try { if (Links.TryGetValue(id, out var l)) what(l); }
        catch (Exception ex) { Log.Warning(ex, "Phone: the direct connection stumbled"); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnDescription(int pc, byte* sdp, byte* type, void* _) { string s = Text(sdp), t = Text(type); if (t == "answer") Safely(pc, l => l._signal(new { t = "rtc", answer = s })); }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnCandidate(int pc, byte* cand, byte* mid, void* _) { string c = Text(cand), m = Text(mid); Safely(pc, l => l._signal(new { t = "rtc", cand = c, mid = m })); }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnState(int pc, int state, void* _) { if (state >= 3) Safely(pc, l => l.Over()); }      // disconnected, failed, closed

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnChannel(int pc, int channel, void* _) => Safely(pc, l =>
    {
        if (l._channel >= 0) { Task.Run(() => rtcDeleteDataChannel(channel)); return; }      // one is enough
        l._channel = channel;
        Links[channel] = l;
        rtcSetMessageCallback(channel, &OnMessage);
        rtcSetClosedCallback(channel, &OnClosed);
        rtcSetOpenCallback(channel, &OnOpen);
        if (rtcIsOpen(channel) != 0) l.Opened();
    });

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnOpen(int channel, void* _) => Safely(channel, l => l.Opened());
    int _opened;
    void Opened() { if (_over != 0 || Interlocked.Exchange(ref _opened, 1) != 0) return; _open = true; Log.Information("Phone: a direct connection ({Way})", Way()); _state(true); }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnClosed(int channel, void* _) => Safely(channel, l => l.Over());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnMessage(int channel, byte* data, int size, void* _)
    {
        if (size is 0 or > 32768 or < -32768) return;
        string s = size < 0 ? Text(data) : Encoding.UTF8.GetString(data, size);      // below zero: text, up to its end
        Safely(channel, l => { using var doc = JsonDocument.Parse(s); l._message(doc.RootElement); });
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Config
    {
        public byte** Servers; public int Count; public byte* Proxy, Bind; public int CertType; public byte* CertFile, KeyFile, KeyPass; public int Policy;
        public byte IceTcp, UdpMux, NoAuto, ForceMedia; public ushort PortFrom, PortTo; public int Mtu, MaxMessage; public byte NoFingerprint;
    }
    [DllImport(Lib)] static extern int rtcCreatePeerConnection(Config* how);
    [DllImport(Lib)] static extern int rtcDeletePeerConnection(int pc);
    [DllImport(Lib)] static extern int rtcSetLocalDescriptionCallback(int pc, delegate* unmanaged[Cdecl]<int, byte*, byte*, void*, void> f);
    [DllImport(Lib)] static extern int rtcSetLocalCandidateCallback(int pc, delegate* unmanaged[Cdecl]<int, byte*, byte*, void*, void> f);
    [DllImport(Lib)] static extern int rtcSetStateChangeCallback(int pc, delegate* unmanaged[Cdecl]<int, int, void*, void> f);
    [DllImport(Lib)] static extern int rtcSetDataChannelCallback(int pc, delegate* unmanaged[Cdecl]<int, int, void*, void> f);
    [DllImport(Lib)] static extern int rtcSetRemoteDescription(int pc, [MarshalAs(UnmanagedType.LPUTF8Str)] string sdp, [MarshalAs(UnmanagedType.LPUTF8Str)] string type);
    [DllImport(Lib)] static extern int rtcAddRemoteCandidate(int pc, [MarshalAs(UnmanagedType.LPUTF8Str)] string cand, [MarshalAs(UnmanagedType.LPUTF8Str)] string mid);
    [DllImport(Lib)] static extern int rtcGetSelectedCandidatePair(int pc, byte* a, int sizeA, byte* b, int sizeB);
    [DllImport(Lib)] static extern int rtcSetOpenCallback(int id, delegate* unmanaged[Cdecl]<int, void*, void> f);
    [DllImport(Lib)] static extern int rtcSetClosedCallback(int id, delegate* unmanaged[Cdecl]<int, void*, void> f);
    [DllImport(Lib)] static extern int rtcSetMessageCallback(int id, delegate* unmanaged[Cdecl]<int, byte*, int, void*, void> f);
    [DllImport(Lib)] static extern int rtcSendMessage(int id, byte* data, int size);
    [DllImport(Lib)] static extern int rtcDeleteDataChannel(int id);
    [DllImport(Lib)] static extern byte rtcIsOpen(int id);
}
