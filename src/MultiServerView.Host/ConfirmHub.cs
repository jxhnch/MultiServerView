using System.Collections.Concurrent;
using System.Text.Json;

namespace MultiServerView.Host;

/// <summary>Asks the person at the window to allow something. No answer in time counts as no.</summary>
internal sealed class ConfirmHub
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(90);

    private sealed record Question(string Id, TaskCompletionSource<bool> Answer, Task<bool> Result);

    private readonly Action<object> _emit;
    private readonly ConcurrentDictionary<string, Question> _open = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public ConfirmHub(Action<object> emit) => _emit = emit;

    public Func<string, bool>? WithoutWindow { get; set; }

    public Task<bool> AskAsync(string key, string title, string message, string confirm, Action? onYes = null)
    {
        lock (_gate)
        {
            if (WithoutWindow is { } decide)
            {
                var yes = decide(message);
                if (yes) onYes?.Invoke();
                return Task.FromResult(yes);
            }
            if (_open.TryGetValue(key, out var open)) return open.Result;
            var id = Guid.NewGuid().ToString("N");
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var start = new TaskCompletionSource();
            var result = CompleteAsync(start.Task, key, answer.Task, onYes);
            _open[key] = new Question(id, answer, result);
            start.SetResult();
            _emit(new { @event = "confirm.request", requestId = id, title, message, confirm });
            return result;
        }
    }

    private async Task<bool> CompleteAsync(Task start, string key, Task<bool> answer, Action? onYes)
    {
        await start;
        var yes = false;
        try
        {
            yes = await answer.WaitAsync(Wait);
            if (yes) onYes?.Invoke();
        }
        catch (TimeoutException) { }
        finally
        {
            _open.TryRemove(key, out _);
        }
        return yes;
    }

    public Task<bool>? Open(string key) => _open.TryGetValue(key, out var q) ? q.Result : null;

    public void Reply(JsonElement p)
    {
        var id = p.TryGetProperty("requestId", out var r) ? r.GetString() : null;
        var ok = p.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        foreach (var q in _open.Values)
            if (q.Id == id) q.Answer.TrySetResult(ok);
    }

    public void DenyAll()
    {
        foreach (var q in _open.Values) q.Answer.TrySetResult(false);
    }
}
