using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Local;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> TerminalAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "serial.ports":
                return SerialTerminalSession.PortNames();
            case "ssh.open":
                await OpenSshAsync(Str(p, "sessionId"), Str(p, "serverId"), (uint)Int(p, "cols", 80), (uint)Int(p, "rows", 24), p);
                return null;
            // A shell of this PC in the same kind of terminal. Deliberately its own method: only the window uses it (the AI
            // tools never call it), and only a shell from the fixed list can be named.
            case "shell.list":
                return LocalShells.Available().Select(s => new { id = s.Id, name = s.Name }).ToList();
            case "shell.open":
                await OpenShellAsync(Str(p, "sessionId"), Str(p, "shell"), (uint)Int(p, "cols", 80), (uint)Int(p, "rows", 24));
                return null;
            case "ssh.input":
                if (_ssh.TryGetValue(Str(p, "sessionId"), out var inputTarget))
                    inputTarget.Session.Write(Convert.FromBase64String(Str(p, "data")));
                return null;
            case "ssh.resize":
                if (_ssh.TryGetValue(Str(p, "sessionId"), out var resizeTarget))
                    resizeTarget.Session.Resize((uint)Int(p, "cols", 80), (uint)Int(p, "rows", 24));
                return null;
            case "ssh.close":
                CloseSsh(Str(p, "sessionId"));
                return null;
            case "ssh.record":
            {
                // start or stop writing this terminal into a text file
                var sessionId = Str(p, "sessionId");
                if (!_ssh.TryGetValue(sessionId, out var pump)) throw new InvalidOperationException("The terminal is not connected.");
                if (Bool(p, "on")) return new { path = StartRecording(sessionId, pump) };
                var path = pump.StopRecording();
                _emit(new { @event = "ssh.recording", sessionId, path = (string?)null, saved = path });
                return new { path = (string?)null };
            }
            case "ssh.showRecordFolder":
            {
                var folder = string.IsNullOrWhiteSpace(_settings.Current.RecordFolder) ? TerminalRecorder.DefaultFolder() : _settings.Current.RecordFolder;
                Directory.CreateDirectory(folder);
                _platform.RevealInFileManager(folder);
                return null;
            }
            case "ssh.recordFolder":
                return new { path = string.IsNullOrWhiteSpace(_settings.Current.RecordFolder) ? TerminalRecorder.DefaultFolder() : _settings.Current.RecordFolder };
            case "ssh.ping":
            {
                // Does the connection still answer? A tiny command on a second channel of the same connection.
                if (!_ssh.TryGetValue(Str(p, "sessionId"), out var pingTarget)) return false;
                // only SSH can be asked; Telnet and serial lines have no second channel: they count as alive while they are open
                if (pingTarget.Session is not SshTerminalSession) return true;
                var answer = await pingTarget.Session.RunCommandAsync("echo", TimeSpan.FromSeconds(4));
                return answer != null;
            }
            default:
                throw UnknownMethod(method);
        }
    }

    private async Task OpenSshAsync(string sessionId, string serverId, uint cols, uint rows, JsonElement p)
    {
        CloseSsh(sessionId); // reconnect with the same id

        var server = _vault.FindResolved(serverId) ?? throw new KeyNotFoundException("Server not found.");
        Action? saveCredentials = null;
        if (server.Protocol == Protocol.Ssh) server = WithTypedCredentials(server, p, out saveCredentials);
        var key = server.Protocol == Protocol.Ssh && server.Auth == AuthMethod.Key ? _vault.FindKey(server.KeyId) : null;
        var hid = _history.Begin(server, server.Protocol.ToString().ToLowerInvariant());
        _sshHistory[sessionId] = hid;

        // SSH, Telnet (network devices) and serial consoles all end up in the same terminal of the UI
        ITerminalSession session = server.Protocol switch
        {
            Protocol.Telnet => new TelnetTerminalSession(server.Host, server.Port),
            Protocol.Serial => new SerialTerminalSession(server.Host, server.Port),
            Protocol.Winrm => server.Password.Length == 0 || server.Username.Length == 0
                ? throw new InvalidOperationException("WinRM needs a user name and a saved password for this host (edit the host).")
                : new MultiServerView.Core.Windows.WinRmTerminalSession(server.Host, server.Port, server.Username, server.Password, CheckHost),
            Protocol.Android => new MultiServerView.Core.Android.AdbTerminalSession(server, CheckHost, Jumps),
            _ => new SshTerminalSession(server, key, CheckHost, Jumps)
        };
        var pump = new SshPump(session, chunk => _emit(new { @event = "ssh.data", sessionId, data = Convert.ToBase64String(chunk) }));
        pump.Name = server.Name;
        session.Info += message => _emit(new { @event = "ssh.info", sessionId, message });
        session.Closed += reason =>
        {
            pump.Flush();
            // Tell the UI first: disposing the connection from inside its own event can block (SSH.NET waits for the
            // thread that raised it), and then the tab would never learn that it is disconnected.
            var mine = _ssh.TryGetValue(sessionId, out var current) && ReferenceEquals(current, pump);
            if (mine) _ssh.TryRemove(new KeyValuePair<string, SshPump>(sessionId, pump));
            _history.End(hid, reason == null, reason ?? "");
            _sshHistory.TryRemove(new KeyValuePair<string, string>(sessionId, hid));
            _emit(new { @event = "ssh.closed", sessionId, reason });
            if (mine) _ = Task.Run(pump.Dispose);
        };

        if (_ssh.TryGetValue(sessionId, out var prev) && !ReferenceEquals(prev, pump)) prev.Dispose();
        _ssh[sessionId] = pump;
        try
        {
            await session.ConnectAsync(cols, rows);
            saveCredentials?.Invoke();
            if (_settings.Current.RecordSessions) TryStartRecording(sessionId, pump, server.Name);
        }
        catch (Exception ex)
        {
            if (_ssh.TryGetValue(sessionId, out var cur) && ReferenceEquals(cur, pump)) _ssh.TryRemove(sessionId, out _);
            pump.Dispose();
            _history.End(hid, false, Friendly(ex));
            _sshHistory.TryRemove(new KeyValuePair<string, string>(sessionId, hid));
            throw;
        }

        // Detect the operating system in the background (for the icon); errors do not matter.
        _ = Task.Run(async () =>
        {
            var os = await session.DetectOsAsync();
            if (os.Length > 0)
            {
                _vault.SetOs(server.Id, os);
                _emit(new { @event = "vault.changed" }); // the host list shows the new logo right away
            }
        });
    }

    private async Task OpenShellAsync(string sessionId, string shellId, uint cols, uint rows)
    {
        CloseSsh(sessionId); // reconnect with the same id
        var session = new LocalTerminalSession(LocalShells.Find(shellId));
        var pump = new SshPump(session, chunk => _emit(new { @event = "ssh.data", sessionId, data = Convert.ToBase64String(chunk) }));
        pump.Name = LocalShells.Find(shellId).Name;
        session.Closed += reason =>
        {
            pump.Flush();
            var mine = _ssh.TryRemove(new KeyValuePair<string, SshPump>(sessionId, pump));
            _emit(new { @event = "ssh.closed", sessionId, reason });
            if (mine) _ = Task.Run(pump.Dispose);
        };
        _ssh[sessionId] = pump;
        try
        {
            await session.ConnectAsync(cols, rows);
            if (_settings.Current.RecordSessions) TryStartRecording(sessionId, pump, LocalShells.Find(shellId).Name);
        }
        catch
        {
            _ssh.TryRemove(new KeyValuePair<string, SshPump>(sessionId, pump));
            pump.Dispose();
            throw;
        }
    }

    /// <summary>Starts writing the terminal into a file and tells the tab. Returns the path.</summary>
    private string StartRecording(string sessionId, SshPump pump, string? name = null)
    {
        var path = pump.StartRecording(_settings.Current.RecordFolder, name ?? pump.Name);
        _emit(new { @event = "ssh.recording", sessionId, path, saved = (string?)null });
        return path;
    }

    /// <summary>The automatic recording must never stop a connection: a problem with the folder is only shown in the terminal.</summary>
    private void TryStartRecording(string sessionId, SshPump pump, string name)
    {
        pump.Name = name;
        try { StartRecording(sessionId, pump, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _emit(new { @event = "ssh.info", sessionId, message = "The session could not be recorded: " + ex.Message });
        }
    }

    private void CloseSsh(string sessionId)
    {
        if (_ssh.TryRemove(sessionId, out var pump)) pump.Dispose();
        // Closing the tab does not raise the "closed" event of the session: end the log entry here, otherwise it stays "running" forever.
        if (_sshHistory.TryRemove(sessionId, out var hid)) _history.End(hid, true, "Closed.");
    }

    private void CloseAllSessions()
    {
        foreach (var id in _ssh.Keys.ToList()) CloseSsh(id);
    }

    /// <summary>
    /// After a failed sign-in the UI asks again (like PuTTY) and sends user/password along.
    /// Only applies to this connection; with "save" it is stored in the host after a successful connection.
    /// </summary>
    private ServerEntry WithTypedCredentials(ServerEntry server, JsonElement p, out Action? saveAfterSuccess)
    {
        saveAfterSuccess = null;
        var password = Opt(p, "password");
        var user = Opt(p, "username").Trim();
        var keyId = Opt(p, "keyId");
        if (password.Length == 0 && user.Length == 0 && keyId.Length == 0) return server;

        var typed = server.Clone();
        if (user.Length > 0) typed.Username = user;
        if (keyId.Length > 0)
        {
            if (_vault.FindKey(keyId) == null) throw new KeyNotFoundException("The SSH key does not exist anymore.");
            typed.Auth = AuthMethod.Key;
            typed.KeyId = keyId;
        }
        else if (password.Length > 0)
        {
            typed.Password = password;
            typed.Auth = AuthMethod.Password;
        }

        if (Bool(p, "save"))
        {
            var id = server.Id;
            saveAfterSuccess = () =>
            {
                var stored = _vault.Find(id);
                if (stored == null || !string.IsNullOrEmpty(stored.IdentityId)) return;
                var updated = stored.Clone();
                if (user.Length > 0) updated.Username = user;
                if (keyId.Length > 0)
                {
                    updated.Auth = AuthMethod.Key;
                    updated.KeyId = keyId;
                }
                else if (password.Length > 0 && stored.Auth == AuthMethod.Password) updated.Password = password;
                _vault.Upsert(updated);
            };
        }
        return typed;
    }
}
