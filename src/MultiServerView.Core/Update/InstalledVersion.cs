namespace MultiServerView.Core.Update;

/// <summary>Remembers the version that ran last, so that the first start after an update can say that it worked.</summary>
public sealed class InstalledVersion
{
    private readonly string _path;

    public InstalledVersion(string path) => _path = path;

    /// <summary>
    /// Returns the current version once when it is newer than the one that ran last, otherwise null.
    /// Versions before 1.20.1 wrote no file: <paramref name="usedBefore"/> tells such an update from a first installation.
    /// </summary>
    public string? TakeUpdate(string current, bool usedBefore)
    {
        try
        {
            var last = File.Exists(_path) ? File.ReadAllText(_path).Trim() : "";
            if (last == current) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, current);
            return (last.Length == 0 ? usedBefore : UpdateChecker.IsNewer(current, last)) ? current : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
