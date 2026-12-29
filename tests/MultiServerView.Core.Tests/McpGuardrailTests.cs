using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MultiServerView.Core;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class McpGuardrailTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "msv-" + Guid.NewGuid().ToString("N"));
    private readonly VaultStore _vault;
    private readonly List<string> _calls = [];
    private readonly List<string> _asked = [];
    private Action<object> _tap = _ => { };
    private bool _allow;

    public McpGuardrailTests()
    {
        Directory.CreateDirectory(_dir);
        _vault = new VaultStore(Path.Combine(_dir, "vault.msv"));
        _vault.Create("test-master-123");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private McpAppTools Tools() => new(_vault, (method, _) => { _calls.Add(method); return Task.FromResult<object?>(null); }, tap => _tap = tap, new ScreenHub(_ => { }),
        confirm: (key, _, _) => { _asked.Add(key); return Task.FromResult(_allow); });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forgetting_a_server_key_needs_a_yes(bool allow)
    {
        _allow = allow;
        var error = await Record.ExceptionAsync(() => Tools().CallAsync("remove_known_host", new JsonObject { ["id"] = "web01:22" }, CancellationToken.None));
        Assert.Equal(allow, error == null);
        Assert.Equal(allow, _calls.Contains("knownhosts.remove"));
        Assert.Single(_asked);
    }

    [Theory]
    [InlineData(ForwardType.Remote, false)]
    [InlineData(ForwardType.Local, true)]
    public async Task Only_remote_forwards_need_a_yes(ForwardType type, bool started)
    {
        var host = _vault.Upsert(new ServerEntry { Name = "web01", Host = "192.0.2.1" });
        _vault.UpsertForward(new PortForwardEntry { Id = "f1", Name = "rule", ServerId = host.Id, Type = type, BindPort = 8080, DestHost = "127.0.0.1", DestPort = 80 });
        var error = await Record.ExceptionAsync(() => Tools().CallAsync("start_forward", new JsonObject { ["rule"] = "rule" }, CancellationToken.None));
        Assert.Equal(started, error == null);
        Assert.Equal(started, _calls.Contains("forwards.start"));
        Assert.Equal(started ? 0 : 1, _asked.Count);
    }

    [Theory]
    [InlineData("99")]
    [InlineData("1")]
    public async Task A_number_is_not_a_protocol(string protocol)
    {
        var host = new JsonObject { ["name"] = "x", ["host"] = "192.0.2.1", ["protocol"] = protocol };
        await Assert.ThrowsAsync<ArgumentException>(() => Tools().CallAsync("add_host", host, CancellationToken.None));
        Assert.Empty(_calls);
    }

    private McpAppTools AndroidTools(bool localFiles, string? screenOf = null) => new(_vault,
        (method, p) => { _calls.Add(method + p); return Task.FromResult<object?>(null); }, tap => _tap = tap, new ScreenHub(_ => { }), localFiles: () => localFiles,
        android: new AndroidService(_vault, (_, _, _) => HostKeyTrust.Trusted, _ => null, new HistoryStore(Path.Combine(_dir, "history.json"))), androidHostOfScreen: _ => screenOf);

    [Fact]
    public async Task Android_tools_that_use_files_of_this_pc_need_the_file_switch()
    {
        string[] tools = ["android_push", "android_pull", "android_install"];
        Assert.All(tools, t => Assert.True(AndroidTools(true).Has(t)));
        Assert.All(tools, t => Assert.False(AndroidTools(false).Has(t)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => AndroidTools(false).CallAsync("android_push", new JsonObject(), CancellationToken.None));
        Assert.Contains("files on this PC", error.Message);
        Assert.True(AndroidTools(false).Has("android_tap"));
    }

    [Fact]
    public async Task A_device_the_user_did_not_allow_cannot_be_used()
    {
        var host = _vault.Upsert(new ServerEntry { Name = "phone", Host = "R58M12ABCDE", Protocol = Protocol.Android });
        var tools = AndroidTools(true, screenOf: host.Id);
        foreach (var name in new[] { "android_screenshot", "terminal_open", "screen_open" })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.CallAsync(name, new JsonObject { ["host"] = "phone" }, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.CallAsync("screen_screenshot", new JsonObject { ["screen"] = "tab the user opened" }, CancellationToken.None));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Another_address_takes_the_permission_for_the_device_away()
    {
        _vault.Upsert(new ServerEntry { Name = "phone", Host = "R58M12ABCDE", Protocol = Protocol.Android, AiAccess = true });
        await AndroidTools(true).CallAsync("update_host", new JsonObject { ["target"] = "phone", ["notes"] = "x" }, CancellationToken.None);
        await AndroidTools(true).CallAsync("update_host", new JsonObject { ["target"] = "phone", ["host"] = "OTHER" }, CancellationToken.None);
        Assert.Contains("\"aiAccess\":true", _calls[0]);
        Assert.Contains("\"aiAccess\":false", _calls[1]);
    }

    [Fact]
    public async Task A_character_split_over_two_chunks_stays_whole()
    {
        _vault.Upsert(new ServerEntry { Name = "web01", Host = "192.0.2.1", Username = "u" });
        var tools = Tools();
        var opened = await tools.CallAsync("terminal_open", new JsonObject { ["host"] = "web01" }, CancellationToken.None);
        var id = Regex.Match(opened.Text, "mcp-term-[0-9a-f]+").Value;
        var bytes = Encoding.UTF8.GetBytes("Grüezi");
        _tap(new { @event = "ssh.data", sessionId = id, data = Convert.ToBase64String(bytes[..3]) });
        _tap(new { @event = "ssh.data", sessionId = id, data = Convert.ToBase64String(bytes[3..]) });
        var read = await tools.CallAsync("terminal_read", new JsonObject { ["terminal"] = id }, CancellationToken.None);
        Assert.Equal("Grüezi", JsonNode.Parse(read.Text)!["output"]!.GetValue<string>());
    }
}
