using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Proxmox;
using MultiServerView.Core.Vmware;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> MachinesAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "vmware.scan":
            {
                var folders = new List<string> { VmwareLibrary.DefaultVmFolder };
                if (Opt(p, "folder").Length > 0) folders.Add(Opt(p, "folder"));
                var vmrun = Vmrun.Find();
                var have = _vault.List().Select(s => s.VmwareRef).Where(r => r.Length > 0).ToHashSet();
                var vms = (await ReadVmwareVmsAsync(VmwareLibrary.FindVmx(VmwareLibrary.DefaultInventoryPath, folders), vmrun)).Select(vm =>
                {
                    var (protocol, os) = VmwareLibrary.MapGuest(vm.GuestOs);
                    return new
                    {
                        vmx = vm.VmxPath, name = vm.Name, guestOs = vm.GuestOs, os, protocol = protocol.ToString().ToLowerInvariant(),
                        connection = vm.ConnectionType, running = vm.Running, ip = vm.Ip,
                        imported = have.Contains(VmwareImporter.Ref(vm.VmxPath))
                    };
                }).ToList();
                return new { vmrun = vmrun != null, vms };
            }
            case "vmware.import":
            {
                var paths = p.TryGetProperty("vms", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(e => e.GetString() ?? "").Where(x => x.Length > 0).ToList()
                    : new List<string>();
                if (paths.Count == 0) throw new ArgumentException("Please choose at least one VM.");

                var vmrun = Vmrun.Find();
                var vms = await ReadVmwareVmsAsync(paths, vmrun);
                var have = _vault.List().Select(s => s.VmwareRef).Where(r => r.Length > 0).ToHashSet();
                var result = await VmwareImporter.BuildAsync(vms, new VmwareImportOptions(Opt(p, "workspace"), Opt(p, "identityId")), have, vmrun);
                return new { imported = _vault.UpsertMany(result.Servers), noIp = result.NoIp, skipped = result.Skipped };
            }
            case "vmware.removeImported":
            {
                var ids = _vault.List().Where(s => s.VmwareRef.Length > 0).Select(s => s.Id).ToList();
                var removed = _vault.DeleteMany(ids);
                _mcp.InvalidateConnections();
                return new { removed };
            }
            case "proxmox.list":
                return _vault.ListProxmox().Select(ProxmoxDto).ToList();
            case "proxmox.probe":
            {
                var address = await ProxmoxClient.FindAddressAsync(Str(p, "url"));
                var cert = await ProxmoxClient.ProbeAsync(address);
                return new { url = address, fingerprint = cert.Fingerprint, subject = cert.Subject, notAfter = cert.NotAfter, trusted = cert.TrustedBySystem };
            }
            case "proxmox.test":
            {
                using var client = ProxmoxClient.Create(ProxmoxFromParams(p));
                var version = await client.VersionAsync();
                var vms = await client.ListVmsAsync();
                return new { version, vms = vms.Count };
            }
            case "proxmox.save":
            {
                var entry = ProxmoxFromParams(p);
                if (string.IsNullOrWhiteSpace(entry.Name)) entry.Name = new Uri(ProxmoxClient.NormalizeUrl(entry.Url)).Host;
                return ProxmoxDto(_vault.UpsertProxmox(entry));
            }
            case "proxmox.delete":
                _vault.DeleteProxmox(Str(p, "id"));
                return null;
            case "proxmox.vms":
            {
                var entry = _vault.FindProxmox(Str(p, "id")) ?? throw new KeyNotFoundException("Connection not found.");
                using var client = ProxmoxClient.Create(entry);
                var have = ImportedRefs();
                return (await client.ListVmsAsync()).Select(v => new
                {
                    node = v.Node, vmid = v.VmId, type = v.Type, name = v.Name, status = v.Status, pool = v.Pool, tags = v.Tags, template = v.Template,
                    imported = have.Contains(ProxmoxImporter.Ref(entry.Id, v.Node, v.VmId))
                }).ToList();
            }
            case "vms.status":
            {
                // Power state of all hosts that were imported from Proxmox or VMware: host id -> running | stopped | paused | unknown
                var states = new Dictionary<string, string>();
                var all = _vault.List();
                var asked = all.Where(h => VmPower.TryParseProxmoxRef(h.ProxmoxRef, out _, out _, out _)).GroupBy(h => h.ProxmoxRef.Split(':')[0]).Select(async group =>
                {
                    var connection = _vault.FindProxmox(group.Key);
                    if (connection == null) return (group, found: false, vms: null);
                    IReadOnlyList<ProxmoxVm>? vms = null;
                    try
                    {
                        using var client = ProxmoxClient.Create(connection);
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                        vms = await client.ListVmsAsync(cts.Token);
                    }
                    catch (Exception ex) when (ex is ProxmoxException or OperationCanceledException or HttpRequestException) { /* not reachable: unknown */ }
                    return (group, found: true, vms);
                }).ToList();
                foreach (var (group, _, vms) in (await Task.WhenAll(asked)).Where(x => x.found))
                {
                    foreach (var h in group)
                    {
                        var vm = vms != null && VmPower.TryParseProxmoxRef(h.ProxmoxRef, out _, out var vmNode, out var vmId)
                            ? vms.FirstOrDefault(v => v.Node == vmNode && v.VmId == vmId)
                            : null;
                        states[h.Id] = vm == null ? VmPower.Unknown : VmPower.FromProxmox(vm.Status);
                    }
                }
                var vmwareHosts = all.Where(h => h.VmwareRef.Length > 0).ToList();
                if (vmwareHosts.Count > 0)
                {
                    var vmrun = Vmrun.Find();
                    var running = vmrun == null ? null : (await vmrun.ListRunningAsync()).Select(x => x.ToLowerInvariant()).ToHashSet();
                    foreach (var h in vmwareHosts)
                        states[h.Id] = running == null ? VmPower.Unknown : running.Contains(h.VmwareRef.ToLowerInvariant()) ? VmPower.Running : VmPower.Stopped;
                }
                return states;
            }
            case "vms.power":
            {
                var target = _vault.Find(Str(p, "hostId")) ?? throw new KeyNotFoundException("Host not found.");
                var action = Str(p, "action");
                if (target.ProxmoxRef.Length > 0)
                {
                    if (!VmPower.TryParseProxmoxRef(target.ProxmoxRef, out var connectionId, out var node, out var vmId))
                        throw new InvalidOperationException("The Proxmox reference of this host is damaged. Import the VM again.");
                    var connection = _vault.FindProxmox(connectionId) ?? throw new KeyNotFoundException("The Proxmox connection of this host no longer exists.");
                    using var client = ProxmoxClient.Create(connection);
                    var vm = (await client.ListVmsAsync()).FirstOrDefault(v => v.Node == node && v.VmId == vmId)
                             ?? throw new KeyNotFoundException("This VM does not exist on the Proxmox server any more.");
                    await client.PowerAsync(vm.Node, vm.Type, vm.VmId, action);
                    return new { ok = true };
                }
                if (target.VmwareRef.Length > 0)
                {
                    var vmrun = Vmrun.Find() ?? throw new InvalidOperationException("VMware Workstation (vmrun) was not found on this PC.");
                    var error = await vmrun.PowerAsync(target.VmwareRef, action);
                    if (error != null) throw new InvalidOperationException(error);
                    return new { ok = true };
                }
                throw new InvalidOperationException("This host was not imported from Proxmox or VMware.");
            }
            case "proxmox.removeImported":
            {
                var id = Str(p, "id");
                var ids = _vault.List().Where(s => s.ProxmoxRef.StartsWith(id + ":", StringComparison.Ordinal)).Select(s => s.Id).ToList();
                var removed = _vault.DeleteMany(ids);
                _mcp.InvalidateConnections();
                return new { removed };
            }
            case "proxmox.refreshIps":
            {
                // Fills in the IP address of imported hosts that only have the VM name (VM was off or had no guest agent)
                var entry = _vault.FindProxmox(Str(p, "id")) ?? throw new KeyNotFoundException("Connection not found.");
                using var client = ProxmoxClient.Create(entry);
                var result = await ProxmoxImporter.RefreshAddressesAsync(client, entry.Id, _vault.List());
                foreach (var host in result.Updated) _vault.Upsert(host);
                return new { updated = result.Updated.Count, stillWithout = result.StillWithout };
            }
            case "proxmox.import":
            {
                var entry = _vault.FindProxmox(Str(p, "id")) ?? throw new KeyNotFoundException("Connection not found.");
                var picked = p.TryGetProperty("vms", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(e => (Node: Str(e, "node"), VmId: Long(e, "vmid"))).ToHashSet()
                    : new HashSet<(string, long)>();
                var wantsWeb = Bool(p, "addWeb");
                if (picked.Count == 0 && !wantsWeb) throw new ArgumentException("Please choose at least one VM.");
                var keyId = Opt(p, "keyId");
                if (keyId.Length > 0 && _vault.ListKeys().All(k => k.Id != keyId)) throw new KeyNotFoundException("The SSH key does not exist anymore.");

                using var client = ProxmoxClient.Create(entry);
                var vms = (await client.ListVmsAsync()).Where(v => picked.Contains((v.Node, v.VmId))).ToList();
                var groupBy = Opt(p, "groupBy") switch { "pool" => ProxmoxGroupBy.Pool, "node" => ProxmoxGroupBy.Node, _ => ProxmoxGroupBy.None };
                var options = new ProxmoxImportOptions(Opt(p, "workspace"), Bool(p, "workspaceFromPool"), keyId.Length > 0 ? "" : Opt(p, "identityId"), groupBy,
                    keyId, Opt(p, "username"));
                var existing = ImportedRefs();
                var result = await ProxmoxImporter.BuildAsync(client, entry.Id, vms, options, existing);
                var hosts = result.Servers.ToList();
                if (wantsWeb && !existing.Contains(ProxmoxImporter.WebRef(entry.Id))) hosts.Add(ProxmoxImporter.WebInterface(entry, options.Workspace));
                var imported = _vault.UpsertMany(hosts);
                return new { imported, noIp = result.NoIp, skipped = result.Skipped };
            }
            default:
                throw UnknownMethod(method);
        }
    }

    /// <summary>Reads the .vmx files: settings, whether the VM is running (vmrun, otherwise the lock file) and its address from the DHCP entry.</summary>
    private static async Task<List<VmwareVm>> ReadVmwareVmsAsync(IEnumerable<string> paths, IVmrun? vmrun)
    {
        var running = vmrun != null ? (await vmrun.ListRunningAsync()).Select(VmwareImporter.Ref).ToHashSet() : new HashSet<string>();
        var leases = VmwareLibrary.ReadLeases();
        var list = new List<VmwareVm>();
        foreach (var path in paths)
        {
            try
            {
                var safe = Vmrun.ValidateVmxPath(path);
                var isRunning = vmrun != null ? running.Contains(VmwareImporter.Ref(safe)) : Directory.Exists(safe + ".lck");
                list.Add(VmwareLibrary.FromVmx(safe, File.ReadAllText(safe), isRunning, leases));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // skip unreadable or invalid VM path
            }
        }
        return list;
    }

    private static object ProxmoxDto(ProxmoxEntry e) => new
    {
        id = e.Id,
        name = e.Name,
        url = e.Url,
        tokenId = e.TokenId,
        hasSecret = e.TokenSecret.Length > 0,
        certFingerprint = e.CertFingerprint.Length > 0 ? ProxmoxClient.Group(ProxmoxClient.Clean(e.CertFingerprint)) : "",
        updatedAt = e.UpdatedAt
    };

    /// <summary>Which Proxmox VMs already exist as hosts (origin "connection:node:VM number").</summary>
    private HashSet<string> ImportedRefs() =>
        _vault.List().Select(s => s.ProxmoxRef).Where(r => r.Length > 0).ToHashSet();

    /// <summary>
    /// Reads a connection from the parameters. With "id" missing values (above all the secret, which never goes to the UI)
    /// are filled in from the saved connection.
    /// </summary>
    private ProxmoxEntry ProxmoxFromParams(JsonElement p)
    {
        var stored = Opt(p, "id").Length > 0 ? _vault.FindProxmox(Opt(p, "id")) : null;
        var secret = Opt(p, "tokenSecret");
        return new ProxmoxEntry
        {
            Id = stored?.Id ?? "",
            Name = Opt(p, "name").Trim(),
            Url = Str(p, "url").Trim(),
            TokenId = Str(p, "tokenId").Trim(),
            TokenSecret = secret.Length > 0 ? secret.Trim() : stored?.TokenSecret ?? "",
            CertFingerprint = ProxmoxClient.Clean(Opt(p, "certFingerprint"))
        };
    }
}
