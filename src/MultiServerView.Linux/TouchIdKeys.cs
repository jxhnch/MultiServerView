using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MultiServerView.Core;

namespace MultiServerView.Linux;

/// <summary>
/// Touch ID through a key in the Secure Enclave (packaging/macos/touchid). The keychain is not used on purpose: it refuses
/// Touch ID entries of apps without an Apple developer signature, the Secure Enclave does not.
/// </summary>
internal sealed class TouchIdKeys : IDeviceKeys
{
    private const string Library = "msvtouchid";
    private const int SessionCapacity = 512;

    private readonly string _session;

    public TouchIdKeys(string dataDir)
    {
        var folder = Path.GetFullPath(dataDir).TrimEnd('/');
        _session = "/msv." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..16];
    }

    /// <summary>The library is only part of the packaged app.</summary>
    public static bool HasLibrary => File.Exists(Path.Combine(AppContext.BaseDirectory, "lib" + Library + ".dylib"));

    public string Name => "Touch ID";

    public Task<bool> IsAvailableAsync() => Task.FromResult(HasLibrary && Available() == 1);

    public Task<DeviceKey> CreateAsync() => Task.Run(() =>
    {
        var key = Create(biometric: true);
        // creating a key does not ask for the finger: use it once, so that it is certain to work
        using var probe = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        CryptographicOperations.ZeroMemory(Agree(key.Handle, P256Point.Export(probe)));
        return key;
    });

    internal static DeviceKey Create(bool biometric)
    {
        var handle = new byte[4096];
        var point = new byte[65];
        Check(Create(biometric ? 1 : 0, handle, handle.Length, out var length, point));
        return new DeviceKey(point, handle[..length]);
    }

    public Task<byte[]> AgreeAsync(byte[] handle, byte[] peerPublicKey) => Task.Run(() => Agree(handle, peerPublicKey));

    internal static byte[] Agree(byte[] handle, byte[] peerPublicKey)
    {
        if (peerPublicKey.Length != 65) throw new CryptographicException("Not a P-256 public key.");
        var secret = new byte[32];
        Check(Agree(handle, handle.Length, peerPublicKey, secret));
        return secret;
    }

    /// <summary>The key only exists in the file of <see cref="DeviceUnlock"/>.</summary>
    public Task DeleteAsync() => Task.CompletedTask;

    public byte[]? ReadSession()
    {
        if (!HasLibrary) return null;
        var block = new byte[SessionCapacity];
        if (SessionRead(_session, block, block.Length) != 0) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(block);
        return length is > 0 and <= SessionCapacity - 4 ? block[4..(4 + length)] : null;
    }

    public void WriteSession(byte[] data)
    {
        if (!HasLibrary) return;
        if (data.Length > SessionCapacity - 4) throw new InvalidOperationException("The session data is too long.");
        var block = new byte[SessionCapacity];
        BinaryPrimitives.WriteInt32LittleEndian(block, data.Length);
        data.CopyTo(block, 4);
        if (SessionWrite(_session, block, block.Length) != 0) throw new IOException("The system did not provide memory for Touch ID.");
    }

    public void ClearSession()
    {
        if (HasLibrary) SessionClear(_session);
    }

    private static void Check(int result)
    {
        switch (result)
        {
            case 0: return;
            case 2: throw new OperationCanceledException();
            case 3: throw new InvalidOperationException("Touch ID is locked after too many attempts. Use the master password.");
            default: throw new InvalidOperationException("Touch ID did not work. Use the master password. If your fingerprints have changed, turn Touch ID off and on again in the settings.");
        }
    }

    [DllImport(Library, EntryPoint = "msv_touchid_available")]
    private static extern int Available();

    [DllImport(Library, EntryPoint = "msv_touchid_create")]
    private static extern int Create(int biometric, byte[] handle, int capacity, out int length, byte[] publicKey);

    [DllImport(Library, EntryPoint = "msv_touchid_agree")]
    private static extern int Agree(byte[] handle, int length, byte[] peer, byte[] secret);

    [DllImport(Library, EntryPoint = "msv_session_write", CharSet = CharSet.Ansi)]
    private static extern int SessionWrite(string name, byte[] data, int length);

    [DllImport(Library, EntryPoint = "msv_session_read", CharSet = CharSet.Ansi)]
    private static extern int SessionRead(string name, byte[] data, int length);

    [DllImport(Library, EntryPoint = "msv_session_clear", CharSet = CharSet.Ansi)]
    private static extern void SessionClear(string name);
}
