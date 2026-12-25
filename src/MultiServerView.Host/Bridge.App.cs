using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Mcp;
using MultiServerView.Core.Update;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> AppAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "update.check":
            {
                var current = AppVersion;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var info = await UpdateChecker.CheckAsync(_http, current, cts.Token, installer: _platform.UpdateAsset);
                _cachedUpdate = info != null ? (info, DateTimeOffset.UtcNow) : null;
                return new { current, available = info != null, version = info?.Version ?? "", notes = info?.Notes ?? "", pageUrl = info?.PageUrl ?? "", canInstall = info?.SetupUrl != null && _platform.CanSelfUpdate, installHint = _platform.UpdateHint };
            }
            case "update.finished":
                return new { version = _installedVersion?.TakeUpdate(AppVersion, _vault.Exists) };
            case "update.install":
            {
                var cached = _cachedUpdate;
                UpdateInfo? info;
                if (cached is { } c && DateTimeOffset.UtcNow - c.At < TimeSpan.FromMinutes(10))
                {
                    info = c.Info;
                }
                else
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    info = await UpdateChecker.CheckAsync(_http, AppVersion, cts.Token, installer: _platform.UpdateAsset);
                    _cachedUpdate = info != null ? (info, DateTimeOffset.UtcNow) : null;
                }
                if (info?.SetupUrl == null || !UpdateChecker.IsGitHubUrl(info.SetupUrl, UpdateChecker.Repository)) throw new InvalidOperationException("No installer found for the new version. Download it from the releases page.");
                if (!_platform.CanSelfUpdate) throw new InvalidOperationException("This copy cannot update itself. Download the new version from the releases page.");
                if (info.ChecksumsUrl == null || info.SetupName == null)
                    throw new InvalidOperationException("This release does not publish SHA256SUMS.txt. Please download and verify the installer manually from the releases page.");
                var expectedSha256 = await UpdateChecker.FetchExpectedSha256Async(_http, info.ChecksumsUrl, info.SetupName);
                await _platform.InstallUpdateAsync(info.SetupUrl, info.Version, expectedSha256);
                return null;
            }
            case "confirm.reply":
                _confirm.Reply(p);
                return null;
            case "settings.get":
                return _settings.Current;
            case "settings.save":
            {
                var saved = _settings.Save(p.Deserialize<AppSettings>(Json.Options) ?? throw new ArgumentException("Invalid settings."));
                _mcp.Apply(saved);
                _emit(new { @event = "mcp.status", running = _mcp.Running, error = _mcp.Error });
                return saved;
            }
            case "app.info":
                return new { platform = _platform.Name, customTitleBar = _platform.CustomTitleBar, canSelfUpdate = _platform.CanSelfUpdate, dragFiles = _platform.CanDragFiles };
            case "app.openTabs":
                return _openTabs?.Load() ?? OpenTabs.None;
            case "app.saveOpenTabs":
                _openTabs?.Save(p.Deserialize<OpenTabs>(Json.Options) ?? OpenTabs.None);
                return null;
            case "mcp.screenReply":
                _screens.Reply(p);
                return null;
            case "mcp.status":
                return new { running = _mcp.Running, error = _mcp.Error };
            case "mcp.configure":
            {
                var client = Str(p, "client");
                var action = Str(p, "action");
                var workspace = Opt(p, "workspace");
                string? ws = workspace.Length > 0 ? workspace : null;
                var s = _settings.Current;
                var url = $"http://127.0.0.1:{s.McpPort}/mcp";
                return action switch
                {
                    "status" => McpClientConfig.Status(client, url, s.McpToken, workspaceDir: ws),
                    "statusAll" => McpClientConfig.StatusAll(url, s.McpToken),
                    "add" => s.McpEnabled && s.McpToken.Length > 0
                        ? McpClientConfig.Add(client, url, s.McpToken, workspaceDir: ws)
                        : throw new InvalidOperationException("Enable the MCP server first."),
                    "remove" => McpClientConfig.Remove(client, workspaceDir: ws),
                    _ => throw new ArgumentException("Unknown action: " + action)
                };
            }
            case "dialog.pickFolder":
                return new { path = await _platform.PickFolderAsync(Opt(p, "title").Length > 0 ? Opt(p, "title") : "Choose folder") };
            case "window.command":
                return new { maximized = _platform.WindowCommand(Str(p, "command")) };
            default:
                throw UnknownMethod(method);
        }
    }

    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private static string AppVersion => typeof(Bridge).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
