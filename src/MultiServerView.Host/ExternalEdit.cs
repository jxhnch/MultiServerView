namespace MultiServerView.Host;

/// <summary>
/// A server file that is open in a program of this computer. Every save is uploaded a moment later. Closing uploads a save
/// that is still waiting; if that fails the local copy stays, so no change is lost.
/// </summary>
internal sealed class ExternalEdit
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(800); // editors write in several steps
    private readonly string _file;
    private readonly Func<string, Task> _upload;
    private readonly Action<string?> _saved;
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly SemaphoreSlim _uploading = new(1, 1);
    private (DateTime Written, long Size) _onServer;
    private volatile bool _closed;

    public string Folder { get; }
    public string Name => Path.GetFileName(_file);

    /// <param name="saved">Called after each upload while the file is open: null = worked, otherwise the error.</param>
    public ExternalEdit(string file, Func<string, Task> upload, Action<string?> saved)
    {
        _file = file;
        _upload = upload;
        _saved = saved;
        Folder = Path.GetDirectoryName(file)!;
        _onServer = Stamp();
        _timer = new Timer(_ => _ = UploadSavedAsync());
        _watcher = new FileSystemWatcher(Folder) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
        _watcher.Changed += Changed;
        _watcher.Created += Changed;
        _watcher.Renamed += Changed;
        _watcher.EnableRaisingEvents = true;
    }

    private void Changed(object sender, FileSystemEventArgs e)
    {
        if (_closed || !string.Equals(e.Name, Name, StringComparison.OrdinalIgnoreCase)) return;
        try { _timer.Change(Quiet, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { /* closed in this moment: CloseAsync looks at the file itself */ }
    }

    private async Task UploadSavedAsync()
    {
        string? error;
        try { if (!await UploadIfChangedAsync()) return; error = null; }
        catch (Exception ex) { error = Bridge.Friendly(ex); }
        if (!_closed) _saved(error);
    }

    private async Task<bool> UploadIfChangedAsync()
    {
        await _uploading.WaitAsync();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var stamp = Stamp();
                if (stamp == _onServer || stamp.Size < 0) return false;
                try
                {
                    await _upload(_file);
                    _onServer = stamp;
                    return true;
                }
                catch (IOException) when (attempt < 5) { await Task.Delay(500); } // the editor still holds the file
            }
        }
        finally { _uploading.Release(); }
    }

    /// <summary>Uploads a save that is still waiting and removes the local copy. Returns the error, or null.</summary>
    public async Task<string?> CloseAsync()
    {
        _closed = true;
        _watcher.Dispose();
        await _timer.DisposeAsync();
        try
        {
            await UploadIfChangedAsync();
            PrivateTemp.Remove(Folder);
            return null;
        }
        catch (Exception ex) { return Bridge.Friendly(ex); }
    }

    private (DateTime Written, long Size) Stamp()
    {
        var info = new FileInfo(_file);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (default, -1);
    }
}
