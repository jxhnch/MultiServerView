using System.Text.Json;

namespace MultiServerView.Core;

/// <summary>One open tab: the ids of its hosts (a split view has several), never names, addresses or secrets.</summary>
public sealed record SavedTab(string Kind, IReadOnlyList<string> Servers);

/// <param name="Active">Position of the tab that was shown, -1 for the host list.</param>
public sealed record OpenTabs(IReadOnlyList<SavedTab> Tabs, int Active)
{
    public static readonly OpenTabs None = new([], -1);
}

/// <summary>Remembers which tabs were open, so that they can be opened again after a restart.</summary>
public sealed class OpenTabsStore
{
    private const int MaxTabs = 200;
    private static readonly string[] Kinds = ["session", "sftp", "screen", "split"];
    private readonly string _file;
    private readonly object _gate = new();

    public OpenTabsStore(string file) => _file = file;

    public OpenTabs Load()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(_file) ? Clean(JsonSerializer.Deserialize<OpenTabs>(File.ReadAllText(_file), Json.Options)) : OpenTabs.None;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return OpenTabs.None;
            }
        }
    }

    public void Save(OpenTabs tabs)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(Clean(tabs), Json.Options);
        lock (_gate)
        {
            AtomicFile.EnsurePrivateFolderOf(_file);
            AtomicFile.Write(_file, content);
        }
    }

    private static OpenTabs Clean(OpenTabs? tabs)
    {
        if (tabs?.Tabs == null) return OpenTabs.None;
        if (tabs.Tabs.Count > MaxTabs || tabs.Tabs.Any(t => t == null || !Kinds.Contains(t.Kind) || t.Servers is not { Count: > 0 and <= MaxTabs } || t.Servers.Any(id => id is not { Length: > 0 and <= 200 })))
            return OpenTabs.None;
        return tabs with { Active = tabs.Active >= 0 && tabs.Active < tabs.Tabs.Count ? tabs.Active : -1 };
    }
}
