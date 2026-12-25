using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using MultiServerView.Core.Sync;

namespace MultiServerView.Core;

/// <param name="PublicKey">P-256 point, uncompressed (65 bytes).</param>
/// <param name="Handle">What the platform needs to use the private key again. Useless without the gesture of the user.</param>
public sealed record DeviceKey(byte[] PublicKey, byte[] Handle);

/// <summary>The key of the device does not exist any more (for example Windows Hello was set up again).</summary>
public sealed class DeviceKeyLostException : InvalidOperationException
{
    public DeviceKeyLostException(string message) : base(message) { }
}

/// <summary>A private key that the system only uses after a gesture of the user (Windows Hello, Touch ID).</summary>
public interface IDeviceKeys
{
    /// <summary>"Windows Hello" or "Touch ID".</summary>
    string Name { get; }

    Task<bool> IsAvailableAsync();

    /// <summary>Creates a new key and asks for the gesture. Throws <see cref="OperationCanceledException"/> if the user cancels.</summary>
    Task<DeviceKey> CreateAsync();

    /// <summary>Asks for the gesture and returns the raw ECDH secret with the given public key.</summary>
    Task<byte[]> AgreeAsync(byte[] handle, byte[] peerPublicKey);

    Task DeleteAsync();

    /// <summary>Small memory that the system forgets when the device restarts. It is never written to disk.</summary>
    byte[]? ReadSession();
    void WriteSession(byte[] data);
    void ClearSession();
}

public sealed record DeviceUnlockStatus(string Name, bool Available, bool Enabled, bool Ready);

/// <summary>
/// Unlocks the vault with Windows Hello or Touch ID. After every unlock with the master password the vault key is encrypted for
/// the public key of the device and kept in memory that does not survive a restart. Only the private key of the device opens it,
/// and the system releases that one only after the gesture. So the first unlock after a restart always needs the master password.
/// </summary>
public sealed class DeviceUnlock
{
    private const int PointSize = 65;
    private const int KeyRecordSize = 4 + 16 + 32;

    private sealed class Disk
    {
        public string Protected { get; set; } = "";
    }

    private readonly VaultStore _vault;
    private readonly IDeviceKeys? _keys;
    private readonly ISecretProtector _protector;
    private readonly string _path;
    private readonly SemaphoreSlim _prompt = new(1, 1);

    public DeviceUnlock(VaultStore vault, IDeviceKeys? keys, ISecretProtector protector, string path)
    {
        _vault = vault;
        _keys = keys;
        _protector = protector;
        _path = path;
    }

    public async Task<DeviceUnlockStatus> StatusAsync()
    {
        if (_keys == null) return new DeviceUnlockStatus("", false, false, false);
        var enabled = Load() != null;
        var available = await _keys.IsAvailableAsync();
        return new DeviceUnlockStatus(_keys.Name, available, enabled, enabled && available && _keys.ReadSession() != null);
    }

    /// <summary>Turns it on. The vault must be unlocked.</summary>
    public Task EnableAsync() => PromptAsync(async keys =>
    {
        if (!_vault.IsUnlocked) throw new InvalidOperationException("The vault is locked.");
        if (!await keys.IsAvailableAsync()) throw new InvalidOperationException($"{keys.Name} is not set up on this device.");
        var device = await keys.CreateAsync();
        AtomicFile.EnsurePrivateFolderOf(_path);
        var secret = Convert.ToBase64String([.. device.PublicKey, .. device.Handle]);
        AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(new Disk { Protected = _protector.Protect(secret) }, Json.Options));
        keys.WriteSession(Wrap(device.PublicKey));
        return true;
    });

    public async Task DisableAsync()
    {
        if (_keys == null) return;
        _keys.ClearSession();
        File.Delete(_path);
        await _keys.DeleteAsync();
    }

    /// <summary>Call after every unlock with the master password and after changing it. Needs no gesture and never fails the unlock.</summary>
    public void Remember()
    {
        if (_keys == null || Load() is not { } device) return;
        try
        {
            _keys.WriteSession(Wrap(device.PublicKey));
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _keys.ClearSession();
        }
    }

    /// <summary>Asks for the gesture and unlocks the vault. Throws <see cref="OperationCanceledException"/> if the user cancels.</summary>
    public Task UnlockAsync() => PromptAsync(async keys =>
    {
        if (Load() is not { } device) throw new InvalidOperationException($"{keys.Name} is not turned on for this vault.");
        var session = keys.ReadSession() ?? throw new InvalidOperationException("Enter the master password once after a restart.");
        if (session.Length != PointSize + SealedBox.Overhead + KeyRecordSize)
        {
            keys.ClearSession();
            throw new InvalidOperationException("Enter the master password.");
        }
        var peer = session[..PointSize];
        byte[] shared;
        try
        {
            shared = await keys.AgreeAsync(device.Handle, peer);
        }
        catch (DeviceKeyLostException)
        {
            await DisableAsync();
            throw;
        }
        byte[]? wrapping = null, record = null, key = null;
        try
        {
            wrapping = WrappingKey(shared, peer, device.PublicKey);
            record = SealedBox.Open(wrapping, session.AsSpan(PointSize));
            key = record[20..];
            _vault.UnlockWithKey(new VaultKey(key, record[4..20], BinaryPrimitives.ReadInt32LittleEndian(record)));
        }
        catch (VaultMismatchException)
        {
            keys.ClearSession();
            throw new InvalidOperationException("The master password was changed on another device. Enter the new one.");
        }
        catch (AuthenticationTagMismatchException)
        {
            keys.ClearSession();
            throw new InvalidOperationException($"{keys.Name} could not open the vault. Enter the master password.");
        }
        finally
        {
            foreach (var secret in new[] { shared, wrapping, record, key })
                if (secret != null) CryptographicOperations.ZeroMemory(secret);
        }
        return true;
    });

    private async Task PromptAsync(Func<IDeviceKeys, Task<bool>> action)
    {
        if (_keys == null) throw new InvalidOperationException("This system has no supported device unlock.");
        if (!await _prompt.WaitAsync(0)) throw new InvalidOperationException($"{_keys.Name} is already asking.");
        try { await action(_keys); }
        finally { _prompt.Release(); }
    }

    private byte[] Wrap(byte[] devicePublicKey)
    {
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = P256Point.Export(ephemeral);
        using var device = P256Point.Import(devicePublicKey);
        var shared = ephemeral.DeriveRawSecretAgreement(device.PublicKey);
        var wrapping = WrappingKey(shared, point, devicePublicKey);
        var record = new byte[KeyRecordSize];
        try
        {
            _vault.UseKey(key =>
            {
                BinaryPrimitives.WriteInt32LittleEndian(record, key.Iterations);
                key.Salt.CopyTo(record, 4);
                key.Key.CopyTo(record, 20);
            });
            return [.. point, .. SealedBox.Seal(wrapping, record)];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(wrapping);
            CryptographicOperations.ZeroMemory(record);
        }
    }

    private static byte[] WrappingKey(byte[] shared, byte[] ephemeral, byte[] device) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, [.. ephemeral, .. device], "MultiServerView.device-unlock.v1"u8.ToArray());

    private DeviceKey? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var disk = JsonSerializer.Deserialize<Disk>(File.ReadAllText(_path), Json.Options);
            var all = Convert.FromBase64String(_protector.Unprotect(disk?.Protected ?? ""));
            return all.Length > PointSize ? new DeviceKey(all[..PointSize], all[PointSize..]) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>AES-256-GCM with a random nonce: nonce(12) | tag(16) | ciphertext.</summary>
public static class SealedBox
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    public const int Overhead = NonceSize + TagSize;

    public static byte[] Seal(byte[] key, ReadOnlySpan<byte> plain)
    {
        var box = new byte[Overhead + plain.Length];
        RandomNumberGenerator.Fill(box.AsSpan(0, NonceSize));
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(box.AsSpan(0, NonceSize), plain, box.AsSpan(Overhead), box.AsSpan(NonceSize, TagSize));
        return box;
    }

    public static byte[] Open(byte[] key, ReadOnlySpan<byte> box)
    {
        if (box.Length < Overhead) throw new CryptographicException("The encrypted data is too short.");
        var plain = new byte[box.Length - Overhead];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(box[..NonceSize], box[Overhead..], box.Slice(NonceSize, TagSize), plain);
        return plain;
    }
}

/// <summary>P-256 public keys as an uncompressed point (0x04 | X | Y), the form CryptoKit uses too.</summary>
public static class P256Point
{
    public static byte[] Export(ECDiffieHellman key)
    {
        var q = key.ExportParameters(false).Q;
        return [4, .. q.X!, .. q.Y!];
    }

    public static ECDiffieHellman Import(byte[] point)
    {
        if (point.Length != 65 || point[0] != 4) throw new CryptographicException("Not a P-256 public key.");
        return ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] } });
    }
}
