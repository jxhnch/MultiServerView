using System.Net;
using System.Net.Sockets;
using MultiServerView.Core.Net;
using Xunit;

namespace MultiServerView.Core.Tests;

public class HostDiagnosisTests
{
    [Theory]
    [InlineData("{\"BackendState\":\"NoState\"}", Tailscale.NotStarted)]
    [InlineData("{\"BackendState\":\"Stopped\"}", Tailscale.Off)]
    [InlineData("{\"BackendState\":\"NeedsLogin\"}", Tailscale.Login)]
    [InlineData("{\"BackendState\":\"Starting\"}", Tailscale.Starting)]
    [InlineData("{\"BackendState\":\"Running\"}", Tailscale.Running)]
    [InlineData("failed to connect to local Tailscale service", Tailscale.NotStarted)]
    [InlineData("", Tailscale.NotStarted)]
    public void Tailscale_states_are_understood(string json, string expected) => Assert.Equal(expected, Tailscale.Parse(json).State);

    [Theory]
    [InlineData("10.10.1.14", false, "router")]
    [InlineData("10.10.1.14", true, "")]
    [InlineData("192.168.0.5", false, "")]
    [InlineData("kali.lan", false, "")]
    public void An_offline_router_is_named_only_for_its_own_network(string host, bool online, string expected)
    {
        var json = "{\"BackendState\":\"Running\",\"Peer\":{\"a\":{\"HostName\":\"exit\",\"Online\":false,\"AllowedIPs\":[\"0.0.0.0/0\"]},"
                   + "\"b\":{\"HostName\":\"router\",\"Online\":" + (online ? "true" : "false") + ",\"AllowedIPs\":[\"100.64.0.2/32\",\"10.10.1.0/24\"]}}}";
        Assert.Equal(expected, Tailscale.Parse(json, host).OfflineRouter);
    }

    [Fact]
    public void A_tunnel_that_is_off_is_named_and_can_be_switched_on()
    {
        var d = HostDiagnosis.Explain(Reachability.Down, "10.10.1.14", 3389, Protocol.Rdp, new TailscaleStatus(Tailscale.Off));
        Assert.Contains("10.10.1.14", d.Message);
        Assert.Contains("Tailscale is switched off", d.Hint);
        Assert.True(d.CanStartTailscale);
    }

    [Theory]
    [InlineData(Tailscale.Running)]
    [InlineData(Tailscale.Missing)]
    [InlineData(Tailscale.Login)]
    public void No_start_button_when_starting_would_not_help(string state) =>
        Assert.False(HostDiagnosis.Explain(Reachability.Down, "a", 3389, Protocol.Rdp, new TailscaleStatus(state)).CanStartTailscale);

    [Fact]
    public async Task A_refused_port_points_to_the_service_and_an_open_one_says_nothing()
    {
        Assert.Contains("xrdp", HostDiagnosis.Explain(Reachability.Closed, "a", 3389, Protocol.Rdp, new TailscaleStatus(Tailscale.Missing)).Hint);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var server = new ServerEntry { Protocol = Protocol.Rdp, Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
            var d = await HostDiagnosis.RunAsync(server, TimeSpan.FromSeconds(3));
            Assert.Equal(Reachability.Up, d.State);
            Assert.Equal("", d.Message);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task Behind_a_jump_host_nothing_is_claimed() =>
        Assert.Equal("unknown", (await HostDiagnosis.RunAsync(new ServerEntry { Protocol = Protocol.Rdp, Host = "a", JumpHostId = "x" }, TimeSpan.FromSeconds(1))).State);
}
