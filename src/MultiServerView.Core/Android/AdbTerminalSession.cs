using MultiServerView.Core.Local;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Core.Android;

/// <summary>The shell of an Android device in the terminal of the UI: "adb shell" in a real terminal of this PC.</summary>
public sealed class AdbTerminalSession : ITerminalSession
{
    private readonly ServerEntry _server;
    private readonly Func<string, int, string, HostKeyTrust> _check;
    private readonly JumpResolver? _jumps;
    private readonly object _gate = new();
    private AdbConnection? _connection;
    private LocalTerminalSession? _terminal;
    private bool _disposed;

    public event Action<byte[]>? Data;
    public event Action<string?>? Closed;
    public event Action<string>? Info { add { } remove { } }

    public AdbTerminalSession(ServerEntry server, Func<string, int, string, HostKeyTrust> check, JumpResolver? jumps)
    {
        _server = server;
        _check = check;
        _jumps = jumps;
    }

    public async Task ConnectAsync(uint columns, uint rows, CancellationToken ct = default)
    {
        var adb = Adb.Require();
        var connection = await AdbConnection.OpenAsync(adb, _server, _jumps, _check, ct);
        // the serial number was checked by AdbAddress: no spaces, no quotes
        var terminal = new LocalTerminalSession(new LocalShell("adb", "adb", adb.Path, $"-s {connection.Device.Serial} shell"));
        terminal.Data += bytes => Data?.Invoke(bytes);
        terminal.Closed += reason => Closed?.Invoke(reason);
        lock (_gate)
        {
            if (_disposed)
            {
                connection.Dispose();
                throw new OperationCanceledException();
            }
            _connection = connection;
            _terminal = terminal;
        }
        await terminal.ConnectAsync(columns, rows, ct);
    }

    public void Write(byte[] data) => _terminal?.Write(data);
    public void Resize(uint columns, uint rows) => _terminal?.Resize(columns, rows);
    public Task<string?> RunCommandAsync(string command, TimeSpan timeout) => Task.FromResult<string?>(null);
    public Task<string> DetectOsAsync() => Task.FromResult("");

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _terminal?.Dispose();
        _connection?.Dispose();
    }
}
