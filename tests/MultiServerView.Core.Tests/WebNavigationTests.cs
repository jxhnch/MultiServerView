using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using MultiServerView.Core.Web;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

/// <summary>Address bar, back, forward and reload of the web tabs on Linux and macOS (local proxy).</summary>
public sealed class WebNavigationTests : IDisposable
{
    private readonly WebProxyHub _hub = new((_, _, _) => HostKeyTrust.Mismatch);
    private readonly List<HttpListener> _sites = new();

    private WebTarget Site(string name)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _sites.Add(listener);
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                var bytes = Encoding.UTF8.GetBytes($"<html><head></head><body>{name} {ctx.Request.RawUrl}</body></html>");
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.AddHeader("Cache-Control", "max-age=600");
                ctx.Response.AddHeader("Content-Security-Policy", "script-src 'self'");
                ctx.Response.OutputStream.Write(bytes);
                ctx.Response.Close();
            }
        });
        return WebTarget.Parse($"http://127.0.0.1:{port}/start", 0);
    }

    /// <summary>Redeems the entry address and loads the page. The cookie is sent by hand: on Windows it is "Secure", which HttpClient does not send over http.</summary>
    private static async Task<(HttpResponseMessage Response, string Body)> Load(string url)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        using var entry = await client.GetAsync(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(url), entry.Headers.Location!));
        request.Headers.Add("Cookie", entry.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        var response = await client.SendAsync(request);
        return (response, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Another_page_of_the_device_uses_the_same_proxy_and_keeps_the_fragment()
    {
        var device = Site("device");
        var first = new Uri(_hub.Open("tab", device, device.Host, device.Port, "admin", "s3cret"));
        var url = _hub.Navigate("tab", device.Origin + "/status?a=1#v1")!;
        Assert.Equal(first.Authority, new Uri(url).Authority);
        Assert.EndsWith("?to=" + Uri.EscapeDataString("/status?a=1#v1"), url);
        var (response, body) = await Load(url);
        Assert.Contains("device /status?a=1", body);
        Assert.Contains("s3cret", body);
        Assert.Contains(WebRewriter.NavigationJs, body);
        Assert.Contains(WebRewriter.ScriptSha256(WebRewriter.NavigationJs), response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-cache", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public void Another_site_is_never_shown_through_the_proxy()
    {
        var device = Site("device");
        _hub.Open("tab", device, device.Host, device.Port, "admin", "s3cret");
        Assert.Null(_hub.Navigate("tab", "https://example.ch/a"));
        Assert.Null(_hub.Navigate("tab", $"http://127.0.0.1:{device.Port + 1}/"));
    }

    [Fact]
    public async Task A_closed_tab_answers_nothing()
    {
        var device = Site("device");
        _hub.Open("tab", device, device.Host, device.Port, "", "");
        var url = _hub.Navigate("tab", device.Origin + "/")!;
        _hub.Close("tab");
        Assert.Null(_hub.Device("tab"));
        Assert.Throws<KeyNotFoundException>(() => _hub.Navigate("tab", device.Origin + "/"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Load(url));
    }

    [Theory]
    [InlineData("fw.lan/status#a", "https://fw.lan:8443/status#a")]
    [InlineData("FW.lan:8443/x", "https://fw.lan:8443/x")]
    [InlineData("https://fw.lan:8443/x", "https://fw.lan:8443/x")]
    [InlineData("https://fw.lan/x", null)]
    [InlineData("http://fw.lan:8443/x", null)]
    [InlineData("fw.lan:9000", null)]
    [InlineData("other.lan", null)]
    [InlineData("javascript:alert(1)", null)]
    public void A_typed_address_on_the_device_is_recognized(string typed, string? expected)
    {
        Assert.Equal(expected != null, WebAddress.TryOnDevice(typed, WebTarget.Parse("https://fw.lan:8443", 0), out var address));
        Assert.Equal(expected ?? "", address);
    }

    public void Dispose()
    {
        _hub.Dispose();
        foreach (var site in _sites) site.Close();
    }
}
