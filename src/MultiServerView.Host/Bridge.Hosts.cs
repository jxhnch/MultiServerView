using System.Text.Json;
using System.Text.Json.Nodes;
using MultiServerView.Core;
using MultiServerView.Core.Import;
using MultiServerView.Core.Net;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> HostsAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "servers.list":
                return _vault.List().Select(ServerDto).ToList();
            case "servers.password":
                return new { password = (_vault.Find(Str(p, "id")) ?? throw new KeyNotFoundException("Server not found.")).Password };
            case "servers.save":
            {
                var entry = p.Deserialize<ServerEntry>(Json.Options) ?? throw new ArgumentException("Invalid server.");
                // the interface does not know saved passwords: without the field the stored one stays (or that of the copied host)
                if (!p.TryGetProperty("password", out var given) || given.ValueKind != JsonValueKind.String)
                {
                    var source = Opt(p, "copyPasswordFrom") is { Length: > 0 } copied ? copied : entry.Id;
                    entry.Password = _vault.Find(source)?.Password ?? "";
                }
                var saved = _vault.Upsert(entry);
                _mcp.InvalidateConnections();
                return ServerDto(saved);
            }
            case "servers.delete":
                _vault.Delete(Str(p, "id"));
                _mcp.InvalidateConnections();
                return null;
            case "hosts.reachability":
            {
                var ids = Strings(p, "ids").ToHashSet();
                return await Reachability.CheckAsync(_vault.List().Where(s => ids.Contains(s.Id)), TimeSpan.FromSeconds(3));
            }
            case "hosts.wake":
            {
                var sleeper = _vault.Find(Str(p, "id")) ?? throw new KeyNotFoundException("Server not found.");
                await WakeOnLan.SendAsync(sleeper.MacAddress);
                return null;
            }
            case "servers.reorder":
                return _vault.Reorder(Strings(p, "ids").ToList(), Bool(p, "reset"));
            case "groups.list":
                return _vault.ListGroupOrder();
            case "groups.reorder":
                _vault.SetGroupOrder(Strings(p, "keys"));
                return null;
            case "workspaces.list":
                return _vault.ListWorkspaceOrder();
            case "workspaces.reorder":
                _vault.SetWorkspaceOrder(Strings(p, "names"));
                return null;
            case "servers.place":
            {
                var order = Strings(p, "order").ToList();
                var count = _vault.Place(Strings(p, "ids").ToList(), Bool(p, "setWorkspace") ? Opt(p, "workspace") : null, Opt(p, "group"),
                    order.Count > 0 ? order : null);
                _mcp.InvalidateConnections(); // the MCP server may be limited to workspaces
                return count;
            }
            case "servers.bulkLogin":
            {
                var login = new BulkLogin(Str(p, "mode"), Opt(p, "identityId"), Opt(p, "keyId"), Opt(p, "username").Trim(), Opt(p, "password"));
                var (changed, skipped) = _vault.ApplyLogin(Strings(p, "ids").ToList(), login);
                _mcp.InvalidateConnections();
                return new { changed, skipped };
            }
            case "servers.deleteMany":
            {
                var removed = _vault.DeleteMany(Strings(p, "ids").ToList());
                _mcp.InvalidateConnections();
                return removed;
            }
            case "servers.touch":
                return ServerDto(_vault.Touch(Str(p, "id")));
            case "hosts.detectOs":
            {
                // Looks at the system of a host without opening a tab (for the logo). Several ids: one after the other.
                var ids = Strings(p, "ids");
                var found = new List<object>();
                foreach (var hostId in ids)
                {
                    var target = _vault.FindResolved(hostId);
                    if (target == null || target.Protocol != Protocol.Ssh) continue;
                    var login = target.Auth == AuthMethod.Key ? _vault.FindKey(target.KeyId) : null;
                    string detected;
                    try
                    {
                        var run = await SshExec.RunAsync(target, login, CheckHost, Jumps, OsDetector.ProbeCommand, TimeSpan.FromSeconds(8), CancellationToken.None);
                        detected = OsDetector.Parse(run.StdOut + "\n" + run.StdErr);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        found.Add(new { id = hostId, os = "", error = Friendly(ex) });
                        continue;
                    }
                    if (detected.Length > 0) _vault.SetOs(hostId, detected);
                    found.Add(new { id = hostId, os = detected, error = detected.Length == 0 ? "The system could not be recognized." : "" });
                }
                _emit(new { @event = "vault.changed" });
                return found;
            }
            case "hosts.forget":
            {
                var server = _vault.Find(Str(p, "id")) ?? throw new KeyNotFoundException("Server not found.");
                _vault.ForgetHostKey(server.Host, server.Port);
                _mcp.InvalidateConnections();
                return null;
            }
            case "import.mremoteng":
            {
                var mpw = Opt(p, "masterPassword");
                return ImportResult(MRemoteNgImporter.Parse(Str(p, "xml"), mpw.Length > 0 ? mpw : MRemoteNgCrypto.DefaultMasterPassword), Opt(p, "workspace"));
            }
            case "host.diagnose":
            {
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                return await HostDiagnosis.RunAsync(server, TimeSpan.FromSeconds(6));
            }
            case "tailscale.start":
                return new { state = (await Tailscale.StartAsync(TimeSpan.FromSeconds(25))).State };
            case "teamviewer.open":
            {
                // Hands the ID and password to the installed TeamViewer client (no embedded session).
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                var id = new string(server.Host.Where(char.IsDigit).ToArray());
                if (id.Length < 8) throw new ArgumentException("Please enter the TeamViewer ID of the partner (digits only).");
                _platform.StartTeamViewer(id, server.Password);
                return null;
            }
            case "import.sshconfig":
                return ImportResult(SshConfigImporter.Parse(Str(p, "text")), Opt(p, "workspace"));
            case "import.putty":
            {
                if (Opt(p, "text").Length > 0) return ImportResult(PuttyImporter.ParseReg(Str(p, "text")), Opt(p, "workspace"));
                var sessions = _platform.ReadPuttySessions() ?? throw new InvalidOperationException("Reading PuTTY sessions directly is only possible on Windows. Export them as a .reg file instead.");
                if (sessions.Count == 0) throw new InvalidOperationException("No saved PuTTY sessions were found on this PC.");
                return ImportResult(PuttyImporter.FromSessions(sessions), Opt(p, "workspace"));
            }
            case "import.csv":
                return ImportResult(CsvImporter.Parse(Str(p, "text")), Opt(p, "workspace"));
            default:
                throw UnknownMethod(method);
        }
    }

    /// <summary>Takes over imported hosts, skips duplicates (same name, host, port, protocol) and redirects jump host references.</summary>
    private object ImportResult(Core.Import.ImportResult result, string workspace = "")
    {
        var existing = _vault.List();
        var remap = new Dictionary<string, string>();
        var fresh = new List<ServerEntry>();
        foreach (var s in result.Servers)
        {
            var dup = existing.FirstOrDefault(e => e.Name == s.Name && e.Host == s.Host && e.Port == s.Port && e.Protocol == s.Protocol);
            if (dup != null) remap[s.Id] = dup.Id;
            else fresh.Add(s);
        }
        // If a workspace is selected in the UI, hosts without a workspace of their own end up there.
        foreach (var s in fresh)
            if (s.Workspace.Length == 0) s.Workspace = workspace.Trim();
        foreach (var s in fresh)
            if (s.JumpHostId.Length > 0 && remap.TryGetValue(s.JumpHostId, out var mapped)) s.JumpHostId = mapped;

        var keysImported = 0;
        var keysSkipped = 0;
        if (result.KeyFiles != null)
        {
            const long maxKeyBytes = 64 * 1024;
            var byFile = new Dictionary<string, KeyEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in fresh)
            {
                if (!result.KeyFiles.TryGetValue(s.Id, out var file)) continue;
                try
                {
                    var raw = (file ?? "").Trim();
                    if (raw.Length == 0
                        || raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal)
                        || raw.StartsWith(@"\/", StringComparison.Ordinal) || raw.StartsWith(@"/\", StringComparison.Ordinal)
                        || raw.StartsWith(@"\\?\", StringComparison.Ordinal) || raw.StartsWith(@"\\.\", StringComparison.Ordinal))
                    {
                        keysSkipped++;
                        continue;
                    }
                    var expanded = raw.StartsWith("~/", StringComparison.Ordinal) || raw.StartsWith(@"~\", StringComparison.Ordinal)
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), raw[2..])
                        : raw;
                    if (Uri.TryCreate(expanded, UriKind.Absolute, out var uri) && uri.IsUnc)
                    {
                        keysSkipped++;
                        continue;
                    }
                    var path = Path.GetFullPath(expanded);
                    if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                    {
                        keysSkipped++;
                        continue;
                    }
                    var fi = new FileInfo(path);
                    var canonical = PathSafety.Canonicalize(path);
                    if (!fi.Exists || fi.LinkTarget != null || (fi.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0
                        || (!OperatingSystem.IsWindows() && (path.StartsWith("/dev/", StringComparison.Ordinal) || canonical.StartsWith("/dev/", StringComparison.Ordinal)
                            || path.StartsWith("/proc/", StringComparison.Ordinal) || canonical.StartsWith("/proc/", StringComparison.Ordinal)))
                        || fi.Length > maxKeyBytes)
                    {
                        keysSkipped++;
                        continue;
                    }
                    if (!byFile.TryGetValue(path, out var key))
                    {
                        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (!fs.CanSeek || fs.Length > maxKeyBytes)
                        {
                            keysSkipped++;
                            continue;
                        }
                        var buf = new byte[maxKeyBytes + 1];
                        var total = 0;
                        int read;
                        while (total < buf.Length && (read = fs.Read(buf, total, buf.Length - total)) > 0)
                            total += read;
                        if (total > maxKeyBytes)
                        {
                            keysSkipped++;
                            continue;
                        }
                        var text = System.Text.Encoding.UTF8.GetString(buf, 0, total);
                        var kind = KeyTools.Inspect(text, "");
                        key = _vault.UpsertKey(new KeyEntry { Name = Path.GetFileName(path), PrivateKey = text, Kind = kind });
                        byFile[path] = key;
                        keysImported++;
                    }
                    s.Auth = AuthMethod.Key;
                    s.KeyId = key.Id;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SshConnectException or ArgumentException)
                {
                    keysSkipped++; // missing file, protected by a passphrase or not an OpenSSH key: the host just keeps password login
                }
            }
        }

        var imported = _vault.UpsertMany(fresh);
        var passwordsFailed = result.PasswordsFailed;
        return new { imported, skipped = result.Skipped, duplicates = result.Servers.Count - fresh.Count, keysImported, keysSkipped, passwordsFailed };
    }

    private static JsonObject ServerDto(ServerEntry s)
    {
        var dto = JsonSerializer.SerializeToNode(s, Json.Options)!.AsObject();
        dto.Remove("password");
        dto["hasPassword"] = s.Password.Length > 0;
        return dto;
    }
}
