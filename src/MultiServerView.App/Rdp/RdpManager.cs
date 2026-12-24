using System.ComponentModel;
using System.Diagnostics;
using MultiServerView.Core;
using MultiServerView.Core.Net;
using MultiServerView.Host;

namespace MultiServerView.App.Rdp;

/// <summary>
/// Hosts the native Microsoft RDP control (mstscax, the same ActiveX as in mstsc and mRemoteNG)
/// as a child control in the main window - exactly above the area the UI reserves for the session.
/// Everything here runs on the UI thread; the bridge calls from background threads, hence Invoke.
///
/// The control is addressed via late binding (dynamic). This way the project needs no
/// generated interop assemblies (aximp), and a missing feature (e.g. an older Windows version)
/// does not crash but is skipped.
/// </summary>
internal sealed class RdpManager : IRdpController, IDisposable
{
    private readonly Control _owner;
    private readonly Action<object> _emit;
    private readonly Func<AppSettings> _settings;
    private readonly Dictionary<string, RdpSession> _sessions = new();
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 500 };
    /// <summary>Closed by the user but still trying to connect: invisible, freed when the attempt is over (see CloseCore).</summary>
    private readonly List<RdpSession> _closing = new();
    private bool _suspended;

    /// <summary>Measurements of the last close (for the self-test).</summary>
    public string LastCloseTimings { get; private set; } = "";

    public RdpManager(Control owner, Action<object> emit, Func<AppSettings> settings)
    {
        _owner = owner;
        _emit = emit;
        _settings = settings;
        _poll.Tick += (_, _) => Poll();
        _poll.Start();
    }

    private sealed class RdpSession
    {
        public required string Id { get; init; }
        public required RdpAxHost Host { get; init; }
        public required dynamic Ocx { get; init; }
        public bool WantVisible { get; set; }
        public int LastState { get; set; } = -1;
        public bool SawActive { get; set; }
        public bool FullScreen { get; set; }
        public Size BoxSize { get; set; }
        public DateTime Started { get; } = DateTime.UtcNow;
        public Size LastRequestedSize { get; set; }
        public System.Windows.Forms.Timer? ResizeTimer { get; set; }
    }

    private volatile bool _disposed;

    private void OnUi(Action action)
    {
        if (_disposed || _owner.IsDisposed || !_owner.IsHandleCreated) return;
        if (_owner.InvokeRequired) _owner.Invoke(action);
        else action();
    }

    // ------------------------------------------------------------------ IRdpController (thread-safe)

    public void Open(string sessionId, ServerEntry server, Rectangle bounds) =>
        OnUi(() => OpenCore(sessionId, server, bounds));

    public void Layout(string sessionId, Rectangle bounds, bool visible, Rectangle cutout = default) =>
        OnUi(() => LayoutCore(sessionId, bounds, visible, cutout));

    public void FullScreen(string sessionId) =>
        OnUi(() =>
        {
            var s = Connected(sessionId);
            s.Ocx.FullScreen = !s.FullScreen;
            s.Host.Focus();
            CheckFullScreen(s);
        });

    public void SendKeys(string sessionId, string combo)
    {
        var events = RdpKeys.Combo(combo);
        OnUi(() => Send(Connected(sessionId), events));
    }

    public async Task<int> TypeTextAsync(string sessionId, string text)
    {
        var skipped = 0;
        foreach (var c in text)
        {
            if (c == '\r') continue;
            OnUi(() =>
            {
                var keys = KeyboardText.Keys(c);
                if (keys == null) skipped++;
                else Send(Connected(sessionId), keys);
            });
            await Task.Delay(8);
        }
        return skipped;
    }

    private RdpSession Connected(string id)
    {
        if (_sessions.TryGetValue(id, out var s) && s.LastState == 1) return s;
        throw new InvalidOperationException("The RDP session is not connected.");
    }

    public static int Variant; public static string Diag = "";
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder b, int n);
    private delegate bool Cb(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr h, Cb cb, IntPtr l);
    private static string Cls(IntPtr h) { var b = new System.Text.StringBuilder(99); GetClassName(h, b, 99); return h + ":" + b; }
    private static IntPtr FindInput(IntPtr root) { var r = IntPtr.Zero; EnumChildWindows(root, (h, _) => { if (Cls(h).EndsWith(":IHWindowClass")) r = h; return true; }, IntPtr.Zero); return r; }
    private static void Send(RdpSession s, IReadOnlyList<RdpKeyEvent> events)
    {
        // The control only passes on keys while it has the keyboard focus
        if (!s.Host.ContainsFocus) s.Host.Focus();
        if (Variant > 0) { SetFocus(FindInput(s.Host.Handle)); }
        Diag = $"v{Variant} contains={s.Host.ContainsFocus} focus={Cls(GetFocus())} fg={Cls(GetForegroundWindow())} input={Cls(FindInput(s.Host.Handle))}";
        if (Variant == 2) { ((IMsRdpClientNonScriptable)s.Ocx).SendKeys(events.Count, events.Select(e => e.Up).ToArray(), events.Select(e => e.Key.ScanCode | (e.Key.Extended ? 0x100 : 0)).ToArray()); return; }
        ((IMsRdpClientNonScriptable)s.Ocx).SendKeys(events.Count, events.Select(e => e.Up).ToArray(), events.Select(e => e.KeyData).ToArray());
    }

    public void Close(string sessionId) =>
        OnUi(() => CloseCore(sessionId));

    public void CloseAll() =>
        OnUi(() =>
        {
            foreach (var id in _sessions.Keys.ToList()) CloseCore(id);
        });

    public void SetSuspended(bool suspended) =>
        OnUi(() =>
        {
            _suspended = suspended;
            foreach (var s in _sessions.Values) s.Host.Visible = s.WantVisible && !_suspended;
        });

    // ------------------------------------------------------------------ UI-Thread

    private void OpenCore(string id, ServerEntry server, Rectangle bounds)
    {
        CloseCore(id); // reconnect with the same id

        RdpAxHost host;
        dynamic ocx;
        try
        {
            host = new RdpAxHost();
            ((ISupportInitialize)host).BeginInit();
            host.Bounds = bounds;
            _owner.Controls.Add(host);
            ((ISupportInitialize)host).EndInit();
            host.CreateControl();
            ocx = host.GetOcx() ?? throw new InvalidOperationException("The RDP control could not be created.");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
                                       or System.ComponentModel.InvalidAsynchronousStateException
                                       or System.Windows.Forms.AxHost.InvalidActiveXStateException)
        {
            throw new InvalidOperationException(
                "The Windows RDP control (mstscax) is not available. " +
                "You can use \"Open in Windows RDP\" (mstsc) instead.", ex);
        }

        var session = new RdpSession { Id = id, Host = host, Ocx = ocx, WantVisible = true };
        _sessions[id] = session;

        Configure(ocx, server, bounds.Size, _settings());
        host.Visible = !_suspended;
        host.BringToFront();

        _emit(new { @event = "rdp.status", sessionId = id, state = "connecting", message = "" });
        try
        {
            ocx.Connect();
        }
        catch (Exception ex)
        {
            CloseCore(id);
            throw new InvalidOperationException("The RDP connection could not be started: " + ex.Message, ex);
        }
        host.Focus();
    }

    private static void Configure(dynamic ocx, ServerEntry server, Size size, AppSettings settings)
    {
        Try(() => ocx.Server = server.Host);

        // "DOMAIN\user" or "user@domain" -> set the domain separately
        var user = server.Username ?? "";
        var domain = "";
        var slash = user.IndexOf('\\');
        if (slash > 0)
        {
            domain = user[..slash];
            user = user[(slash + 1)..];
        }
        Try(() => ocx.UserName = user);
        if (domain.Length > 0) Try(() => ocx.Domain = domain);

        Try(() => ocx.DesktopWidth = size.Width);
        Try(() => ocx.DesktopHeight = size.Height);
        Try(() => ocx.ColorDepth = settings.RdpColorDepth);
        Try(() => ocx.AdvancedSettings9.RDPPort = server.Port > 0 ? server.Port : 3389);
        Try(() => ocx.AdvancedSettings9.SmartSizing = true);
        Try(() => ocx.AdvancedSettings9.EnableCredSspSupport = true);
        Try(() => ocx.AdvancedSettings9.RedirectClipboard = settings.RdpClipboard);
        Try(() => ocx.AdvancedSettings9.RedirectDrives = settings.RdpDrives);
        Try(() => ocx.AdvancedSettings9.AuthenticationLevel = settings.RdpWarnOnCertificate ? 2u : 0u);
        Try(() => ocx.AdvancedSettings9.PerformanceFlags = 0x0); // full quality (background, animations, ...)
        Try(() => ocx.AdvancedSettings9.BitmapPeristence = 1);
        Try(() => ocx.AdvancedSettings9.DisplayConnectionBar = true);
        Try(() => ocx.AdvancedSettings9.PinConnectionBar = false);
        Try(() => ocx.AdvancedSettings9.ConnectionBarShowMinimizeButton = false);

        // Password: can only be set via the non-scriptable interface (never as a plain-text property).
        if (!string.IsNullOrEmpty(server.Password))
        {
            Try(() =>
            {
                var ns = (IMsTscNonScriptable)ocx;
                ns.ClearTextPassword = server.Password;
            });
        }
    }

    private void LayoutCore(string id, Rectangle bounds, bool visible, Rectangle cutout)
    {
        if (!_sessions.TryGetValue(id, out var s)) return;

        s.WantVisible = visible;
        if (visible)
        {
            s.BoxSize = bounds.Size;
            if (s.FullScreen) return;
            s.Host.Bounds = bounds;
            SetCutout(s.Host, bounds, cutout);
            s.Host.Visible = !_suspended;
            s.Host.BringToFront();
            if (_settings().RdpDynamicResize) QueueResolutionUpdate(s, bounds.Size);
        }
        else
        {
            s.Host.Visible = false;
        }
    }

    /// <summary>Leaves a hole in the control where the UI shows a menu; the rest of the remote screen stays visible.</summary>
    private static void SetCutout(Control host, Rectangle bounds, Rectangle cutout)
    {
        var old = host.Region;
        cutout.Intersect(bounds);
        if (cutout.IsEmpty)
        {
            if (old == null) return;
            host.Region = null;
        }
        else
        {
            var region = new Region(new Rectangle(Point.Empty, bounds.Size));
            cutout.Offset(-bounds.X, -bounds.Y);
            region.Exclude(cutout);
            host.Region = region;
        }
        old?.Dispose();
    }

    /// <summary>Full screen is also left with the bar of the control or Ctrl+Alt+Break, so its state is read from the control.</summary>
    private void CheckFullScreen(RdpSession s)
    {
        var now = false;
        Try(() => now = Convert.ToBoolean(s.Ocx.FullScreen));
        if (now == s.FullScreen) return;
        s.FullScreen = now;
        if (_settings().RdpDynamicResize) QueueResolutionUpdate(s, now ? Screen.FromControl(_owner).Bounds.Size : s.BoxSize);
        _emit(new { @event = "rdp.fullscreen", sessionId = s.Id, active = now });
    }

    /// <summary>Adjusts the resolution of the remote session to the window size (only once dragging has stopped).</summary>
    private void QueueResolutionUpdate(RdpSession s, Size size)
    {
        if (size == s.LastRequestedSize || size.Width < 200 || size.Height < 150) return;
        s.LastRequestedSize = size;

        s.ResizeTimer?.Stop();
        s.ResizeTimer?.Dispose();
        var timer = new System.Windows.Forms.Timer { Interval = 450 };
        s.ResizeTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            if (!_sessions.ContainsKey(s.Id)) return;
            // Only works with a connected session and servers from Windows 8.1; otherwise it stays with SmartSizing (scaled).
            Try(() =>
            {
                if (Convert.ToInt32(s.Ocx.Connected) == 1)
                    s.Ocx.UpdateSessionDisplaySettings((uint)size.Width, (uint)size.Height, 0u, 0u, 0u, 100u, 100u);
            });
        };
        timer.Start();
    }

    private void CloseCore(string id, bool disconnect = true)
    {
        if (!_sessions.Remove(id, out var s)) return;
        s.ResizeTimer?.Stop();
        s.ResizeTimer?.Dispose();
        // A control that still tries to connect to a server that does not answer (VM off, wrong address) cannot be closed:
        // Disconnect() and Dispose() wait until the attempt gives up, tens of seconds, and the caller (closing a tab, locking
        // the vault) waits with it. So it only disappears from the screen now and is freed by Poll() when the attempt is over.
        if (!_disposed && IsConnecting(s))
        {
            s.Host.Visible = false;
            _closing.Add(s);
            return;
        }
        FinishClose(s, disconnect);
    }

    private static bool IsConnecting(RdpSession s)
    {
        try { return Convert.ToInt32(s.Ocx.Connected) == 2; }
        catch { return false; }
    }

    private void FinishClose(RdpSession s, bool disconnect)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (s.FullScreen) Try(() => s.Ocx.FullScreen = false);
        if (disconnect) Try(() => { if (Convert.ToInt32(s.Ocx.Connected) != 0) s.Ocx.Disconnect(); });
        var tDisconnect = sw.ElapsedMilliseconds;
        s.Host.Visible = false;
        _owner.Controls.Remove(s.Host);
        s.Host.Dispose();
        LastCloseTimings = $"Disconnect {tDisconnect} ms, release {sw.ElapsedMilliseconds - tDisconnect} ms";
    }

    private void Poll()
    {
        foreach (var s in _closing.ToList())
        {
            if (IsConnecting(s)) continue;
            _closing.Remove(s);
            FinishClose(s, disconnect: true);
        }

        foreach (var s in _sessions.Values.ToList())
        {
            int state;
            try { state = Convert.ToInt32(s.Ocx.Connected); }
            catch { state = 0; }

            if (state == 0 && s.FullScreen) Try(() => s.Ocx.FullScreen = false);
            CheckFullScreen(s);
            if (state == s.LastState) continue;
            if (state != 0) s.SawActive = true;

            // Before the first connection attempt Connected is briefly 0 - that is not a disconnect yet.
            if (state == 0 && !s.SawActive && (DateTime.UtcNow - s.Started).TotalSeconds < 4) continue;

            s.LastState = state;
            _emit(new
            {
                @event = "rdp.status",
                sessionId = s.Id,
                state = state switch { 1 => "connected", 2 => "connecting", _ => "disconnected" },
                message = state == 0 ? "Connection closed or failed." : ""
            });
        }
    }

    private static void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                       or InvalidCastException or NotSupportedException or ArgumentException)
        {
            Debug.WriteLine("RDP: setting skipped: " + ex.Message);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _poll.Stop();
        _poll.Dispose();
        // Do not disconnect cleanly on exit: Disconnect() can block on a session that is still connecting.
        foreach (var id in _sessions.Keys.ToList()) CloseCore(id, disconnect: false);
    }
}
