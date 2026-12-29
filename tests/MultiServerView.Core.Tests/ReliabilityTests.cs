using MultiServerView.Core;
using MultiServerView.Core.Ssh;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class ReliabilityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("msv-rel-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string PathOf(string name) => Path.Combine(_dir, name);

    [Fact]
    public void A_failed_write_keeps_the_old_file_and_leaves_nothing_behind()
    {
        var target = PathOf("folder");
        Directory.CreateDirectory(target);
        Assert.ThrowsAny<Exception>(() => AtomicFile.Write(target, [1, 2, 3]));
        Assert.Single(Directory.GetFileSystemEntries(_dir));

        AtomicFile.Write(PathOf("a"), [1]);
        AtomicFile.Write(PathOf("a"), [2, 3]);
        Assert.Equal([2, 3], File.ReadAllBytes(PathOf("a")));
        Assert.Equal(2, Directory.GetFileSystemEntries(_dir).Length);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOf("a")));
    }

    [Fact]
    public void The_vault_is_copied_once_a_day_and_the_copy_opens()
    {
        var store = new VaultStore(PathOf("vault.msv"));
        store.Create("master-pw-1");
        store.Upsert(new ServerEntry { Name = "first", Host = "a" });
        store.Upsert(new ServerEntry { Name = "second", Host = "b" });

        var copy = Assert.Single(Directory.GetFiles(_dir, "vault.msv.daily-*"));
        File.Copy(copy, PathOf("restored.msv"));
        var restored = new VaultStore(PathOf("restored.msv"));
        restored.Unlock("master-pw-1");
        Assert.Empty(restored.List());
    }

    [Fact]
    public void Only_seven_daily_copies_are_kept_and_none_after_a_new_master_password()
    {
        for (var day = 10; day < 20; day++) File.WriteAllText(PathOf($"vault.msv.daily-202001{day}"), "old");
        var store = new VaultStore(PathOf("vault.msv"));
        store.Create("master-pw-1");
        store.Upsert(new ServerEntry { Name = "first", Host = "a" });
        Assert.Equal(7, Directory.GetFiles(_dir, "vault.msv.daily-*").Length);

        store.ChangePassword("master-pw-1", "master-pw-2");
        Assert.Empty(Directory.GetFiles(_dir, "vault.msv.daily-*"));
    }

    [Fact]
    public void Terminal_output_stays_in_order_and_complete_with_a_slow_receiver()
    {
        for (var run = 0; run < 40; run++)
        {
            var session = new FakeSession();
            var received = new List<int>();
            var count = 0;
            using var pump = new SshPump(session, data =>
            {
                if (Interlocked.Increment(ref count) % 3 == 1) Thread.Sleep(2);
                lock (received) for (var i = 0; i < data.Length; i += 4) received.Add(BitConverter.ToInt32(data, i));
            });
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var sent = 0;
            while (watch.ElapsedMilliseconds < 40) { session.Push(BitConverter.GetBytes(sent++)); Thread.SpinWait(2000); }
            pump.Flush();
            lock (received) Assert.Equal(Enumerable.Range(0, sent), received);
        }
    }

    private ExternalEdit Edit(string file, List<string> uploads, Func<Exception?>? fail = null, Action<string?>? saved = null) =>
        new(file, async path =>
        {
            if (fail?.Invoke() is { } error) throw error;
            var text = await File.ReadAllTextAsync(path);
            lock (uploads) uploads.Add(text);
        }, saved ?? (_ => { }));

    [Fact]
    public async Task Closing_right_after_saving_still_uploads()
    {
        var folder = Directory.CreateDirectory(PathOf("edit")).FullName;
        var file = Path.Combine(folder, "nginx.conf");
        File.WriteAllText(file, "old");
        var uploads = new List<string>();
        var edit = Edit(file, uploads);
        File.WriteAllText(file, "new content");

        Assert.Null(await edit.CloseAsync());
        Assert.Equal("new content", Assert.Single(uploads));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task A_save_that_cannot_be_uploaded_stays_on_this_computer()
    {
        var folder = Directory.CreateDirectory(PathOf("edit")).FullName;
        var file = Path.Combine(folder, "nginx.conf");
        File.WriteAllText(file, "old");
        var edit = Edit(file, [], () => new InvalidOperationException("connection lost"));
        File.WriteAllText(file, "new content");

        Assert.Contains("connection lost", await edit.CloseAsync());
        Assert.Equal("new content", File.ReadAllText(file));
    }

    [Fact]
    public async Task Every_save_is_uploaded_once_and_an_unchanged_file_never()
    {
        var folder = Directory.CreateDirectory(PathOf("edit")).FullName;
        var file = Path.Combine(folder, "nginx.conf");
        File.WriteAllText(file, "old");
        var uploads = new List<string>();
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var edit = Edit(file, uploads, saved: done.SetResult);
        File.WriteAllText(file, "new content");

        Assert.Null(await done.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(await edit.CloseAsync());
        Assert.Single(uploads);
    }

    private sealed class FakeSession : ITerminalSession
    {
        public event Action<byte[]>? Data;
        public event Action<string?>? Closed { add { } remove { } }
        public event Action<string>? Info { add { } remove { } }
        public void Push(byte[] data) => Data?.Invoke(data);
        public Task ConnectAsync(uint columns, uint rows, CancellationToken ct = default) => Task.CompletedTask;
        public void Write(byte[] data) { }
        public void Resize(uint columns, uint rows) { }
        public Task<string?> RunCommandAsync(string command, TimeSpan timeout) => Task.FromResult<string?>(null);
        public Task<string> DetectOsAsync() => Task.FromResult("");
        public void Dispose() { }
    }
}
