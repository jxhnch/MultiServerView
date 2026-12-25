using MultiServerView.Core.Ssh;

namespace MultiServerView.Host;

/// <summary>Bundles many small SSH outputs into a few messages (every ~6 ms) so the UI is not overwhelmed.</summary>
internal sealed class SshPump : IDisposable
{
    private readonly Action<byte[]> _send;
    private readonly MemoryStream _buffer = new();
    private readonly object _gate = new();
    private readonly object _sendGate = new();
    private bool _scheduled;
    private bool _disposed;

    public ITerminalSession Session { get; }

    /// <summary>Name of the host or shell (for the file name of a recording).</summary>
    public string Name { get; set; } = "session";

    private TerminalRecorder? _recorder;

    public string StartRecording(string folder, string name)
    {
        lock (_gate)
        {
            if (_disposed) throw new InvalidOperationException("The terminal is closed.");
            if (_recorder != null) return _recorder.FilePath;
            _recorder = TerminalRecorder.Start(folder, name, DateTime.Now);
            return _recorder.FilePath;
        }
    }

    /// <summary>Stops the recording; returns the path of the finished file (or null).</summary>
    public string? StopRecording()
    {
        TerminalRecorder? rec;
        lock (_gate)
        {
            rec = _recorder;
            _recorder = null;
        }
        rec?.Dispose();
        return rec?.FilePath;
    }

    public SshPump(ITerminalSession session, Action<byte[]> send)
    {
        Session = session;
        _send = send;
        session.Data += OnData;
    }

    private void OnData(byte[] data)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _recorder?.Write(data);
            _buffer.Write(data, 0, data.Length);
            if (_scheduled) return;
            _scheduled = true;
        }
        _ = Task.Delay(6).ContinueWith(_ => Flush());
    }

    public void Flush()
    {
        // one after the other: otherwise a later piece could overtake an earlier one
        lock (_sendGate)
        {
            byte[] chunk;
            lock (_gate)
            {
                chunk = _buffer.ToArray();
                _buffer.SetLength(0);
                _scheduled = false;
            }
            if (chunk.Length > 0) _send(chunk);
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        StopRecording();
        Session.Dispose();
    }
}
