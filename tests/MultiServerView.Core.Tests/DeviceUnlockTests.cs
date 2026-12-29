using System.Security.Cryptography;
using MultiServerView.Core;
using MultiServerView.Core.Sync;
using Xunit;

namespace MultiServerView.Core.Tests;

public sealed class DeviceUnlockTests : IDisposable
{
    private const string Master = "master-password";

    private sealed class FakeKeys : IDeviceKeys
    {
        public byte[]? Session;
        public bool Available = true, Cancel, Lost, Deleted;
        public int Prompts;
        public TaskCompletionSource? Hold;

        public string Name => "Fake Hello";
        public Task<bool> IsAvailableAsync() => Task.FromResult(Available);

        public Task<DeviceKey> CreateAsync()
        {
            Prompts++;
            if (Cancel) throw new OperationCanceledException();
            using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            return Task.FromResult(new DeviceKey(P256Point.Export(key), key.ExportPkcs8PrivateKey()));
        }

        public async Task<byte[]> AgreeAsync(byte[] handle, byte[] peerPublicKey)
        {
            Prompts++;
            if (Hold != null) await Hold.Task;
            if (Cancel) throw new OperationCanceledException();
            if (Lost) throw new DeviceKeyLostException("gone");
            using var key = ECDiffieHellman.Create();
            key.ImportPkcs8PrivateKey(handle, out _);
            using var peer = P256Point.Import(peerPublicKey);
            return key.DeriveRawSecretAgreement(peer.PublicKey);
        }

        public Task DeleteAsync() { Deleted = true; return Task.CompletedTask; }
        public byte[]? ReadSession() => Session?.ToArray();
        public void WriteSession(byte[] data) => Session = data;
        public void ClearSession() => Session = null;
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("msv-device-").FullName;
    private readonly FakeKeys _keys = new();
    private readonly VaultStore _vault;
    private readonly DeviceUnlock _unlock;

    public DeviceUnlockTests()
    {
        _vault = new VaultStore(Path.Combine(_dir, "vault.msv"));
        _vault.Create(Master);
        _vault.Upsert(new ServerEntry { Name = "web", Host = "10.0.0.5" });
        _unlock = New(_vault);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private DeviceUnlock New(VaultStore vault) => new(vault, _keys, new PlainProtector(), Path.Combine(_dir, "device-unlock.json"));

    [Fact]
    public async Task Off_by_default_and_nothing_is_kept()
    {
        _unlock.Remember();
        Assert.Null(_keys.Session);
        Assert.Equal(new DeviceUnlockStatus("Fake Hello", true, false, false), await _unlock.StatusAsync());
        _vault.Lock();
        await Assert.ThrowsAsync<InvalidOperationException>(_unlock.UnlockAsync);
        Assert.False(_vault.IsUnlocked);
    }

    [Fact]
    public async Task Unlocks_after_the_lock_and_the_vault_can_be_saved_again()
    {
        await _unlock.EnableAsync();
        _vault.Lock();
        await _unlock.UnlockAsync();
        Assert.Single(_vault.List());
        _vault.Upsert(new ServerEntry { Name = "db", Host = "10.0.0.6" });
        _vault.Lock();
        _vault.Unlock(Master);
        Assert.Equal(2, _vault.List().Count);
    }

    [Fact]
    public async Task Works_after_the_app_was_restarted()
    {
        await _unlock.EnableAsync();
        var vault = new VaultStore(_vault.FilePath);
        await New(vault).UnlockAsync();
        Assert.Single(vault.List());
    }

    [Fact]
    public async Task Needs_the_master_password_once_after_a_restart_of_the_device()
    {
        await _unlock.EnableAsync();
        _vault.Lock();
        _keys.Session = null;
        var prompts = _keys.Prompts;
        Assert.Equal(new DeviceUnlockStatus("Fake Hello", true, true, false), await _unlock.StatusAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(_unlock.UnlockAsync);
        Assert.Equal(prompts, _keys.Prompts);

        _vault.Unlock(Master);
        _unlock.Remember();
        Assert.Equal(prompts, _keys.Prompts);
        _vault.Lock();
        await _unlock.UnlockAsync();
        Assert.True(_vault.IsUnlocked);
    }

    [Fact]
    public async Task The_vault_key_is_neither_on_disk_nor_readable_in_the_session()
    {
        await _unlock.EnableAsync();
        byte[] key = [];
        _vault.UseKey(k => key = k.Key.ToArray());
        Assert.Equal(-1, _keys.Session.AsSpan().IndexOf(key));
        foreach (var file in Directory.GetFiles(_dir))
        {
            Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(key));
            Assert.DoesNotContain(Convert.ToBase64String(_keys.Session!), File.ReadAllText(file));
        }
    }

    [Fact]
    public async Task Cancelling_leaves_everything_as_it_was()
    {
        _keys.Cancel = true;
        await Assert.ThrowsAsync<OperationCanceledException>(_unlock.EnableAsync);
        Assert.False((await _unlock.StatusAsync()).Enabled);

        _keys.Cancel = false;
        await _unlock.EnableAsync();
        _vault.Lock();
        _keys.Cancel = true;
        await Assert.ThrowsAsync<OperationCanceledException>(_unlock.UnlockAsync);
        Assert.False(_vault.IsUnlocked);
        Assert.True((await _unlock.StatusAsync()).Ready);
    }

    [Fact]
    public async Task Follows_a_new_master_password()
    {
        await _unlock.EnableAsync();
        _vault.ChangePassword(Master, "another-password");
        _unlock.Remember();
        _vault.Lock();
        await _unlock.UnlockAsync();
        Assert.Single(_vault.List());
    }

    [Fact]
    public async Task Refuses_when_the_master_password_was_changed_elsewhere()
    {
        await _unlock.EnableAsync();
        _vault.Lock();
        var elsewhere = new VaultStore(_vault.FilePath);
        elsewhere.Unlock(Master);
        elsewhere.ChangePassword(Master, "another-password");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(_unlock.UnlockAsync);
        Assert.Contains("another device", error.Message);
        Assert.False(_vault.IsUnlocked);
        Assert.False((await _unlock.StatusAsync()).Ready);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(70)]
    [InlineData(-1)]
    public async Task Refuses_changed_session_data(int position)
    {
        await _unlock.EnableAsync();
        _vault.Lock();
        _keys.Session![position < 0 ? ^1 : position] ^= 1;
        await Assert.ThrowsAnyAsync<Exception>(_unlock.UnlockAsync);
        Assert.False(_vault.IsUnlocked);
    }

    [Fact]
    public async Task Refuses_the_key_of_another_device()
    {
        await _unlock.EnableAsync();
        var session = _keys.Session;
        await _unlock.EnableAsync();
        _keys.Session = session;
        _vault.Lock();
        await Assert.ThrowsAsync<InvalidOperationException>(_unlock.UnlockAsync);
        Assert.False(_vault.IsUnlocked);
    }

    [Fact]
    public async Task Turning_it_off_removes_everything()
    {
        await _unlock.EnableAsync();
        await _unlock.DisableAsync();
        Assert.True(_keys.Deleted);
        Assert.Null(_keys.Session);
        Assert.False(File.Exists(Path.Combine(_dir, "device-unlock.json")));
        Assert.False((await _unlock.StatusAsync()).Enabled);
    }

    [Fact]
    public async Task A_lost_device_key_turns_it_off()
    {
        await _unlock.EnableAsync();
        _vault.Lock();
        _keys.Lost = true;
        await Assert.ThrowsAsync<DeviceKeyLostException>(_unlock.UnlockAsync);
        Assert.False((await _unlock.StatusAsync()).Enabled);
    }

    [Fact]
    public async Task Cannot_be_turned_on_while_locked_or_unavailable()
    {
        _vault.Lock();
        await Assert.ThrowsAsync<InvalidOperationException>(_unlock.EnableAsync);
        _vault.Unlock(Master);
        _keys.Available = false;
        await Assert.ThrowsAsync<InvalidOperationException>(_unlock.EnableAsync);
        Assert.Equal(0, _keys.Prompts);
    }

    [Fact]
    public async Task Asks_only_once_at_a_time()
    {
        await _unlock.EnableAsync();
        _vault.Lock();
        _keys.Hold = new TaskCompletionSource();
        var first = _unlock.UnlockAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(_unlock.UnlockAsync);
        _keys.Hold.SetResult();
        await first;
        Assert.True(_vault.IsUnlocked);
    }

    [Fact]
    public async Task A_system_without_it_offers_nothing()
    {
        var none = new DeviceUnlock(_vault, null, new PlainProtector(), Path.Combine(_dir, "none.json"));
        none.Remember();
        Assert.Equal(new DeviceUnlockStatus("", false, false, false), await none.StatusAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(none.EnableAsync);
    }
}
