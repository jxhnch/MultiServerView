using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

/// <summary>The check before an RDP session in the app: a small server that behaves like xrdp up to the TLS handshake.</summary>
public sealed class RdpWebProxyTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate;
    private volatile byte _protocol = 1;

    public RdpWebProxyTests()
    {
        using var key = RSA.Create(2048);
        using var own = new CertificateRequest("CN=xrdp-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        _certificate = new X509Certificate2(own.Export(X509ContentType.Pfx));
        _listener.Start();
        _ = Task.Run(ServeAsync);
    }

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private async Task ServeAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.ReadExactlyAsync(new byte[19]);
            await stream.WriteAsync(new byte[] { 3, 0, 0, 19, 14, 0xD0, 0, 0, 0x12, 0x34, 0, 2, 1, 8, 0, _protocol, 0, 0, 0 });
            using var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(_certificate);
            await tls.ReadAsync(new byte[1]);
        }
        catch (Exception) { /* the client hung up */ }
    }

    [Fact]
    public async Task An_unknown_certificate_is_reported_with_the_message_that_asks_the_person()
    {
        using var proxy = new RdpWebProxy((_, _, _) => HostKeyTrust.Unconfirmed);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.CheckServerAsync("127.0.0.1", Port, "kali", 3389));
        Assert.Equal(VaultStore.UnknownHostMessage("rdp/kali", 3389), ex.Message);
    }

    [Fact]
    public async Task A_changed_certificate_is_named()
    {
        using var proxy = new RdpWebProxy((_, _, _) => HostKeyTrust.Mismatch);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.CheckServerAsync("127.0.0.1", Port, "kali", 3389));
        Assert.Contains("The RDP certificate of kali changed", ex.Message);
    }

    [Fact]
    public async Task A_trusted_certificate_passes()
    {
        var asked = "";
        using var proxy = new RdpWebProxy((host, port, _) => { asked = $"{host}:{port}"; return HostKeyTrust.Trusted; });
        await proxy.CheckServerAsync("127.0.0.1", Port, "kali", 3389);
        Assert.Equal("rdp/kali:3389", asked);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(8, true)]
    public async Task Tells_whether_the_server_wants_credssp(byte protocol, bool expected)
    {
        _protocol = protocol;
        using var proxy = new RdpWebProxy((_, _, _) => HostKeyTrust.Trusted);
        Assert.Equal(expected, await proxy.CheckServerAsync("127.0.0.1", Port, "kali", 3389));
    }

    public void Dispose()
    {
        _listener.Stop();
        _certificate.Dispose();
    }
}
