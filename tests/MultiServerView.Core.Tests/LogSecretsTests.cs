using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MultiServerView.Core;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class LogSecretsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("msv-log-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("mysql -u root -pS3cret! db")]
    [InlineData("mysqldump --password=S3cret! db")]
    [InlineData("tool --password S3cret! --verbose")]
    [InlineData("tool --password \"S3cret! with space\"")]
    [InlineData("PGPASSWORD='S3cret!' psql")]
    [InlineData("export API_KEY=S3cret!")]
    [InlineData("sshpass -p S3cret! ssh host")]
    [InlineData("echo S3cret! | sudo -S apt update")]
    [InlineData("echo 'root:S3cret!' | chpasswd")]
    [InlineData("sudo -S id <<< S3cret!")]
    [InlineData("curl -u admin:S3cret! https://host")]
    [InlineData("git clone https://me:S3cret!@github.com/a/b")]
    [InlineData("curl -H 'Authorization: Bearer S3cret!abcdef' https://host")]
    [InlineData("openssl enc -pass pass:S3cret!")]
    [InlineData("ConvertTo-SecureString 'S3cret!' -AsPlainText -Force")]
    [InlineData("net user bob S3cret! /add")]
    [InlineData("{\"password\":\"S3cret!\"}")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nS3cret!\n-----END OPENSSH PRIVATE KEY-----")]
    public void Secrets_in_commands_are_hidden(string command)
    {
        var shown = LogSecrets.Hide(command);
        Assert.DoesNotContain("S3cret!", shown);
        Assert.Contains("***", shown);
        Assert.Equal(shown, LogSecrets.Hide(shown));
    }

    [Theory]
    [InlineData("systemctl status nginx")]
    [InlineData("ls -la /etc/ssh && cat /var/log/syslog | tail -n 50")]
    [InlineData("mkdir -p /srv/data")]
    [InlineData("docker run -u 1000:1000 -p 80:80 nginx")]
    [InlineData("curl https://host:8443/status")]
    [InlineData("passwd --status root")]
    [InlineData("echo hello | grep h")]
    [InlineData("net user bob /delete")]
    public void Ordinary_commands_stay_readable(string command) => Assert.Equal(command, LogSecrets.Hide(command));

    [Fact]
    public void A_very_long_command_is_handled_quickly()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        LogSecrets.Hide("echo " + string.Concat(Enumerable.Repeat("mysql -x sudo -a ", 20_000)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void Entries_of_older_versions_are_cleaned_when_the_history_is_opened()
    {
        var path = Path.Combine(_dir, "history.json");
        var old = new HistoryStore(path);
        old.Record("AI tool", "mcp", true, "terminal_send {\"terminal\":\"mcp-term-1\",\"text\":\"S3cret!\"}");
        old.Record("web01", "mcp", true, "run_command: mysql -pS3cret! db");
        old.Record("web01", "ssh", true, "unchanged");

        var messages = new HistoryStore(path).List().Select(e => e.Message).ToList();

        Assert.DoesNotContain("S3cret!", File.ReadAllText(path));
        Assert.Contains("terminal_send (text removed)", messages);
        Assert.Contains("unchanged", messages);
    }

    [Fact]
    public async Task What_an_AI_tool_types_into_a_terminal_is_not_stored()
    {
        var path = Path.Combine(_dir, "history.json");
        var vault = new VaultStore(Path.Combine(_dir, "vault.msv"));
        vault.Create("test-master-123");
        vault.Upsert(new ServerEntry { Name = "web01", Host = "192.0.2.1", Username = "u" });
        var host = typeof(Bridge).Assembly;
        Func<string, JsonElement, Task<object?>> bridge = (_, _) => Task.FromResult<object?>(null);
        var screens = Activator.CreateInstance(host.GetType("MultiServerView.Host.ScreenHub")!, (Action<object>)(_ => { }));
        var type = host.GetType("MultiServerView.Host.McpAppTools")!;
        var tools = type.GetConstructors().Single().Invoke([vault, bridge, (Action<Action<object>>)(_ => { }), screens, null, null, null, new HistoryStore(path), null, null]);
        async Task<string> Call(string name, JsonObject args)
        {
            var task = (Task)type.GetMethod("CallAsync")!.Invoke(tools, [name, args, CancellationToken.None])!;
            await task;
            return task.GetType().GetProperty("Result")!.GetValue(task)!.ToString()!;
        }

        var opened = await Call("terminal_open", new JsonObject { ["host"] = "web01" });
        var id = System.Text.RegularExpressions.Regex.Match(opened, "mcp-term-[0-9a-f]+").Value;
        await Call("terminal_send", new JsonObject { ["terminal"] = id, ["text"] = "S3cret!" });
        await Call("save_snippet", new JsonObject { ["name"] = "backup", ["command"] = "mysqldump -pS3cret! db" });

        Assert.Contains(new HistoryStore(path).List(), e => e.Message.Contains("(typed text, 7 characters)"));
        Assert.DoesNotContain("S3cret!", File.ReadAllText(path));
    }
}
