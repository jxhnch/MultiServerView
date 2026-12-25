namespace MultiServerView.Host;

/// <summary>Temporary copies of server files (dragged out or opened in an editor), readable only by the current user.</summary>
internal static class PrivateTemp
{
    public static string NewFolder(string kind)
    {
        var parent = Path.Combine(Root(), kind);
        Ensure(parent);
        var folder = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Ensure(folder);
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

    public static void Remove(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a program still holds a file */ }
    }

    private static string Root()
    {
        string root;
        if (OperatingSystem.IsWindows())
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiServerView", "tmp");
        }
        else
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            root = !string.IsNullOrWhiteSpace(runtime) && Directory.Exists(runtime)
                ? Path.Combine(runtime, "MultiServerView")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "MultiServerView", "tmp");
        }
        Ensure(root);
        return root;
    }

    private static void Ensure(string folder)
    {
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        catch (IOException) { /* best effort */ }
    }
}
