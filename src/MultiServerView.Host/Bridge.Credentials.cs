using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Ssh;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> CredentialsAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "keys.list":
                return _vault.ListKeys().Select(KeyDto).ToList();
            case "keys.save":
            {
                var key = p.Deserialize<KeyEntry>(Json.Options) ?? throw new ArgumentException("Invalid key.");
                if (string.IsNullOrWhiteSpace(key.Name)) throw new ArgumentException("Please give the key a name.");

                var existing = string.IsNullOrWhiteSpace(key.Id) ? null : _vault.FindKey(key.Id);
                if (existing != null && string.IsNullOrWhiteSpace(key.PrivateKey))
                {
                    // Only renamed: the key material stays as it is.
                    existing.Name = key.Name;
                    var renamed = KeyDto(_vault.UpsertKey(existing));
                    _mcp.InvalidateConnections();
                    return renamed;
                }

                key.Kind = KeyTools.Inspect(key.PrivateKey, key.Passphrase);
                var savedKey = KeyDto(_vault.UpsertKey(key));
                _mcp.InvalidateConnections();
                return savedKey;
            }
            case "keys.delete":
                _vault.DeleteKey(Str(p, "id"));
                _mcp.InvalidateConnections();
                return null;
            case "keys.generate":
            {
                var name = Str(p, "name").Trim();
                if (name.Length == 0) throw new ArgumentException("Please give the key a name.");
                var generated = KeyTools.Generate(Opt(p, "type"), Int(p, "bits", 3072), Opt(p, "comment"));
                return KeyDto(_vault.UpsertKey(new KeyEntry { Name = name, PrivateKey = generated.PrivateKey, Kind = generated.Kind }));
            }
            case "keys.export":
            {
                // Saves the key as a file OpenSSH understands: the private key (like ~/.ssh/id_ed25519) or the ".pub" line.
                var key = _vault.FindKey(Str(p, "id")) ?? throw new KeyNotFoundException("Key not found.");
                var isPrivate = Str(p, "part") == "private";
                var fileName = KeyFileName(key.Name) + (isPrivate ? "" : ".pub");
                var path = await _platform.PickSavePathAsync(fileName);
                if (path == null) return new { saved = false };
                var text = isPrivate ? key.PrivateKey.Replace("\r\n", "\n") : KeyTools.PublicKeyLine(key, key.Name);
                if (!text.EndsWith('\n')) text += "\n";
                var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
                // ssh refuses a private key that others can read
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = isPrivate ? UnixFileMode.UserRead | UnixFileMode.UserWrite : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                await using (var fs = new FileStream(path, options))
                await using (var writer = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
                    await writer.WriteAsync(text);
                if (isPrivate && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return new { saved = true, path };
            }
            case "keys.install":
            {
                var key = _vault.FindKey(Str(p, "keyId")) ?? throw new KeyNotFoundException("Key not found.");
                var original = _vault.Find(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                var server = WithTypedCredentials(_vault.FindResolved(original.Id)!, p, out var saveCredentials);
                var login = server.Auth == AuthMethod.Key ? _vault.FindKey(server.KeyId) : null;
                await KeyInstaller.InstallAsync(server, login, KeyTools.PublicKeyLine(key, "MultiServerView"), CheckHost, Jumps);
                saveCredentials?.Invoke();
                if (Bool(p, "switchHost") && string.IsNullOrEmpty(original.IdentityId))
                {
                    var updated = original.Clone();
                    updated.Auth = AuthMethod.Key;
                    updated.KeyId = key.Id;
                    _vault.Upsert(updated);
                    _mcp.InvalidateConnections();
                }
                return null;
            }
            case "identities.list":
                return _vault.ListIdentities().Select(IdentityDto).ToList();
            case "identities.save":
            {
                var identity = p.Deserialize<IdentityEntry>(Json.Options) ?? throw new ArgumentException("Invalid identity.");
                if (string.IsNullOrWhiteSpace(identity.Name)) throw new ArgumentException("Please give the identity a name.");
                var existing = string.IsNullOrWhiteSpace(identity.Id) ? null : _vault.FindIdentity(identity.Id);
                // Empty password field = unchanged (saved passwords never go to the UI).
                if (existing != null && identity.Password.Length == 0 && identity.Auth == AuthMethod.Password) identity.Password = existing.Password;
                var saved = IdentityDto(_vault.UpsertIdentity(identity));
                _mcp.InvalidateConnections();
                return saved;
            }
            case "identities.delete":
                _vault.DeleteIdentity(Str(p, "id"));
                _mcp.InvalidateConnections();
                return null;
            case "snippets.list":
                return _vault.ListSnippets();
            case "snippets.save":
            {
                var snippet = p.Deserialize<SnippetEntry>(Json.Options) ?? throw new ArgumentException("Invalid snippet.");
                if (string.IsNullOrWhiteSpace(snippet.Name) || string.IsNullOrWhiteSpace(snippet.Command))
                    throw new ArgumentException("Name and command are required.");
                return _vault.UpsertSnippet(snippet);
            }
            case "snippets.delete":
                _vault.DeleteSnippet(Str(p, "id"));
                return null;
            default:
                throw UnknownMethod(method);
        }
    }

    /// <summary>"My Server Key" -> "My_Server_Key"; never a path or a name Windows refuses.</summary>
    private static string KeyFileName(string name)
    {
        var safe = TerminalRecorder.SafeName(name);
        return safe == "session" ? "id_key" : safe;
    }

    private static object IdentityDto(IdentityEntry i) => new
    {
        id = i.Id,
        name = i.Name,
        username = i.Username,
        hasPassword = i.Password.Length > 0,
        auth = i.Auth,
        keyId = i.KeyId,
        updatedAt = i.UpdatedAt
    };

    private static string? PublicKeyOf(KeyEntry k)
    {
        try { return KeyTools.PublicKeyLine(k); }
        catch (Exception) { return null; }
    }

    private static object KeyDto(KeyEntry k) => new
    {
        id = k.Id,
        name = k.Name,
        kind = k.Kind,
        publicKey = PublicKeyOf(k) ?? "",
        fingerprint = PublicKeyOf(k) is { } pk ? KeyTools.Fingerprint(pk) : "",
        hasPassphrase = k.Passphrase.Length > 0,
        updatedAt = k.UpdatedAt
    };
}
