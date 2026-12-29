using System.Collections.Concurrent;
using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Android;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private readonly AndroidService _android;
    private readonly ConcurrentDictionary<string, AndroidScreen> _androidScreens = new(); // tab id -> live screen

    private sealed class AndroidScreen(string serverId)
    {
        public string ServerId { get; } = serverId;
        public CancellationTokenSource Stop { get; } = new();
        public ScrcpySession? Session { get; set; }
    }

    private async Task<object?> AndroidAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "android.devices":
            {
                // what adb sees right now, to pick a device in the host details
                var adb = Adb.Find();
                return new { available = adb != null, devices = adb == null ? [] : await Adb.ListDevicesAsync(adb) };
            }
            case "android.pair":
                await Adb.PairAsync(Adb.Require(), Str(p, "address"), Str(p, "code"));
                return null;
            case "scrcpy.open":
                return new { url = await OpenAndroidScreenAsync(Str(p, "sessionId"), Str(p, "serverId")) };
            case "scrcpy.close":
                CloseAndroidScreen(Str(p, "sessionId"));
                return null;
            default:
                throw UnknownMethod(method);
        }
    }

    private async Task<string> OpenAndroidScreenAsync(string sessionId, string serverId)
    {
        CloseAndroidScreen(sessionId); // reconnect with the same id
        var server = _vault.FindResolved(serverId) ?? throw new KeyNotFoundException("Server not found.");
        if (server.Protocol != Protocol.Android) throw new InvalidOperationException("The live screen works only for Android hosts.");
        var screen = new AndroidScreen(server.Id);
        _androidScreens[sessionId] = screen;
        var hid = _history.Begin(server, "android");
        try
        {
            var session = await ScrcpySession.OpenAsync(Adb.Require(), server, Jumps, CheckHost, screen.Stop.Token);
            lock (screen)
            {
                if (!screen.Stop.IsCancellationRequested) screen.Session = session;
            }
            if (screen.Session == null)
            {
                session.Dispose(); // the tab was closed meanwhile
                throw new OperationCanceledException();
            }
            _history.End(hid, true, "Live screen");
            return _vncProxy.Register(_ => Task.FromResult(session.Stream));
        }
        catch (Exception ex)
        {
            _androidScreens.TryRemove(new KeyValuePair<string, AndroidScreen>(sessionId, screen));
            _history.End(hid, false, Friendly(ex));
            throw;
        }
    }

    private void CloseAndroidScreen(string sessionId)
    {
        if (!_androidScreens.TryRemove(sessionId, out var screen)) return;
        lock (screen) screen.Stop.Cancel();
        screen.Session?.Dispose();
    }
}
