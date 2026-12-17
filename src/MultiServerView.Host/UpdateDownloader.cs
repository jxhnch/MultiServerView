using System.Security.Cryptography;
using MultiServerView.Core.Update;

namespace MultiServerView.Host;

public static class UpdateDownloader
{
    public static async Task DownloadVerifiedAsync(HttpClient http, string url, string expectedSha256, string destination, CancellationToken ct = default)
    {
        if (!UpdateChecker.IsGitHubUrl(url, UpdateChecker.Repository))
            throw new InvalidOperationException("Refusing to download update from an untrusted URL.");
        if (string.IsNullOrWhiteSpace(expectedSha256))
            throw new InvalidOperationException("Refusing to install update without a verified SHA-256 checksum.");

        var part = destination + ".part";
        try
        {
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? "";
                if (!UpdateChecker.IsGitHubDownloadUrl(finalUrl, UpdateChecker.Repository))
                    throw new InvalidOperationException("Update download redirected to an untrusted host.");
                await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    await response.Content.CopyToAsync(fs, ct);
                if (response.Content.Headers.ContentLength is { } expected && new FileInfo(part).Length != expected)
                    throw new IOException("The update download was incomplete. Please try again.");
            }
            string actual;
            await using (var verify = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(verify, ct));
            if (!actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded update failed SHA-256 verification.");
            File.Move(part, destination, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { }
        }
    }
}
