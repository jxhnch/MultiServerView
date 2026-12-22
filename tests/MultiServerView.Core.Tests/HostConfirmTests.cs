using MultiServerView.Core;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class HostConfirmTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "msv-hostkey-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Looking_at_an_unknown_server_does_not_trust_it()
    {
        Directory.CreateDirectory(_dir);
        var vault = new VaultStore(Path.Combine(_dir, "vault.msv"));
        vault.Create("host-key-password");
        Assert.Equal(HostKeyTrust.Unconfirmed, vault.PeekHostKey("Server", 22, "SHA256:a"));
        Assert.Empty(vault.ListKnownHosts());
        vault.CheckHostKey("server", 22, "SHA256:a");
        Assert.Equal(HostKeyTrust.Trusted, vault.PeekHostKey("SERVER", 22, "SHA256:a"));
        Assert.Equal(HostKeyTrust.Mismatch, vault.PeekHostKey("server", 22, "SHA256:b"));
    }

    [Fact]
    public void Old_settings_get_the_rdp_warning_once_and_keep_a_later_no()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{\"rdpWarnOnCertificate\":false}");
        var store = new AppSettingsStore(path);
        Assert.True(store.Current.RdpWarnOnCertificate);
        Assert.False(store.Current.McpLocalFiles);
        var changed = store.Current;
        changed.RdpWarnOnCertificate = false;
        store.Save(changed);
        Assert.False(new AppSettingsStore(path).Current.RdpWarnOnCertificate);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
