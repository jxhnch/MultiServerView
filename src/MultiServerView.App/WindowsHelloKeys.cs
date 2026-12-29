using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using MultiServerView.Core;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace MultiServerView.App;

/// <summary>
/// Windows Hello. Its key can only sign, so the signature of a fixed challenge (RSA PKCS#1, always the same) becomes the key that
/// encrypts the private ECDH key. Without face, finger or PIN there is no signature and nothing can be decrypted.
/// </summary>
internal sealed class WindowsHelloKeys : IDeviceKeys
{
    private const int ChallengeSize = 32;
    private const string RegistryPath = @"Software\MultiServerView";
    private const string PromptClass = "Credential Dialog Xaml Host";

    private readonly string _scope;
    private readonly string _credential;

    public WindowsHelloKeys(string dataDir)
    {
        var folder = Path.GetFullPath(dataDir).TrimEnd('\\', '/').ToUpperInvariant();
        _scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..16];
        _credential = "MultiServerView." + _scope;
    }

    public string Name => "Windows Hello";

    public async Task<bool> IsAvailableAsync()
    {
        try { return await KeyCredentialManager.IsSupportedAsync(); }
        catch (Exception ex) when (ex is COMException or TypeLoadException or UnauthorizedAccessException) { return false; }
    }

    public async Task<DeviceKey> CreateAsync()
    {
        var created = await InFrontAsync(() => KeyCredentialManager.RequestCreateAsync(_credential, KeyCredentialCreationOption.ReplaceExisting).AsTask());
        Check(created.Status);
        var challenge = RandomNumberGenerator.GetBytes(ChallengeSize);
        var wrapping = await SignedKeyAsync(created.Credential, challenge);
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = ecdh.ExportPkcs8PrivateKey();
        try
        {
            return new DeviceKey(P256Point.Export(ecdh), [.. challenge, .. SealedBox.Seal(wrapping, privateKey)]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
            CryptographicOperations.ZeroMemory(wrapping);
        }
    }

    public async Task<byte[]> AgreeAsync(byte[] handle, byte[] peerPublicKey)
    {
        var opened = await KeyCredentialManager.OpenAsync(_credential);
        Check(opened.Status);
        var wrapping = await SignedKeyAsync(opened.Credential, handle[..ChallengeSize]);
        byte[]? privateKey = null;
        try
        {
            privateKey = SealedBox.Open(wrapping, handle.AsSpan(ChallengeSize));
            using var ecdh = ECDiffieHellman.Create();
            ecdh.ImportPkcs8PrivateKey(privateKey, out _);
            using var peer = P256Point.Import(peerPublicKey);
            return ecdh.DeriveRawSecretAgreement(peer.PublicKey);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw Lost();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapping);
            if (privateKey != null) CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    public async Task DeleteAsync()
    {
        try { await KeyCredentialManager.DeleteAsync(_credential); }
        catch (Exception ex) when (ex is COMException or TypeLoadException or UnauthorizedAccessException or FileNotFoundException) { /* already gone */ }
    }

    public byte[]? ReadSession()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath + @"\Session");
        return key?.GetValue(_scope) as byte[];
    }

    /// <summary>A volatile registry key: Windows keeps it in memory only and drops it when the user signs out or the PC restarts.</summary>
    public void WriteSession(byte[] data)
    {
        using var parent = Registry.CurrentUser.CreateSubKey(RegistryPath);
        using var key = parent.CreateSubKey("Session", writable: true, RegistryOptions.Volatile);
        key.SetValue(_scope, data, RegistryValueKind.Binary);
    }

    public void ClearSession()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath + @"\Session", writable: true);
        key?.DeleteValue(_scope, throwOnMissingValue: false);
    }

    private static async Task<byte[]> SignedKeyAsync(KeyCredential credential, byte[] challenge)
    {
        var signed = await InFrontAsync(() => credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(challenge)).AsTask());
        Check(signed.Status);
        CryptographicBuffer.CopyToByteArray(signed.Result, out var signature);
        try { return HKDF.DeriveKey(HashAlgorithmName.SHA256, signature, 32, challenge, "MultiServerView.windows-hello.v1"u8.ToArray()); }
        finally { CryptographicOperations.ZeroMemory(signature); }
    }

    private static void Check(KeyCredentialStatus status)
    {
        switch (status)
        {
            case KeyCredentialStatus.Success: return;
            case KeyCredentialStatus.UserCanceled or KeyCredentialStatus.UserPrefersPassword: throw new OperationCanceledException();
            case KeyCredentialStatus.NotFound: throw Lost();
            case KeyCredentialStatus.SecurityDeviceLocked: throw new InvalidOperationException("Windows Hello is locked after too many attempts. Use the master password.");
            default: throw new InvalidOperationException("Windows Hello is not available right now. Use the master password.");
        }
    }

    private static DeviceKeyLostException Lost() =>
        new("Windows Hello was set up again. Unlock with the master password, then turn it on again in the settings.");

    /// <summary>For desktop programs Windows sometimes opens its dialog behind the window: bring it to the front.</summary>
    private static async Task<T> InFrontAsync<T>(Func<Task<T>> prompt)
    {
        var running = prompt();
        for (var i = 0; i < 25 && !running.IsCompleted; i++)
        {
            await Task.WhenAny(running, Task.Delay(200));
            var dialog = FindWindow(PromptClass, null);
            if (dialog == IntPtr.Zero || running.IsCompleted) continue;
            SetForegroundWindow(dialog);
            break;
        }
        return await running;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? title);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
}
