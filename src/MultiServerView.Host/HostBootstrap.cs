using MultiServerView.Core;
using MultiServerView.Core.Sync;
using MultiServerView.Core.Update;

namespace MultiServerView.Host;

/// <summary>Creates the bridge with all its stores for a data folder. Used by every platform app.</summary>
public static class HostBootstrap
{
    /// <param name="rdpFactory">Creates the RDP hosting of the platform; gets a function that returns the current settings.</param>
    public static Bridge Create(string dataDir, IHostPlatform platform, Action<object> emit, Func<Func<AppSettings>, IRdpController> rdpFactory)
    {
        var vault = new VaultStore(Path.Combine(dataDir, "vault.msv"));
        var sourceSettings = new SyncSettingsStore(Path.Combine(dataDir, "sync.json"), platform.Secrets);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        var source = new SourceService(vault, sourceSettings, cfg => new SupabaseClient(http, cfg.Url, cfg.AnonKey));
        var appSettings = new AppSettingsStore(Path.Combine(dataDir, "settings.json"), platform.Secrets);
        var rdp = rdpFactory(() => appSettings.Current);
        var history = new HistoryStore(Path.Combine(dataDir, "history.json"));
        var deviceUnlock = new DeviceUnlock(vault, platform.DeviceKeys, platform.Secrets, Path.Combine(dataDir, "device-unlock.json"));
        return new Bridge(vault, source, history, appSettings, rdp, emit, platform, new InstalledVersion(Path.Combine(dataDir, "last-version.txt")),
            new OpenTabsStore(Path.Combine(dataDir, "tabs.json")), deviceUnlock);
    }
}
