using MultiServerView.Core;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class OpenTabsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("msv-tabs").FullName;
    private string FilePath => Path.Combine(_dir, "tabs.json");

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Tabs_are_the_same_after_a_restart()
    {
        new OpenTabsStore(FilePath).Save(new OpenTabs([new SavedTab("session", ["a"]), new SavedTab("split", ["a", "b"]), new SavedTab("sftp", ["b"])], 1));

        var loaded = new OpenTabsStore(FilePath).Load();
        Assert.Equal(["session", "split", "sftp"], loaded.Tabs.Select(t => t.Kind));
        Assert.Equal(["a", "b"], loaded.Tabs[1].Servers);
        Assert.Equal(1, loaded.Active);
    }

    [Fact]
    public void Nothing_saved_means_no_tabs() => Assert.Empty(new OpenTabsStore(FilePath).Load().Tabs);

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ broken")]
    [InlineData("{\"active\":0}")]
    [InlineData("{\"tabs\":[null],\"active\":0}")]
    [InlineData("{\"tabs\":[{\"kind\":\"session\"}],\"active\":0}")]
    [InlineData("{\"tabs\":[{\"kind\":\"session\",\"servers\":[]}],\"active\":0}")]
    [InlineData("{\"tabs\":[{\"kind\":\"other\",\"servers\":[\"a\"]}],\"active\":0}")]
    public void A_damaged_file_does_not_stop_the_start(string content)
    {
        File.WriteAllText(FilePath, content);
        Assert.Empty(new OpenTabsStore(FilePath).Load().Tabs);
    }

    [Fact]
    public void A_shown_tab_that_does_not_exist_means_the_host_list()
    {
        File.WriteAllText(FilePath, "{\"tabs\":[{\"kind\":\"session\",\"servers\":[\"a\"]}],\"active\":7}");
        Assert.Equal(-1, new OpenTabsStore(FilePath).Load().Active);
    }
}
