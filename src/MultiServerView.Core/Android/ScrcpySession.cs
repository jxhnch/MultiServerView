using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Core.Android;

/// <summary>
/// The live screen of an Android device: starts the server part of scrcpy on the device (see Android/scrcpy/README.md) and connects
/// to its two sockets. The interface decodes the video and writes the control messages itself (ui/src/scrcpy.ts).
/// </summary>
public sealed class ScrcpySession : IDisposable
{
    public const string Version = "5.2";
    public const string ServerSha256 = "24c077cb675b72adfa759e9d46a561585201a999fba172e196de85c71aae7e56";
    /// <summary>Longest side of the picture: enough for the text of a phone, and hardware decoders everywhere can handle it.</summary>
    private const int MaxSize = 1920;

    private readonly AdbConnection _connection;
    private readonly CancellationTokenSource _stop = new();
    private Task<AdbResult> _server = Task.FromResult(new AdbResult(0, [], ""));
    private Socket? _video;
    private Socket? _control;
    private int _disposed;

    private ScrcpySession(AdbConnection connection) => _connection = connection;

    /// <summary>Reads the video, writes control messages.</summary>
    public Stream Stream { get; private set; } = System.IO.Stream.Null;

    public static async Task<ScrcpySession> OpenAsync(IAdb adb, ServerEntry server, JumpResolver? jumps,
        Func<string, int, string, HostKeyTrust> check, CancellationToken ct = default)
    {
        var session = new ScrcpySession(await AdbConnection.OpenAsync(adb, server, jumps, check, ct));
        try
        {
            await session.StartAsync(adb, ct);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public static byte[] ServerFile()
    {
        using var resource = typeof(ScrcpySession).Assembly.GetManifestResourceStream("scrcpy-server")!;
        using var copy = new MemoryStream();
        resource.CopyTo(copy);
        return copy.ToArray();
    }

    internal static string ServerCommand(string remoteFile, string id) =>
        $"CLASSPATH={remoteFile} app_process / com.genymobile.scrcpy.Server {Version} scid={id} log_level=warn " +
        $"tunnel_forward=true audio=false clipboard_autosync=false send_device_meta=false max_size={MaxSize} max_fps=60";

    private async Task StartAsync(IAdb adb, CancellationToken ct)
    {
        var serial = _connection.Device.Serial;
        var id = (RandomNumberGenerator.GetInt32(int.MaxValue)).ToString("x8");
        // a name of its own: the server deletes its file at the end, and another session may still be starting with it
        var remoteFile = $"/data/local/tmp/msv-scrcpy-{id}.jar";
        await PushServerAsync(adb, serial, remoteFile, ct);

        var forward = await adb.RunAsync(["-s", serial, "forward", "tcp:0", "localabstract:scrcpy_" + id], TimeSpan.FromSeconds(10), ct);
        if (forward.ExitCode != 0 || !int.TryParse(forward.Text.Trim(), out var port))
            throw new AdbException("adb could not open a connection to the device: " + Adb.FirstLine(forward.Error, "unknown error") + ".");
        try
        {
            _server = adb.RunAsync(["-s", serial, "shell", "-T", "-n", "--", ServerCommand(remoteFile, id)], Timeout.InfiniteTimeSpan, _stop.Token);
            _video = await ConnectVideoAsync(port, ct);
            _control = await ConnectAsync(port, ct);
        }
        catch when (_server.IsCompleted)
        {
            await adb.RunAsync(["-s", serial, "shell", "-T", "-n", "--", "rm -f " + remoteFile], TimeSpan.FromSeconds(5), CancellationToken.None);
            throw;
        }
        finally
        {
            // like scrcpy itself: open connections stay, and no other program of this PC can use the port anymore
            await adb.RunAsync(["-s", serial, "forward", "--remove", "tcp:" + port], TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        var control = new NetworkStream(_control, ownsSocket: true);
        Stream = new DuplexStream(new NetworkStream(_video, ownsSocket: true), control);
        _ = DrainAsync(control);
    }

    private static async Task PushServerAsync(IAdb adb, string serial, string remoteFile, CancellationToken ct)
    {
        var folder = Directory.CreateTempSubdirectory("msv-scrcpy-");
        try
        {
            var local = Path.Combine(folder.FullName, "server.jar");
            await File.WriteAllBytesAsync(local, ServerFile(), ct);
            var push = await adb.RunAsync(["-s", serial, "push", local, remoteFile], TimeSpan.FromSeconds(60), ct);
            if (push.TimedOut || push.ExitCode != 0)
                throw new AdbException("The screen server could not be copied to the device: " + (push.TimedOut ? "timeout" : Adb.FirstLine(push.Error + "\n" + push.Text, "unknown error")) + ".");
        }
        finally
        {
            try { folder.Delete(recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp folder */ }
        }
    }

    /// <summary>adb accepts the connection even if nothing listens on the device yet: only the first byte proves that the server is there.</summary>
    private async Task<Socket> ConnectVideoAsync(int port, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                if (_server.IsCompleted) throw new AdbException("The screen server did not start on the device: " + ServerError(await _server));
                var socket = await ConnectAsync(port, limit.Token);
                try
                {
                    if (await socket.ReceiveAsync(new byte[1], limit.Token) == 1) return socket;
                }
                catch (SocketException) { /* not listening yet */ }
                catch
                {
                    socket.Dispose();
                    throw;
                }
                socket.Dispose();
                await Task.Delay(100, limit.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AdbException("The screen server on the device did not answer in time.");
        }
    }

    private static string ServerError(AdbResult r)
    {
        var line = Adb.FirstLine(r.Error + "\n" + r.Text, "no message");
        return Regex.Replace(line, @"\A\[server\] \w+: ", "");
    }

    private static async Task<Socket> ConnectAsync(int port, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Messages of the device (clipboard) are not used, but must be read so that the server never waits for us.</summary>
    private static async Task DrainAsync(Stream control)
    {
        var buffer = new byte[4096];
        try { while (await control.ReadAsync(buffer) > 0) { } }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* closed */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _video?.Dispose();
        _control?.Dispose();
        // The server ends by itself when its sockets are closed, and then deletes its file. Only stop adb if that does not happen.
        _ = Task.Run(async () =>
        {
            try { await _server.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception) { /* stopped below */ }
            _stop.Cancel();
            try { await _server; }
            catch (Exception) { /* cancelled */ }
            _connection.Dispose();
            _stop.Dispose();
        });
    }

    private sealed class DuplexStream(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => input.ReadAsync(buffer, ct);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => input.ReadAsync(buffer, offset, count, ct);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => output.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => output.WriteAsync(buffer, offset, count, ct);
        public override void Flush() => output.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (!disposing) return;
            input.Dispose();
            output.Dispose();
        }
    }
}
