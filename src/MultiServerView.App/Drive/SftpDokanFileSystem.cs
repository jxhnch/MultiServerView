using System.Collections.Concurrent;
using System.Security.AccessControl;
using DokanNet;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using FileAccess = DokanNet.FileAccess;

namespace MultiServerView.App.Drive;

internal sealed class SftpDokanFileSystem : IDokanOperations
{
    private const FileAccess DataAccess = FileAccess.ReadData | FileAccess.WriteData | FileAccess.AppendData | FileAccess.Execute
        | FileAccess.GenericExecute | FileAccess.GenericWrite | FileAccess.GenericRead;
    private const FileAccess WriteAccess = FileAccess.WriteData | FileAccess.AppendData | FileAccess.GenericWrite | FileAccess.GenericAll;
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(4);

    private readonly SftpClient _client;
    private readonly string _label;
    private readonly ConcurrentDictionary<string, (Entry? Entry, DateTime At)> _stats = new();
    private readonly ConcurrentDictionary<string, (List<Entry> List, DateTime At)> _lists = new();
    private (long Total, long Free, DateTime At) _space;

    private sealed record Entry(string Name, bool IsDirectory, long Length, DateTime Modified, DateTime Accessed);

    private sealed class Handle : IDisposable
    {
        public SftpFileStream? Stream { get; init; }
        public bool Writable { get; init; }
        public object Gate { get; } = new();

        public void Dispose()
        {
            lock (Gate)
            {
                try { Stream?.Dispose(); }
                catch (Exception ex) when (ex is SshException or IOException or ObjectDisposedException) { }
            }
        }
    }

    public SftpDokanFileSystem(SftpClient client, string label)
    {
        _client = client;
        _label = label;
    }

    private static string Remote(string fileName) => fileName == "\\" ? "/" : fileName.Replace('\\', '/');

    private static string ParentOf(string path)
    {
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    private static Entry RootEntry() => new("", true, 0, DateTime.Now, DateTime.Now);

    private static Entry From(ISftpFile f) => new(f.Name, f.IsDirectory, f.IsDirectory ? 0 : f.Length, f.LastWriteTime, f.LastAccessTime);

    private Entry? Stat(string path)
    {
        if (path == "/") return RootEntry();
        if (_stats.TryGetValue(path, out var cached) && DateTime.UtcNow - cached.At < Ttl) return cached.Entry;
        Entry? entry = null;
        try
        {
            var f = _client.Get(path);
            entry = f.IsSymbolicLink ? Resolve(f) : From(f);
        }
        catch (SftpPathNotFoundException)
        {
        }
        _stats[path] = (entry, DateTime.UtcNow);
        return entry;
    }

    private Entry From(ISftpFile f, bool resolveLinks) => resolveLinks && f.IsSymbolicLink ? Resolve(f) : From(f);

    private Entry Resolve(ISftpFile link)
    {
        try
        {
            var a = _client.GetAttributes(link.FullName);
            return new Entry(link.Name, a.IsDirectory, a.IsDirectory ? 0 : a.Size, a.LastWriteTime, a.LastAccessTime);
        }
        catch (Exception ex) when (ex is SshException or SftpPathNotFoundException)
        {
            return From(link);
        }
    }

    private List<Entry> List(string path)
    {
        if (_lists.TryGetValue(path, out var cached) && DateTime.UtcNow - cached.At < Ttl) return cached.List;
        var items = _client.ListDirectory(path).Where(f => f.Name is not ("." or "..")).Select(f => From(f, true)).ToList();
        var now = DateTime.UtcNow;
        _lists[path] = (items, now);
        foreach (var item in items) _stats[path == "/" ? "/" + item.Name : path + "/" + item.Name] = (item, now);
        return items;
    }

    private void Invalidate(params string[] paths)
    {
        foreach (var path in paths)
        {
            _stats.TryRemove(path, out _);
            _lists.TryRemove(path, out _);
            var parent = ParentOf(path);
            _lists.TryRemove(parent, out _);
        }
    }

    private static FileInformation Info(Entry e) => new()
    {
        FileName = e.Name,
        Attributes = e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal,
        CreationTime = e.Modified,
        LastAccessTime = e.Accessed,
        LastWriteTime = e.Modified,
        Length = e.Length,
    };

    private static NtStatus Guard(Func<NtStatus> action)
    {
        try
        {
            return action();
        }
        catch (SftpPathNotFoundException)
        {
            return DokanResult.FileNotFound;
        }
        catch (SftpPermissionDeniedException)
        {
            return DokanResult.AccessDenied;
        }
        catch (Exception ex) when (ex is SshException or IOException or ObjectDisposedException or InvalidOperationException or NullReferenceException)
        {
            return DokanResult.Error;
        }
    }

    public NtStatus CreateFile(string fileName, FileAccess access, FileShare share, FileMode mode, FileOptions options, FileAttributes attributes, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            var path = Remote(fileName);
            var entry = Stat(path);

            if (info.IsDirectory)
            {
                switch (mode)
                {
                    case FileMode.CreateNew:
                        if (entry != null) return DokanResult.AlreadyExists;
                        _client.CreateDirectory(path);
                        Invalidate(path);
                        return DokanResult.Success;
                    case FileMode.Open:
                        if (entry == null) return DokanResult.PathNotFound;
                        return entry.IsDirectory ? DokanResult.Success : DokanResult.NotADirectory;
                    case FileMode.OpenOrCreate:
                        if (entry == null)
                        {
                            _client.CreateDirectory(path);
                            Invalidate(path);
                            return DokanResult.Success;
                        }
                        return entry.IsDirectory ? DokanResult.Success : DokanResult.NotADirectory;
                    default:
                        return DokanResult.NotImplemented;
                }
            }

            if (entry is { IsDirectory: true })
            {
                if (mode is FileMode.CreateNew or FileMode.Create) return DokanResult.AlreadyExists;
                info.IsDirectory = true;
                return DokanResult.Success;
            }

            switch (mode)
            {
                case FileMode.Open or FileMode.Truncate:
                    if (entry == null) return DokanResult.FileNotFound;
                    break;
                case FileMode.CreateNew:
                    if (entry != null) return DokanResult.FileExists;
                    break;
            }

            if (entry == null && Stat(ParentOf(path)) is not { IsDirectory: true }) return DokanResult.PathNotFound;

            var wantsData = (access & DataAccess) != 0;
            var creates = entry == null && mode is FileMode.Create or FileMode.CreateNew or FileMode.OpenOrCreate or FileMode.Append;
            var truncates = mode is FileMode.Create or FileMode.Truncate;
            var writes = (access & WriteAccess) != 0 || creates || truncates;

            if (!wantsData && !creates && !truncates) return DokanResult.Success;

            var fileMode = mode switch
            {
                FileMode.CreateNew => FileMode.CreateNew,
                FileMode.Create => FileMode.Create,
                FileMode.Truncate => FileMode.Truncate,
                FileMode.OpenOrCreate or FileMode.Append => FileMode.OpenOrCreate,
                _ => FileMode.Open,
            };
            var stream = _client.Open(path, fileMode, writes ? System.IO.FileAccess.ReadWrite : System.IO.FileAccess.Read);
            info.Context = new Handle { Stream = stream, Writable = writes };
            if (writes) Invalidate(path);
            return DokanResult.Success;
        });
    }

    public void Cleanup(string fileName, IDokanFileInfo info)
    {
        var path = Remote(fileName);
        var handle = info.Context as Handle;
        handle?.Dispose();
        info.Context = null;
        if (handle is { Writable: true }) Invalidate(path);
        if (!info.DeletePending) return;
        try
        {
            if (info.IsDirectory) _client.DeleteDirectory(path);
            else _client.DeleteFile(path);
        }
        catch (Exception ex) when (ex is SshException or IOException)
        {
        }
        Invalidate(path);
    }

    public void CloseFile(string fileName, IDokanFileInfo info)
    {
        var handle = info.Context as Handle;
        handle?.Dispose();
        info.Context = null;
        if (handle is { Writable: true }) Invalidate(Remote(fileName));
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = stream.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    public NtStatus ReadFile(string fileName, byte[] buffer, out int bytesRead, long offset, IDokanFileInfo info)
    {
        var read = 0;
        var status = Guard(() =>
        {
            if (info.Context is Handle { Stream: { } stream } handle)
            {
                lock (handle.Gate)
                {
                    stream.Seek(offset, SeekOrigin.Begin);
                    read = ReadFully(stream, buffer);
                }
            }
            else
            {
                using var temporary = _client.Open(Remote(fileName), FileMode.Open, System.IO.FileAccess.Read);
                temporary.Seek(offset, SeekOrigin.Begin);
                read = ReadFully(temporary, buffer);
            }
            return DokanResult.Success;
        });
        bytesRead = read;
        return status;
    }

    public NtStatus WriteFile(string fileName, byte[] buffer, out int bytesWritten, long offset, IDokanFileInfo info)
    {
        var written = 0;
        var status = Guard(() =>
        {
            if (info.Context is not Handle { Stream: { } stream, Writable: true } handle) return DokanResult.AccessDenied;
            lock (handle.Gate)
            {
                stream.Seek(info.WriteToEndOfFile ? stream.Length : offset, SeekOrigin.Begin);
                stream.Write(buffer, 0, buffer.Length);
            }
            written = buffer.Length;
            _stats.TryRemove(Remote(fileName), out _);
            return DokanResult.Success;
        });
        bytesWritten = written;
        return status;
    }

    public NtStatus FlushFileBuffers(string fileName, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            if (info.Context is Handle { Stream: { } stream } handle)
                lock (handle.Gate) stream.Flush();
            return DokanResult.Success;
        });
    }

    public NtStatus GetFileInformation(string fileName, out FileInformation fileInfo, IDokanFileInfo info)
    {
        var result = new FileInformation();
        var status = Guard(() =>
        {
            var entry = Stat(Remote(fileName));
            if (entry == null) return DokanResult.FileNotFound;
            result = Info(entry);
            if (fileName == "\\") result.FileName = string.Empty;
            return DokanResult.Success;
        });
        fileInfo = result;
        return status;
    }

    public NtStatus FindFiles(string fileName, out IList<FileInformation> files, IDokanFileInfo info)
        => FindFilesWithPattern(fileName, "*", out files, info);

    public NtStatus FindFilesWithPattern(string fileName, string searchPattern, out IList<FileInformation> files, IDokanFileInfo info)
    {
        IList<FileInformation> found = new List<FileInformation>();
        var status = Guard(() =>
        {
            var path = Remote(fileName);
            if (Stat(path) is not { IsDirectory: true }) return DokanResult.PathNotFound;
            found = List(path)
                .Where(e => searchPattern == "*" || DokanHelper.DokanIsNameInExpression(searchPattern, e.Name, true))
                .Select(Info)
                .ToList();
            return DokanResult.Success;
        });
        files = found;
        return status;
    }

    public NtStatus SetFileAttributes(string fileName, FileAttributes attributes, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus SetFileTime(string fileName, DateTime? creationTime, DateTime? lastAccessTime, DateTime? lastWriteTime, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            if (lastWriteTime is { } time && info.Context is not Handle { Writable: true })
            {
                var path = Remote(fileName);
                var attributes = _client.GetAttributes(path);
                attributes.LastWriteTime = time;
                _client.SetAttributes(path, attributes);
                Invalidate(path);
            }
            return DokanResult.Success;
        });
    }

    public NtStatus DeleteFile(string fileName, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            var entry = Stat(Remote(fileName));
            if (entry == null) return DokanResult.FileNotFound;
            return entry.IsDirectory ? DokanResult.AccessDenied : DokanResult.Success;
        });
    }

    public NtStatus DeleteDirectory(string fileName, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            var path = Remote(fileName);
            var entry = Stat(path);
            if (entry == null) return DokanResult.PathNotFound;
            if (!entry.IsDirectory) return DokanResult.NotADirectory;
            _lists.TryRemove(path, out _);
            return List(path).Count == 0 ? DokanResult.Success : DokanResult.DirectoryNotEmpty;
        });
    }

    public NtStatus MoveFile(string oldName, string newName, bool replace, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            var from = Remote(oldName);
            var to = Remote(newName);
            var source = Stat(from);
            if (source == null) return DokanResult.FileNotFound;
            var target = Stat(to);
            if (target != null)
            {
                if (!replace) return DokanResult.FileExists;
                if (target.IsDirectory || source.IsDirectory) return DokanResult.AccessDenied;
            }
            try
            {
                _client.RenameFile(from, to, true);
            }
            catch (SshException) when (target != null)
            {
                _client.DeleteFile(to);
                _client.RenameFile(from, to);
            }
            Invalidate(from, to);
            return DokanResult.Success;
        });
    }

    public NtStatus SetEndOfFile(string fileName, long length, IDokanFileInfo info)
    {
        return Guard(() =>
        {
            if (info.Context is not Handle { Stream: { } stream, Writable: true } handle) return DokanResult.AccessDenied;
            lock (handle.Gate) stream.SetLength(length);
            _stats.TryRemove(Remote(fileName), out _);
            return DokanResult.Success;
        });
    }

    public NtStatus SetAllocationSize(string fileName, long length, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus LockFile(string fileName, long offset, long length, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus UnlockFile(string fileName, long offset, long length, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus GetDiskFreeSpace(out long freeBytesAvailable, out long totalNumberOfBytes, out long totalNumberOfFreeBytes, IDokanFileInfo info)
    {
        if (DateTime.UtcNow - _space.At > TimeSpan.FromSeconds(30))
        {
            try
            {
                var status = _client.GetStatus("/");
                var unit = (long)status.FileSystemBlockSize;
                _space = ((long)status.TotalBlocks * unit, (long)status.AvailableBlocks * unit, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is SshException or NotSupportedException or InvalidOperationException)
            {
                _space = (1L << 40, 1L << 39, DateTime.UtcNow);
            }
        }
        totalNumberOfBytes = _space.Total;
        freeBytesAvailable = _space.Free;
        totalNumberOfFreeBytes = _space.Free;
        return DokanResult.Success;
    }

    public NtStatus GetVolumeInformation(out string volumeLabel, out FileSystemFeatures features, out string fileSystemName, out uint maximumComponentLength, IDokanFileInfo info)
    {
        volumeLabel = _label;
        features = FileSystemFeatures.CaseSensitiveSearch | FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk;
        fileSystemName = "SFTP";
        maximumComponentLength = 255;
        return DokanResult.Success;
    }

    public NtStatus GetFileSecurity(string fileName, out FileSystemSecurity? security, AccessControlSections sections, IDokanFileInfo info)
    {
        security = null;
        return DokanResult.NotImplemented;
    }

    public NtStatus SetFileSecurity(string fileName, FileSystemSecurity security, AccessControlSections sections, IDokanFileInfo info) => DokanResult.NotImplemented;

    public NtStatus Mounted(string mountPoint, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus Unmounted(IDokanFileInfo info) => DokanResult.Success;

    public NtStatus FindStreams(string fileName, out IList<FileInformation> streams, IDokanFileInfo info)
    {
        streams = new List<FileInformation>();
        return DokanResult.NotImplemented;
    }
}
