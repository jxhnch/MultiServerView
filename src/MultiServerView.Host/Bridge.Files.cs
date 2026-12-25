using System.Collections.Concurrent;
using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Sftp;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> FilesAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "sftp.open":
            {
                var sessionId = Str(p, "sessionId");
                CloseSftp(sessionId);
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                server = WithTypedCredentials(server, p, out var saveCredentials);
                var key = server.Auth == AuthMethod.Key ? _vault.FindKey(server.KeyId) : null;
                var hid = _history.Begin(server, "sftp");
                var session = new SftpSession(server, key, CheckHost, Jumps);
                try
                {
                    var home = await session.ConnectAsync();
                    saveCredentials?.Invoke();
                    _sftp[sessionId] = session;
                    _historyIds[sessionId] = hid;
                    return new { home };
                }
                catch (Exception ex)
                {
                    session.Dispose();
                    _history.End(hid, false, Friendly(ex));
                    throw;
                }
            }
            case "sftp.readText":
            {
                var file = await Sftp(p).ReadTextAsync(Str(p, "path"));
                return new { content = file.Content, lineEnding = file.LineEnding, bom = file.Bom, size = file.Size, modified = file.Modified };
            }
            case "sftp.writeText":
            {
                var saved = await Sftp(p).WriteTextAsync(Str(p, "path"), Str(p, "content"), Str(p, "lineEnding"), Bool(p, "bom"),
                    Long(p, "expectedModified"), Long(p, "expectedSize"), Bool(p, "force"));
                return new { modified = saved.Modified, size = saved.Size };
            }
            case "sftp.list":
                return await Sftp(p).ListAsync(Opt(p, "path"));
            case "sftp.mkdir":
                await Sftp(p).MakeDirAsync(Str(p, "path"));
                return null;
            case "sftp.rename":
                await Sftp(p).RenameAsync(Str(p, "from"), Str(p, "to"));
                return null;
            case "sftp.delete":
                await Sftp(p).DeleteAsync(Str(p, "path"));
                return null;
            case "sftp.upload":
            case "sftp.download":
            {
                var sessionId = Str(p, "sessionId");
                var session = Sftp(p);
                var transferId = Str(p, "transferId");
                var cts = new CancellationTokenSource();
                _transfers[transferId] = cts;
                try
                {
                    var upload = method == "sftp.upload";
                    var skipped = 0;
                    foreach (var path in Strings(p, upload ? "localPaths" : "remotePaths"))
                    {
                        void Report(TransferProgress tp) => _emit(new { @event = "sftp.progress", sessionId, transferId, name = tp.Name, done = tp.Done, total = tp.Total, finished = tp.Finished });
                        if (upload) await session.UploadAsync(path, Str(p, "remoteDir"), Report, cts.Token);
                        else skipped += await session.DownloadAsync(path, Str(p, "localDir"), Report, cts.Token);
                    }
                    return new { skipped };
                }
                finally
                {
                    _transfers.TryRemove(transferId, out _);
                    cts.Dispose();
                }
            }
            case "sftp.copyBetween":
            {
                // From one SFTP connection of a tab straight to another one (two servers side by side).
                var sessionId = Str(p, "sessionId"); // the tab that shows the progress
                var from = _sftp.TryGetValue(Str(p, "fromSessionId"), out var f) ? f : throw new InvalidOperationException("The SFTP connection is not open.");
                var to = _sftp.TryGetValue(Str(p, "toSessionId"), out var t) ? t : throw new InvalidOperationException("The SFTP connection is not open.");
                var transferId = Str(p, "transferId");
                var cts = new CancellationTokenSource();
                _transfers[transferId] = cts;
                try
                {
                    var skipped = 0;
                    foreach (var path in Strings(p, "paths"))
                        skipped += await from.CopyToAsync(to, path, Str(p, "targetDir"),
                            tp => _emit(new { @event = "sftp.progress", sessionId, transferId, name = tp.Name, done = tp.Done, total = tp.Total, finished = tp.Finished }), cts.Token);
                    return new { skipped };
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException("Cancelled.");
                }
                finally
                {
                    _transfers.TryRemove(transferId, out _);
                    cts.Dispose();
                }
            }
            case "sftp.cancel":
                if (_transfers.TryGetValue(Str(p, "transferId"), out var toCancel))
                    try { toCancel.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
                return null;
            case "sftp.close":
                CloseSftp(Str(p, "sessionId"));
                return null;
            case "sftp.createFile":
                await Sftp(p).CreateFileAsync(Str(p, "path"));
                return null;
            case "sftp.stat":
                return await Sftp(p).StatAsync(Str(p, "path"));
            case "sftp.chmod":
            {
                var session = Sftp(p);
                foreach (var path in Strings(p, "paths")) await session.ChmodAsync(path, Int(p, "mode", 0), Bool(p, "recursive"));
                return null;
            }
            case "sftp.checksum":
                return new { sha256 = await Sftp(p).ChecksumAsync(Str(p, "path")) };
            case "sftp.dragOut":
            {
                // Server files dragged out of the window: downloaded into a temporary folder the moment a program takes them.
                var session = Sftp(p);
                var paths = Strings(p, "paths");
                var drag = _platform.StartFileDragAsync(() =>
                {
                    PrivateTemp.Clean("drag", TimeSpan.FromDays(1));
                    var dir = PrivateTemp.NewFolder("drag");
                    Task.Run(async () =>
                    {
                        foreach (var path in paths) await session.DownloadAsync(path, dir, _ => { }, CancellationToken.None);
                    }).GetAwaiter().GetResult();
                    return Directory.EnumerateFileSystemEntries(dir).ToList();
                });
                if (drag == null) throw new InvalidOperationException("Dragging files out of the window is not supported on this system.");
                var result = await drag;
                return new { delivered = result.Delivered, error = result.Error, inside = result.Inside, x = result.X, y = result.Y };
            }
            case "sftp.openExternal":
                await OpenExternalAsync(Str(p, "sessionId"), Sftp(p), Str(p, "path"));
                return null;
            case "local.stat":
                return await LocalFs.StatAsync(Str(p, "path"));
            case "local.checksum":
                return new { sha256 = await LocalFs.ChecksumAsync(Str(p, "path")) };
            case "local.createFile":
                LocalFs.CreateFile(Str(p, "path"));
                return null;
            case "local.rename":
                LocalFs.Rename(Str(p, "from"), Str(p, "to"));
                return null;
            case "local.delete":
                // Recycle bin / trash, so a wrong click can be undone.
                _platform.MoveToTrash(Strings(p, "paths"));
                return null;
            case "local.open":
                _platform.OpenFile(Str(p, "path"));
                return null;
            case "local.reveal":
                _platform.RevealInFileManager(Str(p, "path"));
                return null;
            case "local.browse":
                return LocalFs.Browse(Opt(p, "path").Length == 0 ? LocalFs.Home() : Opt(p, "path"));
            case "local.roots":
                return LocalFs.Browse("");
            case "local.mkdir":
                LocalFs.MakeDir(Str(p, "path"));
                return null;
            default:
                throw UnknownMethod(method);
        }
    }

    private SftpSession Sftp(JsonElement p) =>
        _sftp.TryGetValue(Str(p, "sessionId"), out var s) ? s : throw new InvalidOperationException("The SFTP connection is not open.");

    private readonly ConcurrentDictionary<string, List<ExternalEdit>> _external = new();
    private readonly ConcurrentDictionary<Task, bool> _closingEdits = new();

    /// <summary>
    /// Downloads the file to a private temp folder, opens it with the program associated with it and uploads it again
    /// every time it is saved. The session event "sftp.externalSaved" tells the UI.
    /// </summary>
    private async Task OpenExternalAsync(string sessionId, SftpSession session, string remotePath)
    {
        var name = remotePath.TrimEnd('/').Split('/').Last();
        // the extension is checked on the normalized local name, so trailing dots or spaces cannot get around it
        if (SftpSession.IsBlockedExternalExtension(Path.GetFileName(SftpSession.SafeLocalChildPath(Path.GetTempPath(), name))) || SftpSession.IsBlockedExternalExtension(name))
            throw new InvalidOperationException($"For security reasons, \"{Path.GetExtension(name.TrimEnd('.', ' '))}\" files cannot be opened with a local program. Use the built-in editor or download the file instead.");
        var dir = PrivateTemp.NewFolder("edit");
        var local = SftpSession.SafeLocalChildPath(dir, name);
        await session.DownloadAsync(remotePath, dir, _ => { }, CancellationToken.None);
        if (!File.Exists(local)) throw new InvalidOperationException("Only files can be opened with a local program.");
        var remoteDir = SftpSession.ParentOf(remotePath);

        var edit = new ExternalEdit(local, file => session.UploadAsync(file, remoteDir, _ => { }, CancellationToken.None),
            error => _emit(new { @event = "sftp.externalSaved", sessionId, name, error }));
        var edits = _external.GetOrAdd(sessionId, _ => new List<ExternalEdit>());
        lock (edits) edits.Add(edit);

        _platform.OpenFile(local);
    }

    private void CloseSftp(string sessionId)
    {
        _sftp.TryRemove(sessionId, out var session);
        if (_external.TryRemove(sessionId, out var edits)) FinishEdits(edits, session);
        else session?.Dispose();
        if (_historyIds.TryRemove(sessionId, out var hid)) _history.End(hid, true);
    }

    /// <summary>The connection stays open until the last saves are on the server.</summary>
    private void FinishEdits(List<ExternalEdit> edits, SftpSession? session)
    {
        ExternalEdit[] open;
        lock (edits) open = edits.ToArray();
        var work = Task.Run(async () =>
        {
            foreach (var edit in open)
                if (await edit.CloseAsync() is { } error)
                    _emit(new { @event = "sftp.externalLost", name = edit.Name, folder = edit.Folder, error });
            session?.Dispose();
        });
        _closingEdits[work] = true;
        _ = work.ContinueWith(w => _closingEdits.TryRemove(w, out _), TaskScheduler.Default);
    }
}
