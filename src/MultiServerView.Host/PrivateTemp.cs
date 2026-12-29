using System.Collections.Concurrent;

namespace MultiServerView.Host;

/// <summary>Temporary copies of server files (dragged out or opened in an editor), readable only by the current user.</summary>
internal static class PrivateTemp
{
    private static readonly ConcurrentDictionary<string, string> Own = new();

    public static string NewFolder(string kind) => Create(kind, NewPath(kind));

    /// <summary>The path of a folder that <see cref="Create"/> makes later.</summary>
    public static string NewPath(string kind) => Path.Combine(RootPath(), kind, Guid.NewGuid().ToString("N"));

    public static string Create(string kind, string folder)
    {
        Root();
        Ensure(Path.GetDirectoryName(folder)!);
        Ensure(folder);
        Own[folder] = kind;
        return folder;
    }

    /// <summary>Removes the folders of one kind that are older than <paramref name="age"/>. Files still in use stay.</summary>
    public static void Clean(string kind, TimeSpan age)
    {
        try
        {
            var parent = Path.Combine(Root(), kind);
            if (!Directory.Exists(parent)) return;
            foreach (var old in Directory.EnumerateDirectories(parent))
                if (Directory.GetCreationTimeUtc(old) <= DateTime.UtcNow - age) Remove(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>Removes the folders of one kind that this process has made. Another window of the app may still use its own.</summary>
    public static void RemoveOwn(string kind)
    {
        foreach (var (folder, of) in Own)
            if (of == kind) Remove(folder);
    }

    public static void Remove(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Own.TryRemove(folder, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a program still holds a file */ }
    }

    private static string Root()
    {
        var root = RootPath();
        Ensure(root);
        return root;
    }

    private static string RootPath()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiServerView", "tmp");
        }
        else
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return !string.IsNullOrWhiteSpace(runtime) && Directory.Exists(runtime)
                ? Path.Combine(runtime, "MultiServerView")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "MultiServerView", "tmp");
        }
    }

    private static void Ensure(string folder)
    {
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        catch (IOException) { /* best effort */ }
    }
}
