using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using MultiServerView.Host;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace MultiServerView.App;

public sealed partial class MainForm
{
    private const string TooLate = "You let go before the files could be picked up. Please try again.";

    /// <summary>Called while the mouse button is still down.</summary>
    private Task<FileDragResult> StartFileDrag(FileDrag drag)
    {
        var tcs = new TaskCompletionSource<FileDragResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() =>
        {
            try
            {
                if ((MouseButtons & MouseButtons.Left) == 0)
                {
                    if (!DragSource.IsOver(this)) drag.Fail(TooLate);
                    tcs.SetResult(new FileDragResult());
                    return;
                }
                var data = new DraggedFiles(this, drag);
                var source = new DragSource(this, data, PagePoint, drag.Moved);
                DragImage.Attach(data, drag.Items.Count, DeviceDpi / 96f);
                using (new KeepAnswering(() => data.Released))
                    Marshal.ThrowExceptionForHR(DoDragDrop(data, source, (uint)DragDropEffects.Copy, out _));
                if (source.TooLate) drag.Fail(TooLate);
                else data.Finish();
                tcs.SetResult(source.DroppedInside is { } point ? new FileDragResult(true, point.X, point.Y) : new FileDragResult());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>The mouse position in CSS pixels of the page.</summary>
    private PointF PagePoint()
    {
        var point = _web.PointToClient(Cursor.Position);
        var scale = (float)(DeviceDpi / 96.0 * _web.ZoomFactor);
        return new PointF(point.X / scale, point.Y / scale);
    }

    [DllImport("ole32.dll")]
    private static extern int DoDragDrop(IDataObject data, IDropSource source, uint allowed, out uint effect);
}

[ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDropSource
{
    [PreserveSig] int QueryContinueDrag(int escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

[ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDataObjectAsyncCapability
{
    void SetAsyncMode(int on);
    void GetAsyncMode(out int on);
    void StartOperation(IBindCtx? reserved);
    void InOperation(out int running);
    void EndOperation(int result, IBindCtx? reserved, uint effects);
}

internal sealed class DragSource : IDropSource
{
    private const int Ok = 0, Drop = 0x00040100, Cancel = 0x00040101, DefaultCursors = 0x00040102;
    private const uint LeftButton = 1;

    private readonly Form _window;
    private readonly DraggedFiles _data;
    private readonly Func<PointF> _point;
    private readonly Action<double, double, bool> _moved;
    private bool _shown;

    public DragSource(Form window, DraggedFiles data, Func<PointF> point, Action<double, double, bool> moved)
    {
        _window = window;
        _data = data;
        _point = point;
        _moved = moved;
    }

    public PointF? DroppedInside { get; private set; }

    /// <summary>The button was released before any program had seen the files.</summary>
    public bool TooLate { get; private set; }

    public int QueryContinueDrag(int escape, uint keys)
    {
        if (escape != 0) return Cancel;
        var inside = IsOver(_window);
        var point = _point();
        _moved(point.X, point.Y, inside);
        if ((keys & LeftButton) != 0) return Ok;
        if (inside)
        {
            // back on this window: the page transfers the files itself
            DroppedInside = point;
            return Cancel;
        }
        TooLate = !_shown;
        _data.Release(ProcessUnderMouse() == "explorer");
        return Drop;
    }

    public int GiveFeedback(uint effect)
    {
        _shown = true;
        if (!IsOver(_window)) return DefaultCursors;
        Cursor.Current = Cursors.Default;
        return Ok;
    }

    public static bool IsOver(Form form)
    {
        var hwnd = WindowFromPoint(Cursor.Position);
        return hwnd != IntPtr.Zero && GetAncestor(hwnd, GaRoot) == form.Handle;
    }

    private static string? ProcessUnderMouse()
    {
        try
        {
            GetWindowThreadProcessId(WindowFromPoint(Cursor.Position), out var id);
            using var process = Process.GetProcessById(id);
            return process.ProcessName.ToLowerInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private const uint GaRoot = 2;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int process);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}

/// <summary>
/// The dragged files as other programs see them. While the mouse moves they only get the names. The download starts when one
/// of them asks after the drop. Explorer first asks several times while it stands still, and then once more in the background
/// (<see cref="IDataObjectAsyncCapability"/>): only that last question starts the download. The calls come from other threads.
/// </summary>
internal sealed class DraggedFiles : IDataObject, IDataObjectAsyncCapability
{
    private const short CfHdrop = 15;
    private const int NoSuchFormat = unchecked((int)0x80040064), NotSupported = unchecked((int)0x80040003), Failed = unchecked((int)0x80004005);

    private readonly Form _window;
    private readonly FileDrag _drag;
    private readonly string? _folder;
    private readonly string[] _paths;
    private readonly List<(FORMATETC Format, STGMEDIUM Medium)> _extra = new();
    private Task? _download;
    private volatile bool _asked;
    private volatile bool _async = true, _running, _started, _released, _inBackground;

    public DraggedFiles(Form window, FileDrag drag)
    {
        _window = window;
        _drag = drag;
        if (drag.IsLocal) _paths = drag.Items.Select(i => i.Path).ToArray();
        else
        {
            _folder = FileDrag.PlanFolder();
            _paths = drag.Items.Select(i => FileDrag.LocalPath(i, _folder)).ToArray();
        }
    }

    ~DraggedFiles()
    {
        foreach (var (_, medium) in _extra)
        {
            var copy = medium;
            ReleaseStgMedium(ref copy);
        }
    }

    /// <summary>The mouse button was released over another program.</summary>
    public bool Released => _released;

    /// <param name="inBackground">The program will start an operation in the background before it needs the files.</param>
    public void Release(bool inBackground)
    {
        _inBackground = inBackground;
        _released = true;
    }

    /// <summary>The drop is over: tells the user if Explorer passed the files on without waiting for them (to a program icon, for example).</summary>
    public void Finish()
    {
        if (_folder != null && _inBackground && _asked && !_started)
            _drag.Fail("This target cannot take files directly from a server. Drop them into a folder first.");
    }

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        if (IsFiles(format))
        {
            if (_released) _asked = true;
            if (_released && (_started || !_inBackground)) Download();
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = FileList(_paths) };
            return;
        }
        lock (_extra)
        {
            var at = IndexOf(format);
            if (at < 0) throw new COMException(null, NoSuchFormat);
            var source = _extra[at].Medium;
            Marshal.ThrowExceptionForHR(CopyStgMedium(ref source, out medium));
        }
    }

    private void Download()
    {
        if (_folder == null) return;
        lock (_paths) _download ??= Task.Run(() => _drag.DownloadAsync(_drag.Items, _folder));
        ((IAsyncResult)_download).AsyncWaitHandle.WaitOne();
        if (!_download.IsCompletedSuccessfully) throw new COMException(null, Failed);
    }

    private static bool IsFiles(FORMATETC format) => format.cfFormat == CfHdrop && (format.tymed & TYMED.TYMED_HGLOBAL) != 0;

    private int IndexOf(FORMATETC format) =>
        _extra.FindIndex(e => e.Format.cfFormat == format.cfFormat && e.Format.lindex == format.lindex && e.Format.dwAspect == format.dwAspect && (e.Format.tymed & format.tymed) != 0);

    /// <summary>A CF_HDROP block: DROPFILES header and the paths, each ended by a zero, one more zero at the end.</summary>
    private static IntPtr FileList(string[] paths)
    {
        const int header = 20;
        var text = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var handle = GlobalAlloc(GmemMoveable | GmemZeroInit, (nuint)(header + text.Length));
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        var memory = GlobalLock(handle);
        Marshal.WriteInt32(memory, 0, header);
        Marshal.WriteInt32(memory, 16, 1); // Unicode
        Marshal.Copy(text, 0, memory + header, text.Length);
        GlobalUnlock(handle);
        return handle;
    }

    public int QueryGetData(ref FORMATETC format)
    {
        lock (_extra) return IsFiles(format) || IndexOf(format) >= 0 ? 0 : NoSuchFormat;
    }

    /// <summary>Windows stores the picture under the mouse and similar things here.</summary>
    public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release)
    {
        STGMEDIUM stored;
        if (release) stored = medium;
        else Marshal.ThrowExceptionForHR(CopyStgMedium(ref medium, out stored));
        lock (_extra)
        {
            var at = IndexOf(format);
            if (at >= 0)
            {
                var old = _extra[at].Medium;
                ReleaseStgMedium(ref old);
                _extra.RemoveAt(at);
            }
            _extra.Add((format, stored));
        }
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
        var files = new FORMATETC { cfFormat = CfHdrop, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        FORMATETC[] formats;
        lock (_extra) formats = _extra.Select(e => e.Format).Prepend(files).ToArray();
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc((uint)formats.Length, formats, out var result));
        return result;
    }

    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException(null, NoSuchFormat);
    public int GetCanonicalFormatEtc(ref FORMATETC format, out FORMATETC result)
    {
        result = format;
        result.ptd = IntPtr.Zero;
        return 0x00040130; // DATA_S_SAMEFORMATETC
    }

    public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection)
    {
        connection = 0;
        return NotSupported;
    }

    public void DUnadvise(int connection) => throw new COMException(null, NotSupported);
    public int EnumDAdvise(out IEnumSTATDATA? result)
    {
        result = null;
        return NotSupported;
    }

    public void SetAsyncMode(int on) => _async = on != 0;
    public void GetAsyncMode(out int on) => on = _async ? 1 : 0;
    public void StartOperation(IBindCtx? reserved) => _running = _started = true;
    public void InOperation(out int running) => running = _running ? 1 : 0;
    public void EndOperation(int result, IBindCtx? reserved, uint effects) => _running = false;

    private const uint GmemMoveable = 0x2, GmemZeroInit = 0x40;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("urlmon.dll")]
    private static extern int CopyStgMedium(ref STGMEDIUM source, out STGMEDIUM copy);

    [DllImport("shell32.dll")]
    private static extern int SHCreateStdEnumFmtEtc(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] FORMATETC[] formats, out IEnumFORMATETC result);
}

[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int type, IntPtr task, int ticks, IntPtr info);
    [PreserveSig] int RetryRejectedCall(IntPtr task, int ticks, int type);
    [PreserveSig] int MessagePending(IntPtr task, int ticks, int type);
}

/// <summary>
/// A program that reads the files right in the drop keeps DoDragDrop waiting until they are downloaded. This lets the window
/// handle its messages in the meantime.
/// </summary>
internal sealed class KeepAnswering : IOleMessageFilter, IDisposable
{
    private readonly Func<bool> _dropped;
    private readonly IOleMessageFilter? _before;

    public KeepAnswering(Func<bool> dropped)
    {
        _dropped = dropped;
        CoRegisterMessageFilter(this, out _before);
    }

    public void Dispose() => CoRegisterMessageFilter(_before, out _);

    public int HandleInComingCall(int type, IntPtr task, int ticks, IntPtr info) => 0; // handled
    public int RetryRejectedCall(IntPtr task, int ticks, int type) => -1; // cancel

    public int MessagePending(IntPtr task, int ticks, int type)
    {
        if (!_dropped()) return 2; // wait, default processing
        Application.DoEvents();
        return 1; // wait, already processed
    }

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? filter, out IOleMessageFilter? before);
}

/// <summary>The picture under the mouse: a sheet of paper, with the number of files if there are several.</summary>
internal static class DragImage
{
    public static void Attach(IDataObject data, int count, float scale)
    {
        try
        {
            var size = (int)(48 * scale);
            using var bitmap = Draw(size, count);
            var image = new ShDragImage { Width = size, Height = size, OffsetX = size / 2, OffsetY = size / 2, Bitmap = bitmap.GetHbitmap(Color.FromArgb(0)), ColorKey = -1 };
            var helper = (IDragSourceHelper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("4657278A-411B-11D2-839A-00C04FD918D0"))!)!;
            if (helper.InitializeFromBitmap(ref image, data) < 0) DeleteObject(image.Bitmap);
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidCastException)
        {
            CrashLog.Write("No picture for the dragged files", ex);
        }
    }

    private static Bitmap Draw(int size, int count)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        float u = size / 48f;
        using var outline = new Pen(Color.FromArgb(120, 134, 156), 1.5f * u);
        void Sheet(float x, float y)
        {
            using var path = new GraphicsPath();
            path.AddPolygon(new PointF[] { new(x, y), new(x + 15 * u, y), new(x + 22 * u, y + 7 * u), new(x + 22 * u, y + 29 * u), new(x, y + 29 * u) });
            g.FillPath(Brushes.White, path);
            g.DrawPath(outline, path);
        }
        if (count > 1) Sheet(16 * u, 5 * u);
        Sheet(11 * u, 9 * u);
        if (count > 1)
        {
            using var blue = new SolidBrush(Color.FromArgb(26, 140, 255));
            using var font = new Font("Segoe UI", 11 * u, FontStyle.Bold, GraphicsUnit.Pixel);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            var badge = new RectangleF(24 * u, 26 * u, 20 * u, 20 * u);
            g.FillEllipse(blue, badge);
            g.DrawString(count > 99 ? "99+" : count.ToString(), font, Brushes.White, badge, center);
        }
        return bitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShDragImage
    {
        public int Width, Height, OffsetX, OffsetY;
        public IntPtr Bitmap;
        public int ColorKey;
    }

    [ComImport, Guid("DE5BF786-477A-11D2-839D-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDragSourceHelper
    {
        [PreserveSig] int InitializeFromBitmap(ref ShDragImage image, IDataObject data);
        [PreserveSig] int InitializeFromWindow(IntPtr window, ref Point point, IDataObject data);
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
