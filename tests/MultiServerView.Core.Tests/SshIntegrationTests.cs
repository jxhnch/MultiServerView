using System.Text;
using MultiServerView.Core;
using MultiServerView.Core.Ssh;
using Xunit;

namespace MultiServerView.Core.Tests;

/// <summary>
/// Real SSH connections against a local sshd. They only run if MSV_SSH_TEST_DIR is set
/// (folder with userkey, userkey_pp = passphrase "pp-secret"; server 127.0.0.1:2222, user msvtest / testpw-123).
/// Without the variable they are reported as skipped. scripts/test-sshd.sh prepares all of it on Linux.
/// </summary>
public class SshIntegrationTests
{
    private static string? Dir => Environment.GetEnvironmentVariable("MSV_SSH_TEST_DIR");

    private static ServerEntry Server(string password = "testpw-123") => new()
    {
        Name = "local", Host = "127.0.0.1", Port = 2222, Username = "msvtest", Password = password
    };

    private static async Task<string> RunAsync(SshTerminalSession s, string command, string expected)
    {
        var output = new StringBuilder();
        var done = new TaskCompletionSource();
        s.Data += d =>
        {
            lock (output)
            {
                output.Append(Encoding.UTF8.GetString(d));
                if (output.ToString().Contains(expected)) done.TrySetResult();
            }
        };
        await s.ConnectAsync(120, 30);
        s.Write(Encoding.UTF8.GetBytes(command + "\n"));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        lock (output) return output.ToString();
    }

    private static Func<string, int, string, HostKeyTrust> Accept() =>
        (_, _, _) => HostKeyTrust.NewlyTrusted;

    [SshFact]
    public async Task Password_login_runs_a_command()
    {
        using var s = new SshTerminalSession(Server(), null, Accept());
        var output = await RunAsync(s, "echo RESULT:$((6*7))", "RESULT:42");
        Assert.Contains("RESULT:42", output);
    }

    [SshFact]
    public async Task Wrong_password_gives_friendly_error()
    {
        using var s = new SshTerminalSession(Server("wrong"), null, Accept());
        var ex = await Assert.ThrowsAsync<SshConnectException>(() => s.ConnectAsync(80, 24));
        Assert.Contains("Authentication failed", ex.Message);
    }

    [SshFact]
    public async Task Unreachable_port_gives_friendly_error()
    {
        var server = Server();
        server.Port = 1;
        using var s = new SshTerminalSession(server, null, Accept());
        var ex = await Assert.ThrowsAsync<SshConnectException>(() => s.ConnectAsync(80, 24));
        Assert.Contains("refused", ex.Message);
    }

    [SshFact]
    public async Task Ed25519_openssh_key_login_works()
    {
        var key = new KeyEntry { Name = "k", PrivateKey = File.ReadAllText(Path.Combine(Dir, "userkey")) };
        Assert.Equal("ED25519", KeyTools.Inspect(key.PrivateKey, ""));

        var server = Server("");
        server.Auth = AuthMethod.Key;
        using var s = new SshTerminalSession(server, key, Accept());
        var output = await RunAsync(s, "echo RESULT:key-$(whoami)", "RESULT:key-msvtest");
        Assert.Contains("RESULT:key-msvtest", output);
    }

    [SshFact]
    public async Task Rsa_key_with_passphrase_login_works_and_wrong_passphrase_fails()
    {
        var pem = File.ReadAllText(Path.Combine(Dir, "userkey_pp"));

        Assert.Equal("RSA", KeyTools.Inspect(pem, "pp-secret"));
        Assert.Throws<SshConnectException>(() => KeyTools.Inspect(pem, "wrong"));

        var server = Server("");
        server.Auth = AuthMethod.Key;
        using var s = new SshTerminalSession(server, new KeyEntry { PrivateKey = pem, Passphrase = "pp-secret" }, Accept());
        var output = await RunAsync(s, "echo RESULT:rsa-$((6*7))", "RESULT:rsa-42");
        Assert.Contains("RESULT:rsa-42", output);
    }

    [SshFact]
    public async Task Changed_host_key_is_rejected_with_warning()
    {
        using var s = new SshTerminalSession(Server(), null, (_, _, _) => HostKeyTrust.Mismatch);
        var ex = await Assert.ThrowsAsync<SshConnectException>(() => s.ConnectAsync(80, 24));
        Assert.Contains("host key", ex.Message);
    }

    [SshFact]
    public async Task Resize_and_close_do_not_throw()
    {
        using var s = new SshTerminalSession(Server(), null, Accept());
        string? closedReason = "not-closed";
        var closed = new TaskCompletionSource();
        s.Closed += r => { closedReason = r; closed.TrySetResult(); };
        await s.ConnectAsync(80, 24);
        s.Resize(200, 50);
        s.Write(Encoding.UTF8.GetBytes("exit\n"));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEqual("not-closed", closedReason);
    }

    /// <summary>The terminal reconnects by itself only when the connection was lost, so the two ends must be told apart.</summary>
    [SshTheory]
    [InlineData("exit\n", false)]
    [InlineData("kill -9 $PPID\n", true)]
    [InlineData("kill -TERM $PPID\n", true)]
    public async Task A_lost_connection_has_a_reason_and_a_normal_end_has_none(string command, bool lost)
    {
        using var s = new SshTerminalSession(Server(), null, Accept());
        var closed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously); // Dispose must not run inside the event
        s.Closed += r => closed.TrySetResult(r);
        await s.ConnectAsync(80, 24);
        s.Write(Encoding.UTF8.GetBytes(command));
        var reason = await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(lost, reason != null);
    }

    [SshFact]
    public async Task Input_written_at_the_same_time_arrives_exactly_once()
    {
        using var s = new SshTerminalSession(Server(), null, Accept());
        var output = new StringBuilder();
        s.Data += d => { lock (output) output.Append(Encoding.UTF8.GetString(d)); };
        await s.ConnectAsync(80, 24);
        s.Write(Encoding.UTF8.GetBytes("stty -echo; wc -c\n"));
        await Task.Delay(500);
        var line = Encoding.UTF8.GetBytes("x\n");
        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(() => s.Write(line))));
        s.Write([4]);
        for (var i = 0; i < 50; i++)
        {
            lock (output) if (output.ToString().Contains("400\r")) return;
            await Task.Delay(100);
        }
        Assert.Fail(output.ToString());
    }
}
