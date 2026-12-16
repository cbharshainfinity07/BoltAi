using System.Runtime.InteropServices;

namespace Bolt.Shell.Native;

/// <summary>
/// OLE drop target for the island window (files dragged from Explorer, a browser, the desktop…). The island only
/// keeps references to the files, so it always answers "copy": a "move" would make the source delete them.
/// </summary>
[ComVisible(true)]
internal sealed class DropTarget : IOleDropTarget
{
    const uint DROPEFFECT_NONE = 0, DROPEFFECT_COPY = 1;
    readonly Func<bool> _enter;
    readonly Action _leave;
    readonly Action<string[]> _drop;
    bool _files;

    public DropTarget(Func<bool> enter, Action leave, Action<string[]> drop) { _enter = enter; _leave = leave; _drop = drop; }

    static string[]? Files(object data)
    {
        try
        {
            if (data is not System.Runtime.InteropServices.ComTypes.IDataObject com) return null;
            var d = new System.Windows.DataObject(com);
            return d.GetDataPresent(System.Windows.DataFormats.FileDrop) ? d.GetData(System.Windows.DataFormats.FileDrop) as string[] : null;
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Shelf: couldn't read the dragged data"); return null; }
    }

    public int DragEnter(object pDataObj, uint keys, POINTL pt, ref uint effect)
    {
        var f = Files(pDataObj);
        Serilog.Log.Debug("Shelf: drag entered ({Kind}, {N} file(s))", pDataObj?.GetType().Name, f?.Length ?? 0);
        _files = f is { Length: > 0 } && _enter();
        effect = _files ? DROPEFFECT_COPY : DROPEFFECT_NONE;
        return 0;
    }

    public int DragOver(uint keys, POINTL pt, ref uint effect) { effect = _files ? DROPEFFECT_COPY : DROPEFFECT_NONE; return 0; }

    public int DragLeave() { if (_files) _leave(); _files = false; return 0; }

    public int Drop(object pDataObj, uint keys, POINTL pt, ref uint effect)
    {
        var files = Files(pDataObj);
        effect = files is { Length: > 0 } ? DROPEFFECT_COPY : DROPEFFECT_NONE;
        _files = false;
        if (files is { Length: > 0 }) _drop(files); else _leave();
        return 0;
    }

    [DllImport("ole32")] public static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32")] public static extern int RegisterDragDrop(IntPtr hwnd, IOleDropTarget target);
    [DllImport("ole32")] public static extern int RevokeDragDrop(IntPtr hwnd);
}

[StructLayout(LayoutKind.Sequential)]
internal struct POINTL { public int X, Y; }

[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleDropTarget
{
    [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] object pDataObj, uint keys, POINTL pt, ref uint effect);
    [PreserveSig] int DragOver(uint keys, POINTL pt, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] object pDataObj, uint keys, POINTL pt, ref uint effect);
}
