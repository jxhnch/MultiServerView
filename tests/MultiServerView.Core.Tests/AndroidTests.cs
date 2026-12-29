using System.Text;
using MultiServerView.Core;
using MultiServerView.Core.Android;
using MultiServerView.Core.Net;
using Xunit;

namespace MultiServerView.Core.Tests;

/// <summary>Answers like adb and remembers the command lines.</summary>
internal sealed class FakeAdb(Func<string, AdbResult> answer) : IAdb
{
    public List<string[]> Calls { get; } = new();
    public Task StartServerAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<AdbResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct = default)
    {
        Calls.Add(arguments.ToArray());
        return Task.FromResult(answer(string.Join(' ', arguments)));
    }

    public static AdbResult Ok(string text = "") => new(0, Encoding.UTF8.GetBytes(text), "");
    public static AdbResult Fail(string error, int code = 1) => new(code, [], error);
}

public sealed class AdbFactAttribute : FactAttribute
{
    public AdbFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MSV_ADB_TEST_SERIAL"))) Skip = "Needs an Android device or emulator, see docs/development.md.";
    }
}

public class AndroidTests
{
    [Theory]
    [InlineData("R58M12ABCDE", 0, "R58M12ABCDE", false)]
    [InlineData("emulator-5554", 0, "emulator-5554", false)]
    [InlineData("0123456789", 0, "0123456789", false)] // digits only: still a serial number, not an IP address
    [InlineData("192.168.1.20", 0, "192.168.1.20:5555", true)]
    [InlineData("192.168.1.20", 41234, "192.168.1.20:41234", true)]
    [InlineData("192.168.1.20:37123", 0, "192.168.1.20:37123", true)]
    [InlineData("pixel.lan", 5555, "pixel.lan:5555", true)]
    [InlineData("fe80::1", 5555, "[fe80::1]:5555", true)]
    [InlineData("[fe80::1]:4000", 0, "[fe80::1]:4000", true)]
    [InlineData("adb-R58M-abc._adb-tls-connect._tcp", 0, "adb-R58M-abc._adb-tls-connect._tcp", false)]
    public void Address_becomes_the_serial_adb_uses(string host, int port, string serial, bool network)
    {
        var a = AdbAddress.Parse(host, port);
        Assert.Equal(serial, a.Serial);
        Assert.Equal(network, a.IsNetwork);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-s")]
    [InlineData("--help")]
    [InlineData("abc def")]
    [InlineData("abc\"def")]
    [InlineData("abc;reboot")]
    [InlineData("abc\n")]
    [InlineData("a:b:c")]
    [InlineData("192.168.1.20:0")]
    [InlineData("192.168.1.20:99999")]
    public void Address_that_could_be_an_option_or_a_command_is_refused(string host)
    {
        if (host == "abc\n") { Assert.Equal("abc", AdbAddress.Parse(host, 0).Serial); return; } // white space around it is removed
        Assert.Throws<ArgumentException>(() => AdbAddress.Parse(host, 0));
    }

    [Fact]
    public void Device_list_is_read()
    {
        var list = Adb.ParseDevices("* daemon started successfully\r\nList of devices attached\r\nR58M12ABCDE            device usb:1-1 product:shiba model:Pixel_8 device:shiba transport_id:3\r\n192.168.1.5:5555       offline transport_id:4\r\nX1    unauthorized usb:2\r\n\r\n");
        Assert.Equal([new("R58M12ABCDE", "device", "Pixel 8"), new("192.168.1.5:5555", "offline", ""), new("X1", "unauthorized", "")], list);
    }

    [Fact]
    public void Quote_survives_quotes_and_commands()
    {
        Assert.Equal("'a b'", AndroidDevice.Quote("a b"));
        Assert.Equal("'it'\\''s $(reboot)'", AndroidDevice.Quote("it's $(reboot)"));
        Assert.Throws<ArgumentException>(() => AndroidDevice.Quote("a\0b"));
    }

    [Theory]
    [InlineData("hello world", "input text 'hello world'")]
    [InlineData("a'; reboot; '", "input text 'a'\\''; reboot; '\\'''")]
    [InlineData("user\tpw\n", "input text 'user' && input keyevent 61 && input text 'pw' && input keyevent 66")]
    [InlineData("100%sure", "input text '100' && input text '%' && input text 'sure'")]
    [InlineData("50% off", "input text '50% off'")]
    public void Typing_is_quoted(string text, string command) => Assert.Equal(command, AndroidDevice.TypeCommand(text));

    [Theory]
    [InlineData("")]
    [InlineData("Grüße")]
    [InlineData("a\u001bb")]
    public void Typing_refuses_what_adb_cannot_type(string text) => Assert.Throws<ArgumentException>(() => AndroidDevice.TypeCommand(text));

    [Fact]
    public void Keys_have_names()
    {
        Assert.Equal("input keyevent KEYCODE_BACK && input keyevent KEYCODE_APP_SWITCH && input keyevent KEYCODE_CAMERA && input keyevent 66", AndroidDevice.KeyCommand("back recents KEYCODE_CAMERA 66"));
        Assert.Throws<ArgumentException>(() => AndroidDevice.KeyCommand("back;reboot"));
        Assert.Throws<ArgumentException>(() => AndroidDevice.KeyCommand(" "));
    }

    [Theory]
    [InlineData("com.android.settings", true)]
    [InlineData("android", true)]
    [InlineData("com.x;reboot", false)]
    [InlineData("-3", false)]
    [InlineData("com.x\n", false)]
    [InlineData("", false)]
    public void Package_names_are_checked(string name, bool ok)
    {
        if (ok) Assert.Equal(name, AndroidDevice.Package(name));
        else Assert.Throws<ArgumentException>(() => AndroidDevice.Package(name));
    }

    [Fact]
    public void Ui_lists_labels_and_controls_but_no_passwords()
    {
        const string xml = """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
            <node text="" class="android.widget.FrameLayout" content-desc="" clickable="false" enabled="true" bounds="[0,0][1080,2400]">
            <node text="Wi&#10;Fi &#1;" resource-id="android:id/title" class="android.widget.TextView" content-desc="" clickable="true" enabled="true" bounds="[100,200][300,260]" />
            <node text="geheim" class="android.widget.EditText" content-desc="" password="true" clickable="true" focused="true" enabled="true" bounds="[0,300][200,400]" />
            <node text="hidden" class="android.widget.TextView" content-desc="" enabled="true" bounds="[0,0][0,0]" />
            <node text="" class="android.widget.Switch" content-desc="Mode" checkable="true" checked="true" enabled="false" bounds="[10,10][20,20]" />
            </node></hierarchy>
            """;
        var ui = AndroidDevice.ParseUi(xml, 10);
        Assert.False(ui.Truncated);
        Assert.Equal(3, ui.Elements.Count);
        Assert.Equal((200, 230, "TextView", "clickable"), (ui.Elements[0].X, ui.Elements[0].Y, ui.Elements[0].Type, ui.Elements[0].State));
        Assert.Null(ui.Elements[1].Text);
        Assert.Contains("password", ui.Elements[1].State);
        Assert.Equal("checked, disabled", ui.Elements[2].State);
        Assert.True(AndroidDevice.ParseUi(xml, 1).Truncated);
        Assert.Throws<AdbException>(() => AndroidDevice.ParseUi("<?xml version='1.0'?><!DOCTYPE a [<!ENTITY b SYSTEM 'file:///etc/passwd'>]><a>&b;</a>", 10));
    }

    [Fact]
    public void Screenshot_is_found_behind_a_warning()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 4, 56, 0, 0, 9, 96, 8, 6];
        var shot = AndroidDevice.ParseScreenshot([.. Encoding.ASCII.GetBytes("[Warning] Multiple displays were found\n"), .. png]);
        Assert.Equal((1080, 2400), (shot!.Width, shot.Height));
        Assert.Equal(png, shot.Png);
        Assert.Null(AndroidDevice.ParseScreenshot([]));
        Assert.Null(AndroidDevice.ParseScreenshot(png[..12]));
    }

    [Fact]
    public void Info_prefers_the_size_in_use()
    {
        var i = AndroidDevice.ParseInfo("ro.product.manufacturer=Google\nro.product.model=Pixel 8\nro.build.version.release=16\nro.build.version.sdk=36\nPhysical size: 1080x2400\nOverride size: 720x1600\nPhysical density: 420\n  level: 87\n  mWakefulness=Awake\n  topResumedActivity=ActivityRecord{abc u0 com.android.settings/.Settings t12}\n");
        Assert.Equal(("Pixel 8", "720x1600", "420", "87", "Awake", "com.android.settings/.Settings"), (i.Model, i.ScreenSize, i.ScreenDensity, i.BatteryPercent, i.Wakefulness, i.CurrentActivity));
    }

    [Theory]
    [InlineData("/sdcard/Download/a.txt", "a.txt")]
    [InlineData("/sdcard/DCIM/", "DCIM")]
    [InlineData("/sdcard/..", null)]
    [InlineData("/", null)]
    [InlineData("sdcard/a", null)]
    [InlineData("/sdcard/a\\..\\b", null)]
    [InlineData("/sdcard/a:b", null)]
    public void Pulled_files_stay_in_the_chosen_folder(string remote, string? name)
    {
        if (name != null) Assert.Equal(name, AndroidDevice.LocalName(remote));
        else Assert.Throws<ArgumentException>(() => AndroidDevice.LocalName(remote));
    }

    [Theory]
    [InlineData("error: device 'X1' not found", true)]
    [InlineData("adb: device offline", true)]
    [InlineData("error: no devices/emulators found", true)]
    [InlineData("/system/bin/sh: foo: not found", false)]
    [InlineData("error: closed", false)] // the command may have run: it must not be repeated
    public void Only_a_missing_device_counts_as_not_sent(string error, bool unreachable) => Assert.Equal(unreachable, AndroidDevice.IsUnreachable(error));

    private static HostKeyTrust NoSsh(string host, int port, string fingerprint) => throw new InvalidOperationException("no SSH expected");

    [Fact]
    public async Task Usb_device_is_not_connected_over_the_network()
    {
        var adb = new FakeAdb(_ => FakeAdb.Ok("device\n"));
        using var c = await AdbConnection.OpenAsync(adb, new ServerEntry { Protocol = Protocol.Android, Host = "X1" }, null, NoSsh);
        Assert.Equal("X1", c.Device.Serial);
        Assert.Equal(["-s X1 get-state"], adb.Calls.Select(a => string.Join(' ', a)));
    }

    [Fact]
    public async Task Network_device_is_connected_first_and_a_refusal_is_explained()
    {
        var server = new ServerEntry { Protocol = Protocol.Android, Host = "10.0.0.9", Port = 5555 };
        var adb = new FakeAdb(line => FakeAdb.Ok(line.StartsWith("connect") ? "connected to 10.0.0.9:5555\n" : "device\n"));
        using (var c = await AdbConnection.OpenAsync(adb, server, null, NoSsh)) Assert.True(c.IsAlive);
        Assert.Equal(["connect", "10.0.0.9:5555"], adb.Calls[0]);

        var refused = new FakeAdb(_ => FakeAdb.Ok("failed to connect to 10.0.0.9:5555\n")); // exit code 0 on purpose
        Assert.True((await Assert.ThrowsAsync<AdbException>(() => AdbConnection.OpenAsync(refused, server, null, NoSsh))).NotSent);

        var unauthorized = new FakeAdb(line => line.StartsWith("connect") ? FakeAdb.Ok("already connected to 10.0.0.9:5555") : FakeAdb.Fail("error: device unauthorized."));
        Assert.Contains("Allow USB debugging", (await Assert.ThrowsAsync<AdbException>(() => AdbConnection.OpenAsync(unauthorized, server, null, NoSsh))).Message);
    }

    [Fact]
    public async Task Usb_device_behind_a_jump_host_is_refused() =>
        await Assert.ThrowsAsync<AdbException>(() => AdbConnection.OpenAsync(new FakeAdb(_ => FakeAdb.Ok()), new ServerEntry { Protocol = Protocol.Android, Host = "X1", JumpHostId = "j" }, null, NoSsh));

    [Fact]
    public async Task Commands_go_to_the_device_as_one_argument()
    {
        var adb = new FakeAdb(_ => FakeAdb.Fail("sh: boom", 7));
        var r = await new AndroidDevice(adb, "X1").ShellAsync("-l; echo \"a b\"", TimeSpan.FromSeconds(1));
        Assert.Equal(7, r.ExitCode);
        Assert.Equal(["-s", "X1", "shell", "-T", "-n", "--", "-l; echo \"a b\""], adb.Calls[0]);
    }

    [Fact]
    public async Task Pairing_needs_a_port_and_six_digits()
    {
        var adb = new FakeAdb(_ => FakeAdb.Ok("Successfully paired to 10.0.0.9:37123 [guid=adb-x]\n"));
        await Assert.ThrowsAsync<ArgumentException>(() => Adb.PairAsync(adb, "10.0.0.9", "123456"));
        await Assert.ThrowsAsync<ArgumentException>(() => Adb.PairAsync(adb, "10.0.0.9:37123", "12345"));
        Assert.Empty(adb.Calls);
        await Adb.PairAsync(adb, " 10.0.0.9:37123 ", "123456");
        Assert.Equal(["pair", "10.0.0.9:37123", "123456"], adb.Calls[0]);
        await Assert.ThrowsAsync<AdbException>(() => Adb.PairAsync(new FakeAdb(_ => FakeAdb.Ok("Failed: Wrong password")), "10.0.0.9:37123", "123456"));
    }

    [Fact]
    public void Android_hosts_are_off_for_AI_tools_and_use_USB_by_default()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<ServerEntry>("{\"protocol\":\"android\",\"host\":\"X1\"}", Json.Options)!;
        Assert.Equal(Protocol.Android, s.Protocol);
        Assert.False(s.AiAccess);
        Assert.Equal(0, ServerEntry.DefaultPort(Protocol.Android));
        Assert.Null(Reachability.TargetOf(s));
        Assert.Equal(("10.0.0.9", 5555), Reachability.TargetOf(new ServerEntry { Protocol = Protocol.Android, Host = "10.0.0.9" }));
    }

    /// <summary>Only with MSV_ADB_TEST_SERIAL (an emulator that may be operated, e.g. emulator-5554).</summary>
    [AdbFact]
    public async Task Real_device()
    {
        var serial = Environment.GetEnvironmentVariable("MSV_ADB_TEST_SERIAL")!;
        var server = new ServerEntry { Protocol = Protocol.Android, Host = serial, Port = 0 };
        using var c = await AdbConnection.OpenAsync(Adb.Require(), server, null, NoSsh);
        var d = c.Device;

        var r = await d.ShellAsync("echo out; echo 'a  \"b\" ü'; echo err >&2; exit 3", TimeSpan.FromSeconds(10));
        Assert.Equal((3, "out\na  \"b\" ü\n", "err\n"), (r.ExitCode, r.Text.Replace("\r", ""), r.Error.Replace("\r", "")));
        Assert.True((await d.ShellAsync("sleep 20", TimeSpan.FromSeconds(1))).TimedOut);
        Assert.NotEqual("", (await d.InfoAsync()).AndroidVersion);
        await d.KeysAsync("wakeup home");
        // Android brings back the last page of an app: start from a clean state (the search of the settings is an app of its own)
        await d.StopAppAsync("com.android.settings");
        await d.StopAppAsync("com.google.android.settings.intelligence");
        await d.OpenAppAsync("com.android.settings");
        await Task.Delay(2500);
        Assert.Contains("com.android.settings", (await d.InfoAsync()).CurrentActivity);
        var shot = await d.ScreenshotAsync();
        Assert.True(shot.Width > 0 && shot.Png.Length > 1000);
        Assert.Contains((await d.UiAsync(500)).Elements, e => e.Text != null);
        Assert.Contains("com.android.settings", await d.AppsAsync(system: true));
        Assert.NotEqual("", await d.LogcatAsync(20, "info", "", ""));
        await d.StopAppAsync("com.android.settings");
        await Assert.ThrowsAsync<AdbException>(() => d.OpenAppAsync("com.example.missing"));

        var dir = Directory.CreateTempSubdirectory("msv-adb-").FullName;
        try
        {
            var local = Path.Combine(dir, "ä b.txt");
            await File.WriteAllTextAsync(local, "hello");
            await d.PushAsync(local, "/data/local/tmp/msv-test.txt");
            await d.PullAsync("/data/local/tmp/msv-test.txt", Path.Combine(dir, "back.txt"));
            Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(dir, "back.txt")));
            await d.ShellAsync("rm /data/local/tmp/msv-test.txt", TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<AdbException>(() => d.PullAsync("/data/local/tmp/msv-missing", Path.Combine(dir, "x")));
        }
        finally { Directory.Delete(dir, true); }

        using var shell = new AdbTerminalSession(server, NoSsh, null);
        var output = new StringBuilder();
        var closed = new TaskCompletionSource();
        shell.Data += b => { lock (output) output.Append(Encoding.UTF8.GetString(b)); };
        shell.Closed += _ => closed.TrySetResult();
        await shell.ConnectAsync(100, 30);
        shell.Write("echo MSV-$((40+2))\r"u8.ToArray());
        for (var i = 0; i < 50; i++) { lock (output) if (output.ToString().Contains("MSV-42")) break; await Task.Delay(100); }
        lock (output) Assert.Contains("MSV-42", output.ToString());
        shell.Write("exit\r"u8.ToArray());
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
