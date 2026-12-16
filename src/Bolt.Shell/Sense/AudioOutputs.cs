using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

/// <summary>
/// Undocumented, but it is the interface Windows' own Sound settings use to change the default device, and the one
/// tools like EarTrumpet and SoundSwitch rely on. Only SetDefaultEndpoint is called; the rest are vtable placeholders.
/// </summary>
[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
    [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
    [PreserveSig] int ResetDeviceFormat(IntPtr a);
    [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
    [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
    [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
    [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
    [PreserveSig] int GetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
    [PreserveSig] int SetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
}

[ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
internal class PolicyConfigClient { }

/// <summary>The output devices you can switch to (active render endpoints), and switching the default one.</summary>
internal static class AudioOutputs
{
    const int DEVICE_STATE_ACTIVE = 1;

    public static IReadOnlyList<AudioOutput> List() => Task.Run(ListMta).Result;

    static IReadOnlyList<AudioOutput> ListMta()
    {
        var list = new List<AudioOutput>();
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            string def = "";
            if (en.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eMultimedia, out var d) == 0 && d is not null)
            {
                d.GetId(out def);
                Marshal.ReleaseComObject(d);
            }
            if (en.EnumAudioEndpoints(CoreAudio.eRender, DEVICE_STATE_ACTIVE, out var ptr) != 0 || ptr == IntPtr.Zero) return list;
            var col = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(ptr);
            Marshal.Release(ptr);
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0 || dev is null) continue;
                try
                {
                    dev.GetId(out string id);
                    list.Add(new AudioOutput(id, CoreAudio.FriendlyName(dev), id == def));
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            Marshal.ReleaseComObject(col);
        }
        catch (Exception ex) { Log.Warning(ex, "Listing audio outputs failed"); }
        finally { Marshal.ReleaseComObject(en); }
        // current device first, then by name
        return list.OrderByDescending(o => o.IsDefault).ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Make a device the default for all roles (console, multimedia, communications), like Sound settings does.</summary>
    public static bool SetDefault(string id) => Task.Run(() =>
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                int hr = 0;
                for (int role = 0; role < 3; role++) hr |= pc.SetDefaultEndpoint(id, role);
                return hr == 0;
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { Log.Warning(ex, "Switching the audio output failed"); return false; }
    }).Result;
}
