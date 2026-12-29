using MultiServerView.Core;
using MultiServerView.Core.Android;
using MultiServerView.Core.Mcp;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Host;

/// <summary>
/// Android devices for the AI tools (MCP): only hosts the user has switched on for that, every call appears in the logs, and the
/// connection is kept for a moment because the tools are usually called one after the other.
/// </summary>
internal sealed class AndroidService(VaultStore vault, Func<string, int, string, HostKeyTrust> check, JumpResolver jumps, HistoryStore history) : IDisposable
{
    private readonly McpConnectionPool<AdbConnection> _pool = new(TimeSpan.FromSeconds(90));

    public static void EnsureAiAccess(ServerEntry server)
    {
        if (server.Protocol == Protocol.Android && !server.AiAccess)
            throw new UnauthorizedAccessException($"AI tools are not allowed to use \"{server.Name}\". The user can allow it in MultiServerView: host details, \"Allow AI tools\".");
    }

    public async Task<T> RunAsync<T>(string serverId, string action, Func<AndroidDevice, Task<T>> work, CancellationToken ct)
    {
        var server = vault.FindResolved(serverId) ?? throw new KeyNotFoundException("Host not found.");
        if (server.Protocol != Protocol.Android) throw new InvalidOperationException($"\"{server.Name}\" is a {server.Protocol} host. This tool needs an Android host.");
        EnsureAiAccess(server);

        var hid = history.Begin(server, "mcp");
        try
        {
            var result = await _pool.ExecuteAsync(
                server.Id,
                token => AdbConnection.OpenAsync(Adb.Require(), server, jumps, check, token),
                c => c.IsAlive,
                c => work(c.Device),
                // only if nothing was run on the device: a tap or a command must not happen twice
                ex => ex is AdbException { NotSent: true },
                ct);
            history.End(hid, true, action);
            return result;
        }
        catch (Exception ex)
        {
            history.End(hid, false, $"{action} — {LogSecrets.Hide(ex.Message)}");
            throw;
        }
    }

    /// <summary>
    /// Runs an action on an open live screen (screen_* tools). A screen may also have been opened by the user, so the switch of the host
    /// counts for every single action. serverId is null for the screens of other hosts (RDP, VNC).
    /// </summary>
    public async Task<T> OnScreenAsync<T>(string? serverId, string action, Func<Task<T>> work)
    {
        if (serverId == null) return await work();
        var server = vault.Find(serverId) ?? throw new KeyNotFoundException("Host not found.");
        EnsureAiAccess(server);
        var hid = history.Begin(server, "mcp");
        try
        {
            var result = await work();
            history.End(hid, true, action);
            return result;
        }
        catch (Exception ex)
        {
            history.End(hid, false, $"{action} — {LogSecrets.Hide(ex.Message)}");
            throw;
        }
    }

    public void Invalidate() => _pool.Clear();
    public void Dispose() => _pool.Dispose();
}
