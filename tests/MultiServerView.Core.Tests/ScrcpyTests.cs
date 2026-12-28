using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using MultiServerView.Core;
using MultiServerView.Core.Android;
using MultiServerView.Core.Ssh;
using MultiServerView.Core.Vnc;
using Xunit;

namespace MultiServerView.Core.Tests;

public class ScrcpyTests
{
    private static HostKeyTrust NoSsh(string host, int port, string fingerprint) => throw new InvalidOperationException("no SSH expected");
    private static readonly ServerEntry Phone = new() { Protocol = Protocol.Android, Host = "R58M12ABCDE" };

    /// <summary>A device whose screen server runs in this process: the first connection comes too early, like on a slow phone.</summary>
    private sealed class FakeScreen : IAdb, IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<AdbResult> _end = new();
        public List<string> Calls { get; } = new();
        public TaskCompletionSource<byte[]> Control { get; } = new();
        public string? StartError { get; init; }

        public FakeScreen() => _listener.Start();
        public Task StartServerAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<AdbResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct = default)
        {
            var call = string.Join(' ', arguments);
            lock (Calls) Calls.Add(call);
            if (call.EndsWith("get-state", StringComparison.Ordinal)) return Task.FromResult(FakeAdb.Ok("device\n"));
            if (call.Contains(" forward tcp:0 ", StringComparison.Ordinal)) return Task.FromResult(FakeAdb.Ok(((IPEndPoint)_listener.LocalEndpoint).Port + "\n"));
            if (!call.Contains("app_process", StringComparison.Ordinal)) return Task.FromResult(FakeAdb.Ok());
            if (StartError != null) return Task.FromResult(FakeAdb.Fail(StartError));
            _ = ServeAsync();
            return _end.Task.WaitAsync(ct);
        }

        private async Task ServeAsync()
        {
            (await _listener.AcceptSocketAsync()).Dispose();
            using var video = await _listener.AcceptSocketAsync();
            await video.SendAsync(new byte[] { 0 });
            using var control = await _listener.AcceptSocketAsync();
            await video.SendAsync("video"u8.ToArray());
            var buffer = new byte[100];
            Control.TrySetResult(buffer[..await control.ReceiveAsync(buffer)]);
            await control.ReceiveAsync(buffer); // until the client closes
            _end.TrySetResult(new AdbResult(0, [], ""));
        }

        public void Dispose() => _listener.Stop();
    }

    [Fact]
    public void Embedded_server_is_the_released_one() =>
        Assert.Equal(ScrcpySession.ServerSha256, Convert.ToHexString(SHA256.HashData(ScrcpySession.ServerFile())).ToLowerInvariant());

    [Fact]
    public async Task Video_and_control_go_through_one_websocket()
    {
        using var adb = new FakeScreen();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var session = await ScrcpySession.OpenAsync(adb, Phone, null, NoSsh, limit.Token);
        using var proxy = new WebSocketTcpProxy();
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(proxy.Register(_ => Task.FromResult(session.Stream))), limit.Token);

        var buffer = new byte[100];
        var received = "";
        while (received.Length < 5) received += Encoding.ASCII.GetString(buffer, 0, (await ws.ReceiveAsync(buffer, limit.Token)).Count);
        Assert.Equal("video", received); // without the byte that only tests the connection
        await ws.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, limit.Token);
        Assert.Equal([1, 2, 3], await adb.Control.Task.WaitAsync(limit.Token));

        Assert.All(adb.Calls, c => Assert.StartsWith("-s R58M12ABCDE ", c));
        var id = adb.Calls.Single(c => c.Contains("app_process")).Split("scid=")[1][..8];
        Assert.Contains(adb.Calls, c => c.EndsWith("localabstract:scrcpy_" + id, StringComparison.Ordinal));
        Assert.Contains(adb.Calls, c => c.Contains(" forward --remove tcp:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Error_of_the_device_is_shown_and_nothing_stays_behind()
    {
        using var adb = new FakeScreen { StartError = "[server] ERROR: Could not create default video encoder" };
        var ex = await Assert.ThrowsAsync<AdbException>(() => ScrcpySession.OpenAsync(adb, Phone, null, NoSsh));
        Assert.Contains("Could not create default video encoder", ex.Message);
        Assert.DoesNotContain("[server]", ex.Message);
        Assert.Contains(adb.Calls, c => c.Contains("rm -f /data/local/tmp/msv-scrcpy-", StringComparison.Ordinal));
        Assert.Contains(adb.Calls, c => c.Contains(" forward --remove tcp:", StringComparison.Ordinal));
    }
}
