using MultiServerView.Core.Ssh;

namespace MultiServerView.Core.Android;

/// <summary>
/// The way to one saved Android host: opens the jump tunnel if there is one, connects adb to a network device and makes sure the
/// device accepts this PC. Without a tunnel the device stays connected in adb afterwards, as other programs may use it too.
/// </summary>
public sealed class AdbConnection : IDisposable
{
    private readonly IAdb _adb;
    private readonly JumpTunnel? _tunnel;
    private int _disposed;

    private AdbConnection(IAdb adb, string serial, JumpTunnel? tunnel)
    {
        _adb = adb;
        _tunnel = tunnel;
        Device = new AndroidDevice(adb, serial);
    }

    public AndroidDevice Device { get; }

    public bool IsAlive => _disposed == 0 && (_tunnel == null || _tunnel.IsConnected);

    public static async Task<AdbConnection> OpenAsync(IAdb adb, ServerEntry server, JumpResolver? jumps,
        Func<string, int, string, HostKeyTrust> check, CancellationToken ct = default)
    {
        var address = AdbAddress.Parse(server.Host, server.Port);
        JumpTunnel? tunnel = null;
        if (server.JumpHostId.Length > 0)
        {
            if (!address.IsNetwork) throw new AdbException("A USB device cannot be reached through a jump host. Enter the address and port of the device.", notSent: true);
            var target = server.Clone();
            target.Host = address.Host;
            target.Port = address.Port;
            tunnel = await JumpTunnel.OpenAsync(target, jumps, check, ct);
        }
        var serial = tunnel != null ? $"{tunnel.Host}:{tunnel.Port}" : address.Serial;
        var connection = new AdbConnection(adb, serial, tunnel);
        try
        {
            await adb.StartServerAsync(ct);
            if (address.IsNetwork) await ConnectAsync(adb, serial, ct);
            await WaitUntilReadyAsync(adb, serial, address.IsNetwork, ct);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static async Task ConnectAsync(IAdb adb, string serial, CancellationToken ct)
    {
        var r = await adb.RunAsync(["connect", serial], TimeSpan.FromSeconds(20), ct);
        // "failed to connect" comes with exit code 0 or 1, depending on the version
        if (r.TimedOut || !r.Text.Contains("connected to", StringComparison.OrdinalIgnoreCase))
            throw new AdbException($"No connection to {serial}" + (r.TimedOut ? " (timeout)." : $": {Adb.FirstLine(r.Text + "\n" + r.Error, "no answer")}.") +
                                   " Is wireless debugging switched on, is this PC paired, and is the port still the same?", notSent: true);
    }

    private static async Task WaitUntilReadyAsync(IAdb adb, string serial, bool network, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var r = await adb.RunAsync(["-s", serial, "get-state"], TimeSpan.FromSeconds(10), ct);
            if (r.ExitCode == 0 && r.Text.Trim() == "device") return;
            var problem = r.TimedOut ? "timeout" : Adb.FirstLine(r.Error + "\n" + r.Text, "unknown state");
            if (problem.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
                throw new AdbException("The device does not accept this PC yet. Unlock it and confirm \"Allow USB debugging\", then try again.", notSent: true);
            if (problem.Contains("not found", StringComparison.OrdinalIgnoreCase) && !network)
                throw new AdbException($"No device with the serial number {serial} is connected. Is USB debugging switched on?", notSent: true);
            if (attempt >= 4) throw new AdbException($"The device {serial} is not ready: {problem}.", notSent: true);
            if (attempt == 1 && network && problem.Contains("offline", StringComparison.OrdinalIgnoreCase))
            {
                // a dead entry of an earlier connection: adb says "already connected" but nothing answers
                await adb.RunAsync(["disconnect", serial], TimeSpan.FromSeconds(5), ct);
                await ConnectAsync(adb, serial, ct);
            }
            await Task.Delay(500, ct);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 || _tunnel == null) return;
        // The local port of the tunnel is gone afterwards: take it out of the device list of adb, too.
        _ = Task.Run(async () =>
        {
            try { await _adb.RunAsync(["disconnect", Device.Serial], TimeSpan.FromSeconds(5)); }
            catch (Exception) { /* does not matter during cleanup */ }
            _tunnel.Dispose();
        });
    }
}
