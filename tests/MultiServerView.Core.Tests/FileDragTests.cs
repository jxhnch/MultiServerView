using MultiServerView.Core.Sftp;
using MultiServerView.Host;
using Xunit;

namespace MultiServerView.Core.Tests;

/// <summary>Files dragged out of the window (see FileDrag). Not at the same time as tests that close a bridge: that empties the same folder.</summary>
[Collection("PrivateTemp")]
public class FileDragTests
{
    private sealed class Folder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("msv-drag-").FullName;
        public string this[string name] => System.IO.Path.Combine(Path, name);
        public void Dispose() => Directory.Delete(Path, true);
    }

    [Fact]
    public void A_folder_is_moved_with_everything_inside()
    {
        using var temp = new Folder();
        Directory.CreateDirectory(temp["from/a/b"]);
        File.WriteAllText(temp["from/one.txt"], "1");
        File.WriteAllText(temp["from/a/b/two.txt"], "2");
        FileDrag.MoveTo(temp["from"], temp["to"]);
        Assert.Equal("1", File.ReadAllText(temp["to/one.txt"]));
        Assert.Equal("2", File.ReadAllText(temp["to/a/b/two.txt"]));
    }

    [Fact]
    public void An_existing_file_is_not_replaced()
    {
        using var temp = new Folder();
        File.WriteAllText(temp["new.txt"], "new");
        File.WriteAllText(temp["old.txt"], "old");
        Assert.Throws<IOException>(() => FileDrag.MoveTo(temp["new.txt"], temp["old.txt"]));
        Assert.Equal("old", File.ReadAllText(temp["old.txt"]));
    }

    [Fact]
    public void Only_folders_of_this_window_are_removed_when_it_is_locked()
    {
        const string kind = "drag-test";
        var own = PrivateTemp.NewFolder(kind);
        var other = Path.Combine(Path.GetDirectoryName(own)!, "of-another-window");
        Directory.CreateDirectory(other);
        try
        {
            PrivateTemp.RemoveOwn(kind);
            Assert.False(Directory.Exists(own));
            Assert.True(Directory.Exists(other));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(other)!, true);
        }
    }

    [Fact]
    public void Server_names_cannot_leave_the_download_folder() =>
        Assert.Throws<InvalidOperationException>(() => FileDrag.LocalPath(new FileDragItem("/x/..", "..", true), Path.GetTempPath()));

    [Fact]
    public void Progress_is_limited_and_never_goes_back()
    {
        var seen = new List<TransferProgress>();
        var gate = new ProgressGate(seen.Add);
        for (var i = 0; i < 1000; i++) gate.Report(new TransferProgress("a", i, 1000, false));
        gate.Report(new TransferProgress("a", 1000, 1000, true));
        gate.Report(new TransferProgress("a", 500, 1000, false));
        Assert.True(seen.Count < 100);
        Assert.Equal(seen.OrderBy(p => p.Done), seen);
        Assert.True(seen[^1].Finished);
    }

    [SshFact]
    public async Task Server_files_are_downloaded_after_the_drop_and_the_state_is_reported()
    {
        using var session = new SftpSession(new ServerEntry { Name = "local", Host = "127.0.0.1", Port = 2222, Username = "msvtest", Password = Environment.GetEnvironmentVariable("MSV_SSH_TEST_PASSWORD") ?? "testpw-123" }, null,
            (_, _, _) => HostKeyTrust.NewlyTrusted);
        await session.ConnectAsync();
        var remote = "/tmp/msv-drag-" + Guid.NewGuid().ToString("N");
        await session.MakeDirAsync(remote);
        await session.WriteTextAsync(remote + "/a.txt", "hello", "lf", false, 0, 0, force: true);

        using var temp = new Folder();
        var states = new List<string>();
        var file = new FileDragItem(remote + "/a.txt", "a.txt", false);
        var missing = new FileDragItem(remote + "/b.txt", "b.txt", false);
        var drag = new FileDrag(new[] { file, missing }, session, _ => { }, (state, _) => states.Add(state), (_, _, _) => { }, CancellationToken.None);

        await drag.DownloadToAsync(file, temp["chosen name.txt"]);
        Assert.Equal("hello", File.ReadAllText(temp["chosen name.txt"]));
        Assert.Equal(new[] { "running", "done" }, states);

        await Assert.ThrowsAnyAsync<Exception>(() => drag.DownloadToAsync(missing, temp["b.txt"]));
        Assert.Equal("error", states[^1]);
        Assert.False(File.Exists(temp["b.txt"]));
        await session.DeleteAsync(remote);
    }
}
