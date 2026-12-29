using System.Security.Cryptography;

namespace MultiServerView.Core;

/// <summary>
/// Replaces a file in one step: the content goes into a new file next to it, is forced onto the disk and only then takes the
/// place of the old one. A crash or a power loss leaves either the old or the new file, never half of one.
/// </summary>
public static class AtomicFile
{
    /// <summary>Only the current user can read the result (Linux and macOS; on Windows the folder decides).</summary>
    public static void Write(string path, byte[] content)
    {
        var temporary = TemporaryName(path);
        try
        {
            using (var stream = new FileStream(temporary, Options(FileOptions.None)))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            Remove(temporary);
            throw;
        }
    }

    public static async Task WriteAsync(string path, byte[] content, CancellationToken ct = default)
    {
        var temporary = TemporaryName(path);
        try
        {
            await using (var stream = new FileStream(temporary, Options(FileOptions.Asynchronous)))
            {
                await stream.WriteAsync(content, ct);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            Remove(temporary);
            throw;
        }
    }

    /// <summary>Creates the folder of a data file and closes it for other users. The shared temp folder is left alone.</summary>
    public static void EnsurePrivateFolderOf(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows() || SameFolder(folder, Path.GetTempPath())) return;
        try { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a folder of someone else */ }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.Ordinal);

    private static string TemporaryName(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", $".{Path.GetFileName(path)}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}.tmp");

    private static FileStreamOptions Options(FileOptions options)
    {
        var result = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = options };
        if (!OperatingSystem.IsWindows()) result.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return result;
    }

    private static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the leftover is clearly named */ }
    }
}
