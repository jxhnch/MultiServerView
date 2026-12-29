using MultiServerView.Core.Update;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class InstalledVersionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "msv-version-" + Guid.NewGuid().ToString("N"));
    private InstalledVersion Store => new(Path.Combine(_dir, "last-version.txt"));

    [Fact]
    public void An_update_is_reported_exactly_once()
    {
        Assert.Null(Store.TakeUpdate("1.20.1", false));
        Assert.Equal("1.21.0", Store.TakeUpdate("1.21.0", true));
        Assert.Null(Store.TakeUpdate("1.21.0", true));
    }

    [Fact]
    public void An_update_from_a_version_without_the_file_is_reported() => Assert.Equal("1.20.1", Store.TakeUpdate("1.20.1", true));

    [Fact]
    public void Going_back_to_an_older_version_is_not_an_update()
    {
        Store.TakeUpdate("1.21.0", false);
        Assert.Null(Store.TakeUpdate("1.20.1", true));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
