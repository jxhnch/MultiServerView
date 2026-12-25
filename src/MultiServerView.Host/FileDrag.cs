using System.Text.Json;
using MultiServerView.Core.Sftp;

namespace MultiServerView.Host;

public sealed record FileDragItem(string Path, string Name, bool IsDir);

/// <summary>How a drag out of the window ended. Inside = dropped on this window, at X/Y in CSS pixels of the page.</summary>
public sealed record FileDragResult(bool Inside = false, double X = 0, double Y = 0);

/// <summary>
/// Files that are dragged out of the window. Files of this computer are handed over as they are; files of a server are only
/// downloaded once a program has accepted the drop.
/// </summary>
public sealed class FileDrag
{
    private readonly SftpSession? _session;
    private readonly Action<TransferProgress> _progress;
    private readonly Action<string, string?> _state;
    private readonly Action<double, double, bool> _moved;
    private readonly CancellationToken _cancel;
    private readonly SemaphoreSlim _oneByOne = new(1);
    private int _pending;
    private (double, double, bool) _last;

    /// <param name="session">null = files of this computer.</param>
    /// <param name="state">"running", "done" or "error" with its message.</param>
    /// <param name="moved">Position in CSS pixels of the page, and whether it is over the window.</param>
    internal FileDrag(IReadOnlyList<FileDragItem> items, SftpSession? session, Action<TransferProgress> progress, Action<string, string?> state,
        Action<double, double, bool> moved, CancellationToken cancel)
    {
        Items = items;
        _session = session;
        _progress = progress;
        _state = state;
        _moved = moved;
        _cancel = cancel;
    }

    public IReadOnlyList<FileDragItem> Items { get; }
    public bool IsLocal => _session == null;

    public void Moved(double x, double y, bool inside)
    {
        if (_last == (x, y, inside)) return;
        _last = (x, y, inside);
        _moved(x, y, inside);
    }

    /// <summary>
    /// The path of a private folder for the downloads. <see cref="DownloadAsync"/> makes it: while the drag starts nothing may
    /// wait for the disk, otherwise the button can be released before the system has taken over.
    /// </summary>
    public static string PlanFolder() => PrivateTemp.NewPath("drag");

    /// <summary>Where <see cref="DownloadAsync"/> puts an item.</summary>
    public static string LocalPath(FileDragItem item, string folder) => SftpSession.SafeLocalChildPath(folder, item.Name);

    public Task DownloadAsync(IReadOnlyList<FileDragItem> items, string folder) => RunAsync(async () =>
    {
        MakeFolder(folder);
        foreach (var item in items) await _session!.DownloadAsync(item.Path, folder, _progress, _cancel);
    });

    /// <summary>Downloads one item to exactly this path (the receiving program has chosen it).</summary>
    public Task DownloadToAsync(FileDragItem item, string target) => RunAsync(async () =>
    {
        var folder = MakeFolder(PlanFolder());
        try
        {
            await _session!.DownloadAsync(item.Path, folder, _progress, _cancel);
            MoveTo(LocalPath(item, folder), target);
        }
        finally
        {
            PrivateTemp.Remove(folder);
        }
    });

    /// <summary>Makes the folder and removes old ones.</summary>
    private static string MakeFolder(string folder)
    {
        PrivateTemp.Clean("drag", TimeSpan.FromDays(1));
        return PrivateTemp.Create("drag", folder);
    }

    /// <summary>The files could not be handed over.</summary>
    public void Fail(string message)
    {
        _state("running", null);
        _state("error", message);
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (Interlocked.Increment(ref _pending) == 1) _state("running", null);
        string? error = null;
        await _oneByOne.WaitAsync();
        try
        {
            await Task.Run(work);
        }
        catch (Exception ex)
        {
            error = ex is OperationCanceledException ? "Cancelled." : ex.Message;
            throw;
        }
        finally
        {
            _oneByOne.Release();
            var last = Interlocked.Decrement(ref _pending) == 0;
            if (error != null) _state("error", error);
            else if (last) _state("done", null);
        }
    }

    /// <summary>Moves a file or folder, also to another drive.</summary>
    internal static void MoveTo(string source, string target)
    {
        if (!Directory.Exists(source))
        {
            File.Move(source, target);
            return;
        }
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source)) File.Move(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var folder in Directory.EnumerateDirectories(source)) MoveTo(folder, Path.Combine(target, Path.GetFileName(folder)));
    }
}

public sealed partial class Bridge
{
    private async Task<object?> DragOutAsync(JsonElement p)
    {
        var sessionId = Str(p, "sessionId");
        var transferId = Str(p, "transferId");
        var local = Bool(p, "local");
        var items = p.GetProperty("items").EnumerateArray()
            .Select(i => (Path: Str(i, "path"), IsDir: Bool(i, "isDir")))
            .Select(i => new FileDragItem(i.Path, i.Path.TrimEnd('/', '\\').Split(local ? new[] { '/', '\\' } : new[] { '/' }).Last(), i.IsDir))
            .ToList();
        if (items.Count == 0) return new FileDragResult();

        var cts = new CancellationTokenSource();
        _transfers[transferId] = cts;
        var started = false;
        var drag = new FileDrag(items, local ? null : Sftp(p),
            tp => _emit(new { @event = "sftp.progress", sessionId, transferId, name = tp.Name, done = tp.Done, total = tp.Total, finished = tp.Finished }),
            (state, error) =>
            {
                started = true;
                if (state == "running") _transfers[transferId] = cts;
                else _transfers.TryRemove(transferId, out _);
                _emit(new { @event = "sftp.handover", sessionId, transferId, state, error });
            },
            (x, y, inside) => _emit(new { @event = "sftp.dragMoved", transferId, x, y, inside }),
            cts.Token);
        try
        {
            return await _platform.DragFilesAsync(drag);
        }
        finally
        {
            // the download can start later and go on after the drop: then it is removed when it is finished
            if (!started) _transfers.TryRemove(transferId, out _);
        }
    }
}
