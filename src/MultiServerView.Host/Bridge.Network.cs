using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> NetworkAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "forwards.list":
            {
                var running = _forwards.RunningIds.ToHashSet();
                return _vault.ListForwards().Select(f => new { rule = f, running = running.Contains(f.Id) }).ToList();
            }
            case "forwards.save":
            {
                var rule = p.Deserialize<PortForwardEntry>(Json.Options) ?? throw new ArgumentException("Invalid rule.");
                if (_vault.Find(rule.ServerId) == null) throw new ArgumentException("Please choose an SSH host.");
                if (rule.BindPort is < 1 or > 65535) throw new ArgumentException("The port must be between 1 and 65535.");
                if (rule.Type != ForwardType.Dynamic && (string.IsNullOrWhiteSpace(rule.DestHost) || rule.DestPort is < 1 or > 65535))
                    throw new ArgumentException("Target address and target port are missing.");
                if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = $"{rule.Type} {rule.BindPort}";
                _forwards.Stop(rule.Id); // a changed rule does not keep running with the old state
                return _vault.UpsertForward(rule);
            }
            case "forwards.delete":
                _forwards.Stop(Str(p, "id"));
                _vault.DeleteForward(Str(p, "id"));
                return null;
            case "forwards.start":
            {
                var rule = _vault.FindForward(Str(p, "id")) ?? throw new KeyNotFoundException("Rule not found.");
                var server = _vault.FindResolved(rule.ServerId) ?? throw new KeyNotFoundException("The SSH host of this rule no longer exists.");
                var key = server.Auth == AuthMethod.Key ? _vault.FindKey(server.KeyId) : null;
                var hid = _history.Begin(server, "forward");
                try
                {
                    await _forwards.StartAsync(rule, server, key, CheckHost, Jumps);
                    _history.End(hid, true, $"{rule.Type} {rule.BindPort}");
                }
                catch (Exception ex)
                {
                    _history.End(hid, false, Friendly(ex));
                    throw;
                }
                return null;
            }
            case "forwards.stop":
                _forwards.Stop(Str(p, "id"));
                return null;
            case "knownhosts.list":
                return _vault.ListKnownHosts().Select(kv => new { id = kv.Key, fingerprint = kv.Value }).ToList();
            case "knownhosts.import":
            {
                // the text of a chosen file, or nothing = ~/.ssh/known_hosts of this user
                var text = Opt(p, "text");
                if (text.Length == 0)
                {
                    var path = KnownHostsImporter.DefaultPath();
                    if (!File.Exists(path)) throw new FileNotFoundException($"There is no known_hosts file at {path}.");
                    if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidOperationException("The known_hosts file is too large.");
                    text = await File.ReadAllTextAsync(path);
                }
                var hosts = _vault.List().Where(s => s.Protocol == Protocol.Ssh).Select(s => (s.Host, s.Port > 0 ? s.Port : 22));
                var parsed = KnownHostsImporter.Parse(text, hosts);
                var (added, alreadyKnown, conflicts) = _vault.ImportKnownHosts(parsed.Hosts);
                return new { added, alreadyKnown, conflicts, skipped = parsed.Skipped, hashed = parsed.HashedMatched };
            }
            case "knownhosts.clear":
                return new { removed = _vault.ClearKnownHosts() };
            case "knownhosts.remove":
                _vault.RemoveKnownHost(Str(p, "id"));
                _mcp.InvalidateConnections();
                return null;
            case "history.list":
                return _history.List();
            case "history.clear":
                _history.Clear();
                return null;
            default:
                throw UnknownMethod(method);
        }
    }
}
