using MultiServerView.Core.Update;
using Xunit;

namespace MultiServerView.Core.Tests;

public class UpdateCheckerTests
{
    private const string Release = """
        { "tag_name": "v1.2.0", "draft": false, "prerelease": false, "html_url": "https://github.com/jxhnch/MultiServerView/releases/tag/v1.2.0", "body": "notes",
          "assets": [
            { "name": "MultiServerView-1.2.0-portable-win-x64.zip", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/a.zip" },
            { "name": "MultiServerView-Setup-1.2.0.exe", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-Setup-1.2.0.exe" } ] }
        """;

    [Fact]
    public void Newer_release_is_found_with_its_setup_asset()
    {
        var info = UpdateChecker.Parse(Release, "1.1.0")!;
        Assert.Equal("1.2.0", info.Version);
        Assert.EndsWith("Setup-1.2.0.exe", info.SetupUrl);
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.10.0")]
    public void Same_or_newer_installed_version_gives_no_update(string current) =>
        Assert.Null(UpdateChecker.Parse(Release, current));

    private const string MultiRelease = """
        { "tag_name": "v1.2.0", "draft": false, "prerelease": false, "html_url": "https://github.com/jxhnch/MultiServerView/releases/tag/v1.2.0", "body": "",
          "assets": [
            { "name": "MultiServerView-1.2.0-macos-arm64.zip", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-1.2.0-macos-arm64.zip" },
            { "name": "MultiServerView-1.2.0-macos-x64.zip", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-1.2.0-macos-x64.zip" },
            { "name": "MultiServerView-1.2.0-linux-x64.AppImage", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-1.2.0-linux-x64.AppImage" },
            { "name": "MultiServerView-1.2.0-linux-x64.deb", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-1.2.0-linux-x64.deb" },
            { "name": "MultiServerView-1.2.0-linux-x64.rpm", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-1.2.0-linux-x64.rpm" },
            { "name": "multiserverview-bin-x86_64.pkg.tar.zst", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/multiserverview-bin-x86_64.pkg.tar.zst" },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/SHA256SUMS.txt" } ] }
        """;

    [Theory]
    [InlineData("AppImage", "MultiServerView-1.2.0-linux-x64.AppImage")]
    [InlineData("Deb", "MultiServerView-1.2.0-linux-x64.deb")]
    [InlineData("Rpm", "MultiServerView-1.2.0-linux-x64.rpm")]
    [InlineData("Pacman", "multiserverview-bin-x86_64.pkg.tar.zst")]
    public void Each_installation_kind_picks_its_own_file(string kind, string expected)
    {
        Func<string, bool> pick = kind switch { "AppImage" => UpdateAssets.AppImage(), "Deb" => UpdateAssets.Deb(), "Rpm" => UpdateAssets.Rpm(), _ => UpdateAssets.Pacman() };
        var info = UpdateChecker.Parse(MultiRelease, "1.1.0", installer: pick)!;
        Assert.Equal(expected, info.SetupName);
        Assert.NotNull(info.ChecksumsUrl);
    }

    [Fact]
    public void The_mac_update_picks_the_file_for_this_processor()
    {
        var info = UpdateChecker.Parse(MultiRelease, "1.1.0", installer: UpdateAssets.MacApp())!;
        var arm = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
        Assert.EndsWith(arm ? "macos-arm64.zip" : "macos-x64.zip", info.SetupName);
    }

    [Fact]
    public void Versions_compare_numerically_not_as_text() => Assert.True(UpdateChecker.IsNewer("1.10.0", "1.9.3"));

    [Fact]
    public void Prerelease_and_foreign_download_hosts_are_ignored()
    {
        Assert.Null(UpdateChecker.Parse(Release.Replace("\"prerelease\": false", "\"prerelease\": true"), "1.0.0"));
        var evil = Release.Replace("https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-Setup-1.2.0.exe", "https://evil.example.com/Setup.exe");
        Assert.Null(UpdateChecker.Parse(evil, "1.0.0")!.SetupUrl);

        var foreignRepo = Release.Replace("https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/MultiServerView-Setup-1.2.0.exe", "https://github.com/attacker/fake/releases/download/v1.2.0/Setup.exe");
        Assert.Null(UpdateChecker.Parse(foreignRepo, "1.0.0")!.SetupUrl);
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.2.0-beta.1")]
    public void SanitizeVersionForFileName_accepts_normal_versions(string v) =>
        Assert.Equal(v, UpdateChecker.SanitizeVersionForFileName(v));

    [Theory]
    [InlineData("")]
    [InlineData("1.2.0/../../evil")]
    [InlineData("1.2.0\\evil")]
    [InlineData("1.2.0..evil")]
    public void SanitizeVersionForFileName_rejects_traversal(string v) =>
        Assert.Throws<InvalidOperationException>(() => UpdateChecker.SanitizeVersionForFileName(v));

    [Fact]
    public void Parses_checksums_asset_and_extracts_sha256_entries()
    {
        var withSums = Release.Replace("] }", ", { \"name\": \"SHA256SUMS.txt\", \"browser_download_url\": \"https://github.com/jxhnch/MultiServerView/releases/download/v1.2.0/SHA256SUMS.txt\" } ] }");
        var info = UpdateChecker.Parse(withSums, "1.1.0")!;
        Assert.Equal("MultiServerView-Setup-1.2.0.exe", info.SetupName);
        Assert.EndsWith("SHA256SUMS.txt", info.ChecksumsUrl);

        var hash = new string('a', 64);
        var manifest = $"{hash.ToUpperInvariant()}  MultiServerView-Setup-1.2.0.exe\n{new string('b', 64)} *other.zip\n";
        Assert.Equal(hash, UpdateChecker.ParseSha256Sum(manifest, "MultiServerView-Setup-1.2.0.exe"));
        Assert.Equal(new string('b', 64), UpdateChecker.ParseSha256Sum(manifest, "other.zip"));
        Assert.Null(UpdateChecker.ParseSha256Sum(manifest, "missing.exe"));
        Assert.Null(UpdateChecker.ParseSha256Sum("not-a-hash  MultiServerView-Setup-1.2.0.exe\n", "MultiServerView-Setup-1.2.0.exe"));
    }

    [Fact]
    public async Task CheckAsync_returns_null_on_404_and_throws_on_rate_limit_or_error()
    {
        using var notFound = new HttpClient(new StubHandler(System.Net.HttpStatusCode.NotFound));
        Assert.Null(await UpdateChecker.CheckAsync(notFound, "1.0.0"));

        using var rateLimited = new HttpClient(new StubHandler(System.Net.HttpStatusCode.Forbidden));
        var rlEx = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateChecker.CheckAsync(rateLimited, "1.0.0"));
        Assert.Contains("rate limit", rlEx.Message, StringComparison.OrdinalIgnoreCase);

        using var serverError = new HttpClient(new StubHandler(System.Net.HttpStatusCode.InternalServerError));
        var seEx = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateChecker.CheckAsync(serverError, "1.0.0"));
        Assert.Contains("500", seEx.Message);
    }

    private sealed class StubHandler(System.Net.HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}
