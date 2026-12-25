using System.Text.Json;

namespace MultiServerView.Core;

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ServerId { get; set; } = "";
    public string ServerName { get; set; } = "";
    public string Host { get; set; } = "";

    /// <summary>"ssh", "sftp", "rdp", "vnc", "forward" or "mcp".</summary>
    public string Kind { get; set; } = "";

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>"running", "ok" or "error".</summary>
    public string Result { get; set; } = "running";

    public string Message { get; set; } = "";
}

/// <summary>
/// Connection history ("Logs"). Stays local only (not in the vault, not synced) and never contains passwords
/// or terminal content - only when which host was connected and whether it worked. For AI tools the action is added,
/// with secrets hidden (see <see cref="LogSecrets"/>).
/// </summary>
public sealed class HistoryStore
{
    private const int MaxEntries = 500;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<HistoryEntry> _items;

    public HistoryStore(string path)
    {
        _path = path;
        _items = Load();
        HideOldSecrets();
        EndStale();
    }

    /// <summary>
    /// Entries that are still "running" when the store is opened belong to an earlier run of the app (it was closed or
    /// killed while the session was open) - nothing can end them any more. Without this they would stay "running" forever.
    /// </summary>
    private void EndStale()
    {
        var stale = _items.Where(e => e.EndedAt == null).ToList();
        if (stale.Count == 0) return;
        foreach (var e in stale)
        {
            e.EndedAt = e.StartedAt;
            e.Result = "ok";
            if (e.Message.Length == 0) e.Message = "Ended when the app was closed.";
        }
        Save();
    }

    /// <summary>Versions up to 1.20.1 stored what an AI tool typed into a terminal and its commands as they were.</summary>
    private void HideOldSecrets()
    {
        var changed = false;
        foreach (var e in _items.Where(e => e.Kind == "mcp"))
        {
            var clean = e.Message.StartsWith("terminal_send {", StringComparison.Ordinal) && !e.Message.Contains(TypedTextMarker, StringComparison.Ordinal)
                ? "terminal_send (text removed)"
                : LogSecrets.Hide(e.Message);
            if (clean == e.Message) continue;
            e.Message = clean;
            changed = true;
        }
        if (changed) Save();
    }

    /// <summary>What is stored instead of a text that an AI tool typed.</summary>
    public static string TypedText(int length) => $"{TypedTextMarker}{length} characters)";
    private const string TypedTextMarker = "(typed text, ";

    public string Begin(ServerEntry server, string kind)
    {
        var entry = new HistoryEntry
        {
            ServerId = server.Id,
            ServerName = server.Name,
            Host = $"{server.Host}:{server.Port}",
            Kind = kind,
            StartedAt = DateTimeOffset.UtcNow
        };
        lock (_gate)
        {
            _items.Add(entry);
            if (_items.Count > MaxEntries) _items.RemoveRange(0, _items.Count - MaxEntries);
            Save();
        }
        return entry.Id;
    }

    public void Record(string name, string kind, bool ok, string message)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            _items.Add(new HistoryEntry { ServerName = name, Kind = kind, StartedAt = now, EndedAt = now, Result = ok ? "ok" : "error", Message = message });
            if (_items.Count > MaxEntries) _items.RemoveRange(0, _items.Count - MaxEntries);
            Save();
        }
    }

    public void End(string id, bool ok, string message = "")
    {
        lock (_gate)
        {
            var e = _items.FirstOrDefault(x => x.Id == id);
            if (e == null || e.EndedAt != null) return;
            e.EndedAt = DateTimeOffset.UtcNow;
            e.Result = ok ? "ok" : "error";
            e.Message = message;
            Save();
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<HistoryEntry> List(int limit = 200)
    {
        lock (_gate) return _items.AsEnumerable().Reverse().Take(limit).ToList();
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            Save();
        }
    }

    private List<HistoryEntry> Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(_path), Json.Options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException) { /* broken file -> start over */ }
        return new();
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                if (!OperatingSystem.IsWindows() && !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), StringComparison.Ordinal))
                    try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort on non-owned dir */ }
            }
            var tmp = _path + "." + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() + ".tmp";
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_items, Json.Options));
            var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using (var fs = new FileStream(tmp, opts)) fs.Write(bytes);
                File.Move(tmp, _path, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { /* best effort */ }
                throw;
            }
        }
        catch (IOException) { /* history is not critical */ }
    }
}
