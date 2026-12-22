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

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
