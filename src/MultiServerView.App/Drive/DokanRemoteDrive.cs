using DokanNet;
using DokanNet.Logging;
using MultiServerView.Core.Sftp;
using MultiServerView.Host;

namespace MultiServerView.App.Drive;

internal sealed class DokanRemoteDrive : IRemoteDrive
{
    private sealed record OpenDrive(string Letter, DokanInstance Instance);

    private readonly object _gate = new();
    private readonly Dictionary<string, OpenDrive> _mounts = new();
    private Dokan? _dokan;

    public bool IsAvailable(out string reason)
    {
        if (File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "dokan2.sys")))
        {
            reason = "";
            return true;
        }
        reason = "The Dokan driver is not installed. Install Dokan_x64.msi from https://github.com/dokan-dev/dokany/releases (one time, needs administrator rights), then try again.";
        return false;
    }

    public string? Mounted(string key)
    {
        lock (_gate)
        {
            if (!_mounts.TryGetValue(key, out var mount)) return null;
            if (mount.Instance.IsFileSystemRunning()) return mount.Letter + ":\\";
            _mounts.Remove(key);
            return null;
        }
    }

    public string Mount(string key, string label, SftpSession session)
    {
        lock (_gate)
        {
            if (Mounted(key) is { } existing) return existing;
            var letter = FreeLetter();
            _dokan ??= new Dokan(new NullLogger());
            var fileSystem = new SftpDokanFileSystem(session.RawClient, string.IsNullOrWhiteSpace(label) ? "SFTP" : label);
            var instance = new DokanInstanceBuilder(_dokan)
                .ConfigureOptions(o =>
                {
                    o.Options = DokanOptions.RemovableDrive | DokanOptions.CurrentSession;
                    o.MountPoint = letter + ":\\";
                    o.AllocationUnitSize = 4096;
                    o.SectorSize = 512;
                    o.TimeOut = TimeSpan.FromSeconds(60);
                })
                .Build(fileSystem);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!Directory.Exists(letter + ":\\") && DateTime.UtcNow < deadline) Thread.Sleep(100);
            if (!Directory.Exists(letter + ":\\"))
            {
                instance.Dispose();
                throw new InvalidOperationException("The drive did not appear. Is another program using the Dokan driver?");
            }
            _mounts[key] = new OpenDrive(letter, instance);
            return letter + ":\\";
        }
    }

    public void Unmount(string key)
    {
        OpenDrive? mount;
        lock (_gate)
        {
            if (!_mounts.Remove(key, out mount)) return;
        }
        try { mount.Instance.Dispose(); }
        catch (Exception ex) when (ex is DokanException or ObjectDisposedException or InvalidOperationException) { }
    }

    private string FreeLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (var c = 'A'; c <= 'Z'; c++)
            if (Directory.Exists(c + ":\\") || File.Exists(c + ":\\")) used.Add(c);
        using (var network = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Network"))
            foreach (var name in network?.GetSubKeyNames() ?? [])
                if (name.Length == 1) used.Add(char.ToUpperInvariant(name[0]));
        using (var devices = Microsoft.Win32.Registry.LocalMachine.OpenSubKey("SYSTEM\\MountedDevices"))
            foreach (var name in devices?.GetValueNames() ?? [])
                if (name.StartsWith("\\DosDevices\\", StringComparison.OrdinalIgnoreCase) && name.Length == 14) used.Add(char.ToUpperInvariant(name[12]));
        foreach (var m in _mounts.Values) used.Add(m.Letter[0]);
        for (var c = 'Z'; c >= 'D'; c--)
            if (!used.Contains(c)) return c.ToString();
        throw new InvalidOperationException("No free drive letter is left.");
    }
}
