using System.Text.Json;
using MultiServerView.Core.Sync;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> VaultAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "vault.status":
                return new { exists = _vault.Exists, unlocked = _vault.IsUnlocked };
            case "vault.create":
                _vault.Create(Str(p, "password"));
                return null;
            case "vault.unlock":
            {
                // First look at the source: a newer vault from another device is taken over before it is opened.
                if (_source.Settings.IsConfigured) await _auto.RefreshBeforeUnlockAsync(TimeSpan.FromSeconds(3));
                _vault.Unlock(Str(p, "password"));
                _deviceUnlock.Remember();
                _ = _auto.RefreshNowAsync().ContinueWith(_ => { }); // saves waiting changes / reports a conflict
                return null;
            }
            case "vault.deviceStatus":
                return await _deviceUnlock.StatusAsync();
            case "vault.deviceUnlock":
            {
                if (_source.Settings.IsConfigured) await _auto.RefreshBeforeUnlockAsync(TimeSpan.FromSeconds(3));
                try { await _deviceUnlock.UnlockAsync(); }
                catch (OperationCanceledException) { return new { unlocked = false }; }
                _ = _auto.RefreshNowAsync().ContinueWith(_ => { });
                return new { unlocked = true };
            }
            case "vault.deviceEnable":
                try { await _deviceUnlock.EnableAsync(); }
                catch (OperationCanceledException) { /* the status says that it is still off */ }
                return await _deviceUnlock.StatusAsync();
            case "vault.deviceDisable":
                await _deviceUnlock.DisableAsync();
                return await _deviceUnlock.StatusAsync();
            case "vault.summary":
                return _vault.Summary();
            case "vault.clear":
            {
                // Check the password first, then disconnect everything and clear.
                _vault.VerifyPassword(Str(p, "password"));
                CloseAllVaultSessions();
                return _vault.Clear(Str(p, "password"));
            }
            case "vault.lock":
                CloseAllVaultSessions();
                _vault.Lock();
                return null;
            case "vault.changePassword":
            {
                _vault.ChangePassword(Str(p, "oldPassword"), Str(p, "newPassword"));
                _deviceUnlock.Remember();
                if (!_source.Settings.IsConfigured) return new { cloud = "none" };
                try
                {
                    _source.MarkDirty();
                    var outcome = await _source.PushAsync();
                    return outcome == RefreshOutcome.NoChange
                        ? new { cloud = "updated", message = "" }
                        : new { cloud = "failed", message = _source.Status.Message };
                }
                catch (Exception ex)
                {
                    return new { cloud = "failed", message = Friendly(ex) };
                }
            }
            case "vault.export":
            {
                var path = await _platform.PickSavePathAsync($"MultiServerView-Backup-{DateTime.Now:yyyy-MM-dd}.msv");
                if (path == null) return new { saved = false };
                _vault.ExportTo(path);
                return new { saved = true, path };
            }
            case "vault.info":
                return new { path = _vault.FilePath, version = typeof(Bridge).Assembly.GetName().Version?.ToString(3) ?? "" };
            case "vault.reveal":
                _platform.RevealInFileManager(_vault.FilePath);
                return null;
            case "source.get":
                return new { info = SourceDto(_source.Settings), status = AutoSync.StatusDto(_source.Status) };
            case "source.probe":
            {
                var r = await _source.ProbeAsync(ReadSourceConfig(p));
                return new { kind = r.Kind.ToString().ToLowerInvariant(), sameVault = r.SameVault };
            }
            case "source.moveHere":
                await _source.MoveHereAsync(ReadSourceConfig(p), Bool(p, "overwrite"));
                return new { info = SourceDto(_source.Settings), status = AutoSync.StatusDto(_source.Status) };
            case "source.useExisting":
            {
                var backup = await _source.UseExistingAsync(ReadSourceConfig(p, keepStoredPassword: false));
                CloseEverythingForReplacedVault();
                return new { backup };
            }
            case "source.resolve":
            {
                var choice = Str(p, "choice");
                var backup = await _source.ResolveAsync(choice);
                if (choice == "source") CloseEverythingForReplacedVault();
                return new { backup };
            }
            case "source.retry":
            {
                await _auto.RefreshNowAsync();
                return new { status = AutoSync.StatusDto(_source.Status) };
            }
            case "source.disconnect":
                _source.Disconnect();
                return new { info = SourceDto(_source.Settings), status = AutoSync.StatusDto(_source.Status) };
            case "source.signUp":
                return new { signedIn = await _source.SignUpAsync(ReadSourceConfig(p)) };
            case "source.pickFolder":
                return new { path = await _platform.PickFolderAsync("Choose the folder for your vault (e.g. a folder in OneDrive or iCloud Drive)") };
            default:
                throw UnknownMethod(method);
        }
    }

    private static object SourceDto(SyncSettings s) => new
    {
        configured = s.IsConfigured,
        mode = s.IsConfigured ? s.Mode : "local",
        folder = s.Folder,
        url = s.Url,
        anonKey = s.AnonKey,
        email = s.Email,
        hasPassword = s.Password.Length > 0,
        lastSaved = s.LastSync
    };

    private SyncSettings ReadSourceConfig(JsonElement p, bool keepStoredPassword = true)
    {
        var stored = _source.Settings;
        var password = Opt(p, "password");
        var mode = Opt(p, "mode");
        return new SyncSettings
        {
            Mode = mode is SyncSettings.ModeFolder or SyncSettings.ModeGist ? mode : SyncSettings.ModeSupabase,
            Folder = Opt(p, "folder").Trim(),
            Url = Opt(p, "url").Trim(),
            AnonKey = Opt(p, "anonKey").Trim(),
            Email = Opt(p, "email").Trim(),
            // Empty password field = "unchanged" (the saved one is never sent to the UI).
            Password = password.Length > 0 ? password : keepStoredPassword && stored.Mode == mode ? stored.Password : ""
        };
    }
}
