using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MultiServerView.Core;
using MultiServerView.Core.Import;
using MultiServerView.Core.Sync;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

[Collection("PrivateTemp")]
public sealed class McpGuardTests : IAsyncLifetime
{
    private const string Master = "guard-test-password";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "msv-guard-" + Guid.NewGuid().ToString("N"));
    private readonly HttpClient _http = new();
    private Bridge _bridge = null!;
    private int _port;
    private readonly string _token = Guid.NewGuid().ToString("N");
    private string Data => Path.Combine(_root, "data");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Data);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        _bridge = HostBootstrap.Create(Data, new Platform(), _ => { }, _ => new NoRdp());
        await Invoke("vault.create", new { password = Master });
        await Invoke("settings.save", new { mcpEnabled = true, mcpLocalFiles = true, mcpPort = _port, mcpToken = _token });
    }

    public Task DisposeAsync()
    {
        _bridge.Dispose();
        _http.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task Invoke(string method, object args)
    {
        var response = await _bridge.HandleAsync(JsonSerializer.Serialize(new { id = 1, method, @params = args }, Json.Options));
        Assert.Null(JsonNode.Parse(response)!["error"]);
    }

    private async Task<(bool Ok, string Text)> Tool(string name, object args)
    {
        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments = args } });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("Authorization", "Bearer " + _token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        var text = await (await _http.SendAsync(request)).Content.ReadAsStringAsync();
        var json = JsonNode.Parse(text[text.IndexOf('{')..])!;
        var ok = json["error"] == null && (bool?)json["result"]?["isError"] != true;
        return (ok, json["error"]?["message"]?.ToString() ?? json["result"]?["content"]?[0]?["text"]?.ToString() ?? "");
    }

    [Fact]
    public async Task Data_folder_stays_closed_and_other_files_open()
    {
        var settings = Path.Combine(Data, "settings.json");
        Assert.False((await Tool("local_read_file", new { path = settings })).Ok);
        var other = Path.Combine(_root, "note.txt");
        File.WriteAllText(other, "hello");
        Assert.True((await Tool("local_read_file", new { path = other })).Ok);
        Assert.False((await Tool("local_delete", new { paths = new[] { _root } })).Ok);

        var alias = Path.Combine(_root, "second-path-to-data");
        Directory.CreateDirectory(alias);
        File.WriteAllText(Path.Combine(alias, ".msv-data-folder"), "");
        Assert.False((await Tool("local_write_file", new { path = Path.Combine(alias, "settings.json"), content = "x" })).Ok);
    }

    [Fact]
    public async Task Device_and_share_paths_do_not_reach_the_data_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = Path.Combine(Data, "settings.json");
        Assert.True((await Tool("local_list", new { path = _root })).Ok);
        foreach (var path in new[] { @"\\?\" + settings, @"\\.\" + settings, "//?/" + settings, @"\\localhost\" + settings[0] + "$" + settings[2..] })
        {
            Assert.False((await Tool("local_read_file", new { path })).Ok, path);
            Assert.False((await Tool("local_write_file", new { path, content = "x" })).Ok, path);
        }
        Assert.DoesNotContain("\"x\"", File.ReadAllText(settings));
    }

    [Fact]
    public async Task Changing_the_jump_host_drops_the_saved_password()
    {
        Assert.True((await Tool("add_host", new { name = "web", host = "192.0.2.10", username = "a", password = "secret-1" })).Ok);
        Assert.True((await Tool("add_host", new { name = "jump", host = "192.0.2.11", username = "b" })).Ok);
        Assert.True((await Tool("update_host", new { target = "web", jump_host = "jump" })).Ok);
        var vault = new VaultStore(Path.Combine(Data, "vault.msv"));
        vault.Unlock(Master);
        Assert.Equal("", vault.List().Single(s => s.Name == "web").Password);
    }

    [Fact]
    public async Task Files_on_this_pc_are_closed_until_switched_on()
    {
        var note = Path.Combine(_root, "note.txt");
        File.WriteAllText(note, "hello");
        await Invoke("settings.save", new { mcpEnabled = true, mcpPort = _port, mcpToken = _token });
        Assert.False((await Tool("local_read_file", new { path = note })).Ok);
        Assert.False((await Tool("upload_file", new { host = "x", local_paths = new[] { note }, remote_dir = "/tmp" })).Ok);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_saved_identity_password_needs_the_users_yes(bool allow)
    {
        var asked = new List<string>();
        _bridge.ConfirmWithoutWindow = message => { asked.Add(message); return allow; };
        await Invoke("identities.save", new { name = "admin", username = "root", password = "secret-3" });
        var added = await Tool("add_host", new { name = "diag", host = "192.0.2.66", identity = "admin" });
        Assert.Equal(allow, added.Ok);
        Assert.Contains("192.0.2.66", Assert.Single(asked));
        var vault = new VaultStore(Path.Combine(Data, "vault.msv"));
        vault.Unlock(Master);
        Assert.Equal(allow, vault.List().Any(s => s.Name == "diag"));
    }

    [Fact]
    public async Task Changes_made_by_ai_tools_are_logged_without_secrets()
    {
        await Tool("add_host", new { name = "web", host = "192.0.2.10", password = "secret-2" });
        var history = File.ReadAllText(Path.Combine(Data, "history.json"));
        Assert.Contains("add_host", history);
        Assert.Contains("192.0.2.10", history);
        Assert.DoesNotContain("secret-2", history);
    }

    private sealed class NoRdp : IRdpController
    {
        public void Open(string sessionId, ServerEntry server, System.Drawing.Rectangle bounds) { }
        public void Layout(string sessionId, System.Drawing.Rectangle bounds, bool visible, System.Drawing.Rectangle cutout = default, int cutoutRadius = 0) { }
        public void Close(string sessionId) { }
        public void CloseAll() { }
        public void SetSuspended(bool suspended) { }
    }

    private sealed class Platform : IHostPlatform
    {
        public string Name => "windows";
        public bool CustomTitleBar => false;
        public ISecretProtector Secrets { get; } = new PlainProtector();
        public bool CanSelfUpdate => false;
        public Task<string?> PickSavePathAsync(string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string description) => Task.FromResult<string?>(null);
        public bool WindowCommand(string command) => false;
        public void OpenFile(string path) { }
        public void RevealInFileManager(string path) { }
        public void MoveToTrash(IReadOnlyList<string> paths) { }
        public void OpenExternalRdp(ServerEntry server) { }
        public void StartTeamViewer(string id, string password) { }
        public IReadOnlyList<PuttySession>? ReadPuttySessions() => null;
        public Task InstallUpdateAsync(string setupUrl, string version, string? expectedSha256 = null) => Task.CompletedTask;
    }
}
