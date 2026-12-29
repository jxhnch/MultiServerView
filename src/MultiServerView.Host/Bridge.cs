using System.Collections.Concurrent;
using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Update;
using MultiServerView.Core.Sftp;
using MultiServerView.Core.Ssh;
using MultiServerView.Core.Sync;
using MultiServerView.Core.Vnc;

namespace MultiServerView.Host;

/// <summary>
/// Receives messages from the UI ({ id, method, params }) and answers with { id, result } or { id, error }.
/// In addition the bridge sends events to the UI ({ event, ... }): ssh.data, ssh.closed, rdp.status, sync.status, vault.changed.
/// The method names are identical to ui/src/bridge.ts.
/// </summary>
public sealed partial class Bridge : IDisposable
{
    private readonly VaultStore _vault;
    private readonly SourceService _source;
    private readonly AutoSync _auto;
    private readonly IRdpController _rdp;
    private readonly Action<object> _emit;
    /// <summary>Web tabs that are being opened right now (session id -> this attempt).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _webOpening = new();
    private readonly HistoryStore _history;
    private readonly AppSettingsStore _settings;
    private readonly IHostPlatform _platform;
    private readonly ConcurrentDictionary<string, JumpTunnel> _tunnels = new();
    private RdpWebProxy? _rdpWeb;
    private readonly ConcurrentDictionary<string, SshPump> _ssh = new();
    private readonly ConcurrentDictionary<string, SftpSession> _sftp = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _transfers = new();
    private readonly ConcurrentDictionary<string, string> _historyIds = new();
    private readonly ConcurrentDictionary<string, string> _sshHistory = new(); // SSH session id -> history entry
    private readonly PortForwardManager _forwards = new();
    private readonly WebSocketTcpProxy _vncProxy = new();
    private readonly WebProxyHub _web;
    private readonly McpService _mcp;
    private readonly List<Action<object>> _eventTaps = new();
    private readonly ScreenHub _screens;
    private (UpdateInfo Info, DateTimeOffset At)? _cachedUpdate;
    private readonly InstalledVersion? _installedVersion;
    private readonly OpenTabsStore? _openTabs;
    private readonly DeviceUnlock _deviceUnlock;

    public Bridge(VaultStore vault, SourceService source, HistoryStore history, AppSettingsStore settings, IRdpController rdp, Action<object> emit, IHostPlatform platform, InstalledVersion? installedVersion = null, OpenTabsStore? openTabs = null, DeviceUnlock? deviceUnlock = null)
    {
        _openTabs = openTabs;
        _deviceUnlock = deviceUnlock ?? new DeviceUnlock(vault, null, platform.Secrets, "");
        _installedVersion = installedVersion;
        _platform = platform;
        _vault = vault;
        _history = history;
        _settings = settings;
        _forwards.StatusChanged += (id, running, error) =>
            emit(new { @event = "forward.status", ruleId = id, running, error });
        _source = source;
        _rdp = rdp;
        // Events go to the UI and to the MCP tools (terminal output).
        _emit = e =>
        {
            Action<object>[] taps;
            lock (_eventTaps) taps = _eventTaps.ToArray();
            foreach (var tap in taps) { try { tap(e); } catch (Exception) { /* a tap must never break the UI */ } }
            emit(e);
        };
        _web = new WebProxyHub(CheckHost);
        _auto = new AutoSync(vault, source, emit);
        _screens = new ScreenHub(emit);
        _confirm = new ConfirmHub(emit);
        // Changes made by AI tools must show up in the window right away.
        async Task<object?> ForMcp(string method, JsonElement p)
        {
            var result = await DispatchAsync(method, p);
            if (!method.EndsWith(".list", StringComparison.Ordinal) && method.Split('.')[0] is "servers" or "keys" or "snippets" or "identities" or "forwards" or "knownhosts" or "history" or "groups")
                _emit(new { @event = "vault.changed" });
            return result;
        }
        _android = new AndroidService(vault, CheckHost, Jumps, history);
        var tools = new McpAppTools(vault, ForMcp, tap => { lock (_eventTaps) _eventTaps.Add(tap); }, _screens,
            () => _mcp!.IsReadOnly, ws => _mcp!.IsWorkspaceAllowed(ws), () => _mcp!.IsWorkspaceLimited, history,
            () => _mcp!.AllowsLocalFiles, (key, title, message) => _confirm.AskAsync(key, title, message, "Allow"),
            _android, id => _androidScreens.TryGetValue(id, out var s) ? s.ServerId : null);
        _mcp = new McpService(vault, CheckHost, Jumps, tools, history, () => emit(new { @event = "mcp.activity" }),
            () => { tools.CloseAllTerminals(); _android.Invalidate(); }, _android);
        _mcp.Apply(settings.Current);
        PrivateTemp.Clean("edit", TimeSpan.FromDays(7));
        PrivateTemp.Clean("drag", TimeSpan.FromDays(1));
    }

    /// <summary>Resolves jump hosts (including credentials from identities and keys) for connection chains.</summary>
    private (ServerEntry Server, KeyEntry? Key)? Jumps(string id)
    {
        var s = _vault.FindResolved(id);
        return s == null ? null : (s, s.Auth == AuthMethod.Key ? _vault.FindKey(s.KeyId) : null);
    }

    private readonly ConfirmHub _confirm;

    /// <summary>For self-tests and tests that have no window to answer: decides instead of the person.</summary>
    public Func<string, bool>? ConfirmWithoutWindow { set => _confirm.WithoutWindow = value; }

    private HostKeyTrust CheckHost(string host, int port, string fp)
    {
        var trust = _vault.PeekHostKey(host, port, fp);
        if (trust != HostKeyTrust.Unconfirmed) return trust;
        var id = VaultStore.HostKeyId(host, port);
        var asked = _confirm.AskAsync(id, "Unknown server",
            $"You are connecting to {id} for the first time.\n\nFingerprint: {fp}\n\nOnly trust it if this is the server you expect.", "Trust server",
            () => { _vault.CheckHostKey(host, port, fp); _emit(new { @event = "vault.changed" }); });
        return asked.IsCompletedSuccessfully && asked.Result ? HostKeyTrust.NewlyTrusted : HostKeyTrust.Unconfirmed;
    }

    private async Task<bool> HostConfirmedAsync(string error)
    {
        const string prefix = "Unknown server ";
        var start = error.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) return false;
        start += prefix.Length;
        var end = error.IndexOf(": confirm", start, StringComparison.Ordinal);
        if (end < 0) return false;
        var id = error[start..end];
        if (_confirm.Open(id) is { } open) return await open;
        return _vault.IsUnlocked && _vault.ListKnownHosts().Any(k => k.Key == id);
    }

    /// <summary>Opens a jump tunnel for RDP/VNC if needed and returns the target that is actually to be connected.</summary>
    private async Task<ServerEntry> TunnelFor(string sessionId, ServerEntry server)
    {
        var tunnel = await JumpTunnel.OpenAsync(server, Jumps, CheckHost);
        if (tunnel == null) return server;
        if (_tunnels.TryRemove(sessionId, out var old)) old.Dispose();
        _tunnels[sessionId] = tunnel;
        var effective = server.Clone();
        effective.Host = tunnel.Host;
        effective.Port = tunnel.Port;
        return effective;
    }

    private void CloseTunnel(string sessionId)
    {
        if (_tunnels.TryRemove(sessionId, out var t)) t.Dispose();
    }

    private readonly ConcurrentDictionary<long, (string Method, DateTime Started)> _busy = new();
    private long _busySeq;

    /// <summary>The calls that are running right now ("ssh.open (12s), sftp.download (3s)"): for the log when the window hangs.</summary>
    public string DescribeBusy()
    {
        var now = DateTime.UtcNow;
        var list = _busy.Values.OrderBy(b => b.Started).Select(b => $"{b.Method} ({(now - b.Started).TotalSeconds:0}s)").ToList();
        return list.Count == 0 ? "no bridge call is running" : "running bridge calls: " + string.Join(", ", list);
    }

    public async Task<string> HandleAsync(string requestJson)
    {
        var id = 0;
        long ticket = 0;
        try
        {
            using var doc = JsonDocument.Parse(requestJson);
            var root = doc.RootElement;
            id = root.GetProperty("id").GetInt32();
            var method = root.GetProperty("method").GetString() ?? "";
            var p = root.TryGetProperty("params", out var pp) ? pp : default;

            // typing and resizing take no time and are very frequent: not worth listing
            if (method is not ("ssh.input" or "ssh.resize" or "vault.status"))
            {
                ticket = Interlocked.Increment(ref _busySeq);
                _busy[ticket] = (method, DateTime.UtcNow);
            }
            object? result;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    result = await DispatchAsync(method, p);
                    break;
                }
                catch (Exception ex) when (attempt < 6)
                {
                    if (!await HostConfirmedAsync(Friendly(ex))) throw;
                }
            }
            return JsonSerializer.Serialize(new { id, result }, Json.Options);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { id, error = Friendly(ex) }, Json.Options);
        }
        finally
        {
            if (ticket != 0) _busy.TryRemove(ticket, out _);
        }
    }

    /// <summary>The part before the dot decides which file answers: Bridge.Vault.cs, Bridge.Hosts.cs and so on.</summary>
    private Task<object?> DispatchAsync(string method, JsonElement p) =>
        method.Split('.')[0] switch
        {
            "vault" or "source" => VaultAsync(method, p),
            "servers" or "hosts" or "host" or "groups" or "workspaces" or "import" or "teamviewer" or "tailscale" => HostsAsync(method, p),
            "keys" or "identities" or "snippets" => CredentialsAsync(method, p),
            "ssh" or "shell" or "serial" => TerminalAsync(method, p),
            "vnc" or "web" or "rdp" => ScreensAsync(method, p),
            "android" or "scrcpy" => AndroidAsync(method, p),
            "sftp" or "local" => FilesAsync(method, p),
            "forwards" or "knownhosts" or "history" => NetworkAsync(method, p),
            "confirm" or "settings" or "app" or "mcp" or "update" or "dialog" or "window" => AppAsync(method, p),
            "vmware" or "proxmox" or "vms" => MachinesAsync(method, p),
            _ => throw UnknownMethod(method)
        };

    private static InvalidOperationException UnknownMethod(string method) => new($"Unknown method: {method}");

    private static List<string> Strings(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList()
            : throw new ArgumentException($"Missing parameter: {name}");

    /// <summary>Closes every active session, proxy, tunnel, browser tab, RDP control, forward, transfer, MCP connection, and drag temp folder.</summary>
    private void CloseAllVaultSessions()
    {
        foreach (var t in _transfers.Values)
            try { t.Cancel(); } catch (ObjectDisposedException) { /* already completed */ }
        CloseAllSessions();
        foreach (var sid in _sftp.Keys.ToList()) CloseSftp(sid);
        _webOpening.Clear();
        _platform.Browser?.CloseAll();
        _web.CloseAll();
        _rdp.CloseAll();
        _rdpWeb?.CloseAll();
        _vncProxy.CloseAll();
        foreach (var id in _androidScreens.Keys.ToList()) CloseAndroidScreen(id);
        foreach (var tid in _tunnels.Keys.ToList()) CloseTunnel(tid);
        _forwards.StopAll();
        _mcp.InvalidateConnections();
        _confirm.DenyAll();
        PrivateTemp.RemoveOwn("drag");
    }

    /// <summary>The vault file was replaced (and is locked): close everything that used the old content.</summary>
    private void CloseEverythingForReplacedVault() => CloseAllVaultSessions();

    private static string Str(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : throw new ArgumentException($"Missing parameter: {name}");

    private static string Opt(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    private static int Int(JsonElement p, string name, int fallback) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? (int)Math.Round(v.GetDouble())
            : fallback;

    private static long Long(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    private static bool Bool(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static string Friendly(Exception ex) => ex switch
    {
        WrongPasswordException => "Wrong password.",
        SshConnectException or SyncException => ex.Message,
        Renci.SshNet.Common.SftpPathNotFoundException => "Path not found.",
        Renci.SshNet.Common.SftpPermissionDeniedException => "Permission denied.",
        OperationCanceledException => "Cancelled.",
        Renci.SshNet.Common.SshException or IOException or UnauthorizedAccessException => ex.Message,
        ArgumentException or InvalidOperationException or KeyNotFoundException => ex.Message,
        System.Security.Cryptography.CryptographicException => "The vault file is invalid or damaged.",
        _ => "Unexpected error: " + ex.Message
    };

    public void Dispose()
    {
        _auto.Dispose();
        _mcp.Dispose();
        _android.Dispose();
        _forwards.Dispose();
        CloseAllVaultSessions();
        Task.WaitAll(_closingEdits.Keys.ToArray(), TimeSpan.FromSeconds(10));
        _vncProxy.Dispose();
        _web.Dispose();
        _rdpWeb?.Dispose();
    }
}
