using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiServerView.Core.Android;

public sealed record AndroidInfo(string Manufacturer, string Model, string AndroidVersion, string SdkLevel, string SecurityPatch,
    string ScreenSize, string ScreenDensity, string BatteryPercent, string Wakefulness, string CurrentActivity);

public sealed record AndroidScreenshot(byte[] Png, int Width, int Height);

/// <summary>Something on the screen that has a label or can be operated. X and Y are its middle, in screen pixels.</summary>
public sealed record AndroidUiElement(int X, int Y, string Type, string? Text, string? Description, string? Id, string? State, int[] Bounds);

public sealed record AndroidUi(IReadOnlyList<AndroidUiElement> Elements, bool Truncated);

/// <summary>
/// What can be done with a connected device through adb. "adb shell" hands one line to the shell of the device, so every value is
/// either checked against a strict pattern or put into quotes here.
/// </summary>
public sealed class AndroidDevice(IAdb adb, string serial)
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(20);
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public string Serial { get; } = serial;

    // ------------------------------------------------------------------------------------------------ Shell

    /// <summary>Puts a value into single quotes for the shell of the device.</summary>
    public static string Quote(string value)
    {
        if (value.Contains('\0')) throw new ArgumentException("The text contains an invalid character.");
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    /// <summary>Runs a command line on the device. A failing command is a normal result, only a missing device throws.</summary>
    public Task<AdbResult> ShellAsync(string command, TimeSpan timeout, CancellationToken ct = default) =>
        RunAsync(["shell", "-T", "-n", "--", command], timeout, ct);

    private async Task<AdbResult> RunAsync(string[] arguments, TimeSpan timeout, CancellationToken ct)
    {
        var r = await adb.RunAsync(["-s", Serial, .. arguments], timeout, ct);
        if (r.ExitCode != 0 && !r.TimedOut && r.Output.Length == 0 && IsUnreachable(r.Error))
            throw new AdbException("The device is not reachable: " + Adb.FirstLine(r.Error, "no answer") + ".", notSent: true);
        return r;
    }

    /// <summary>adb itself says that it has no such device (nothing was run).</summary>
    public static bool IsUnreachable(string error) =>
        Regex.IsMatch(error.TrimStart(), @"\A(error|adb): (device( '[^']*')? (not found|offline|unauthorized)|no devices/emulators found)", RegexOptions.CultureInvariant);

    private async Task<string> ShellOkAsync(string command, CancellationToken ct, TimeSpan? timeout = null)
    {
        var r = await ShellAsync(command, timeout ?? Short, ct);
        if (r.TimedOut) throw new AdbException("The device did not answer in time.");
        if (r.ExitCode != 0) throw new AdbException(Adb.FirstLine(r.Error + "\n" + r.Text, $"The device reported error {r.ExitCode}."));
        return r.Text;
    }

    // ------------------------------------------------------------------------------------------------ Looking

    public async Task<AndroidInfo> InfoAsync(CancellationToken ct = default)
    {
        const string script =
            "for p in ro.product.manufacturer ro.product.model ro.build.version.release ro.build.version.sdk ro.build.version.security_patch; do echo \"$p=$(getprop $p)\"; done; " +
            "wm size; wm density; dumpsys battery | grep -m1 ' level:'; dumpsys power | grep -m1 'mWakefulness='; " +
            "dumpsys activity activities | grep -m1 -E 'topResumedActivity|mResumedActivity'; true";
        return ParseInfo(await ShellOkAsync(script, ct));
    }

    public static AndroidInfo ParseInfo(string text)
    {
        string Get(string pattern) => Regex.Match(text, pattern, RegexOptions.Multiline | RegexOptions.CultureInvariant) is { Success: true } m ? m.Groups[1].Value.Trim() : "";
        string First(params string[] patterns) => patterns.Select(Get).FirstOrDefault(v => v.Length > 0) ?? "";
        return new AndroidInfo(
            Get(@"^ro\.product\.manufacturer=(.*)$"), Get(@"^ro\.product\.model=(.*)$"), Get(@"^ro\.build\.version\.release=(.*)$"),
            Get(@"^ro\.build\.version\.sdk=(.*)$"), Get(@"^ro\.build\.version\.security_patch=(.*)$"),
            First(@"^Override size: (\S+)", @"^Physical size: (\S+)"), First(@"^Override density: (\d+)", @"^Physical density: (\d+)"),
            Get(@"^\s*level: (\d+)"), Get(@"mWakefulness=(\w+)"), Get(@"ResumedActivity.*?\s([\w.]+/[\w.$]+)"));
    }

    public async Task<AndroidScreenshot> ScreenshotAsync(CancellationToken ct = default)
    {
        var r = await RunAsync(["exec-out", "screencap", "-p"], TimeSpan.FromSeconds(30), ct);
        if (r.TimedOut) throw new AdbException("The device did not send a screenshot in time.");
        return ParseScreenshot(r.Output) ?? throw new AdbException("The device did not send a screenshot: " + Adb.FirstLine(r.Error, "empty answer") + ".");
    }

    /// <summary>Finds the picture in the output (devices with several displays print a warning in front of it).</summary>
    public static AndroidScreenshot? ParseScreenshot(byte[] output)
    {
        var at = output.AsSpan().IndexOf(PngSignature);
        if (at < 0 || output.Length < at + 24) return null;
        var png = output[at..];
        return new AndroidScreenshot(png, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
    }

    public async Task<AndroidUi> UiAsync(int max, CancellationToken ct = default)
    {
        var file = "/data/local/tmp/msv-ui-" + Guid.NewGuid().ToString("N") + ".xml";
        // uiautomator reports problems only as text, the exit code is always 0
        var text = await ShellOkAsync($"m=$(uiautomator dump {file} 2>&1); if [ -s {file} ]; then cat {file}; else echo \"$m\"; fi; rm -f {file}", ct, TimeSpan.FromSeconds(40));
        var start = text.IndexOf("<?xml", StringComparison.Ordinal);
        if (start < 0) throw new AdbException("The device could not describe the screen: " + Adb.FirstLine(text, "no answer") + " Use a screenshot instead (this happens while something is moving on the screen).");
        return ParseUi(text[start..], max);
    }

    public static AndroidUi ParseUi(string xml, int max)
    {
        XDocument doc;
        try
        {
            // names of apps can contain characters that are not allowed in XML; a DTD is never read
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { CheckCharacters = false, DtdProcessing = DtdProcessing.Prohibit });
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex) { throw new AdbException("The description of the screen could not be read: " + ex.Message); }

        var list = new List<AndroidUiElement>();
        foreach (var node in doc.Descendants("node"))
        {
            string A(string name) => node.Attribute(name)?.Value ?? "";
            bool Is(string name) => A(name) == "true";
            string? OrNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

            var b = Regex.Match(A("bounds"), @"\A\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]\z");
            if (!b.Success) continue;
            var box = Enumerable.Range(1, 4).Select(i => int.TryParse(b.Groups[i].Value, out var v) ? v : 0).ToArray();
            if (box[2] <= box[0] || box[3] <= box[1]) continue;

            var type = A("class").Split('.')[^1];
            var editable = type.EndsWith("EditText", StringComparison.Ordinal);
            var password = Is("password");
            var text = password ? null : OrNull(A("text"));
            var description = OrNull(A("content-desc"));
            if (text == null && description == null && !password && !editable && !Is("clickable") && !Is("long-clickable") && !Is("checkable") && !Is("scrollable")) continue;

            var state = new List<string>();
            if (Is("clickable")) state.Add("clickable");
            if (Is("long-clickable")) state.Add("long-clickable");
            if (Is("scrollable")) state.Add("scrollable");
            if (editable) state.Add("editable");
            if (password) state.Add("password");
            if (Is("checkable")) state.Add(Is("checked") ? "checked" : "unchecked");
            if (Is("selected")) state.Add("selected");
            if (Is("focused")) state.Add("focused");
            if (A("enabled") == "false") state.Add("disabled");

            if (list.Count >= max) return new AndroidUi(list, true);
            list.Add(new AndroidUiElement((box[0] + box[2]) / 2, (box[1] + box[3]) / 2, type, text, description, OrNull(A("resource-id")),
                state.Count > 0 ? string.Join(", ", state) : null, box));
        }
        return new AndroidUi(list, false);
    }

    public async Task<string> LogcatAsync(int lines, string level, string package, string contains, CancellationToken ct = default)
    {
        level = level.Length == 0 ? "V" : level[..1].ToUpperInvariant();
        if (!"VDIWEF".Contains(level)) throw new ArgumentException("level must be verbose, debug, info, warning, error or fatal.");
        // with a text filter more lines are looked at than returned
        var take = contains.Length > 0 ? 20_000 : lines;
        var command = $"logcat -d -v threadtime -t {take} '*:{level}'";
        if (package.Length > 0)
            command = $"p=$(pidof {Package(package)} | cut -d' ' -f1); if [ -z \"$p\" ]; then echo 'The app is not running.' >&2; exit 1; fi; logcat -d -v threadtime -t {take} --pid=$p '*:{level}'";
        var text = await ShellOkAsync(command, ct, TimeSpan.FromSeconds(40));
        if (contains.Length == 0) return text;
        return string.Join('\n', text.Split('\n').Where(l => l.Contains(contains, StringComparison.OrdinalIgnoreCase)).TakeLast(lines));
    }

    public async Task<IReadOnlyList<string>> AppsAsync(bool system, CancellationToken ct = default) =>
        (await ShellOkAsync("pm list packages" + (system ? "" : " -3"), ct)).Split('\n').Select(l => l.Trim())
        .Where(l => l.StartsWith("package:", StringComparison.Ordinal)).Select(l => l["package:".Length..]).Order(StringComparer.Ordinal).ToList();

    // ------------------------------------------------------------------------------------------------ Operating

    public Task TapAsync(int x, int y, int holdMs, CancellationToken ct = default)
    {
        Point(x, y);
        return ShellOkAsync(holdMs > 0 ? $"input swipe {x} {y} {x} {y} {Math.Clamp(holdMs, 1, 10_000)}" : $"input tap {x} {y}", ct);
    }

    public Task SwipeAsync(int fromX, int fromY, int toX, int toY, int durationMs, CancellationToken ct = default)
    {
        Point(fromX, fromY);
        Point(toX, toY);
        return ShellOkAsync($"input swipe {fromX} {fromY} {toX} {toY} {Math.Clamp(durationMs, 50, 10_000)}", ct);
    }

    private static void Point(int x, int y)
    {
        if (x is < 0 or > 20_000 || y is < 0 or > 20_000) throw new ArgumentException("The coordinates are outside of the screen.");
    }

    public Task TypeAsync(string text, CancellationToken ct = default) => ShellOkAsync(TypeCommand(text), ct, TimeSpan.FromSeconds(60));

    /// <summary>
    /// The command that types a text. "input text" only knows the characters of a US keyboard and turns %s into a space, so a
    /// literal %s is typed in two parts; Enter and Tab are keys.
    /// </summary>
    public static string TypeCommand(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.Length is 0 or > 4000) throw new ArgumentException("The text must have between 1 and 4000 characters.");
        if (text.Any(c => c is not ('\n' or '\t') and (< ' ' or > '~')))
            throw new ArgumentException("adb can only type the characters of a US keyboard (no umlauts, accents or emoji).");
        var commands = new List<string>();
        foreach (Match part in Regex.Matches(text, @"\n|\t|(?:(?!%s)[^\n\t])+|%"))
            commands.Add(part.Value switch { "\n" => "input keyevent 66", "\t" => "input keyevent 61", _ => "input text " + Quote(part.Value) });
        return string.Join(" && ", commands);
    }

    private static readonly Dictionary<string, string> KeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["recents"] = "APP_SWITCH", ["esc"] = "ESCAPE", ["backspace"] = "DEL", ["delete"] = "FORWARD_DEL", ["up"] = "DPAD_UP", ["down"] = "DPAD_DOWN",
        ["left"] = "DPAD_LEFT", ["right"] = "DPAD_RIGHT", ["center"] = "DPAD_CENTER", ["pageup"] = "PAGE_UP", ["pagedown"] = "PAGE_DOWN", ["play_pause"] = "MEDIA_PLAY_PAUSE"
    };

    public Task KeysAsync(string keys, CancellationToken ct = default) => ShellOkAsync(KeyCommand(keys), ct, TimeSpan.FromSeconds(60));

    /// <summary>"back", "home enter", "KEYCODE_CAMERA" or a number.</summary>
    public static string KeyCommand(string keys)
    {
        var parts = keys.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 50) throw new ArgumentException("Give between 1 and 50 keys.");
        return string.Join(" && ", parts.Select(raw =>
        {
            if (Regex.IsMatch(raw, @"\A\d{1,3}\z")) return "input keyevent " + raw;
            var name = KeyNames.GetValueOrDefault(raw, raw).ToUpperInvariant();
            if (name.StartsWith("KEYCODE_", StringComparison.Ordinal)) name = name["KEYCODE_".Length..];
            if (!Regex.IsMatch(name, @"\A[A-Z0-9_]{1,40}\z")) throw new ArgumentException($"Unknown key \"{raw}\".");
            return "input keyevent KEYCODE_" + name;
        }));
    }

    public async Task OpenAppAsync(string package, CancellationToken ct = default)
    {
        var name = Package(package);
        var found = await ShellOkAsync($"cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER {name}", ct);
        var activity = found.Split('\n').Select(l => l.Trim()).LastOrDefault(l => Regex.IsMatch(l, @"\A[\w.]+/[\w.$]+\z"));
        if (activity == null || !activity.StartsWith(name + "/", StringComparison.Ordinal)) throw new AdbException($"{name} is not installed or cannot be opened from the launcher.");
        await StartAsync($"am start -n {Quote(activity)}", ct);
    }

    public Task OpenUrlAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new ArgumentException("Only http and https addresses can be opened.");
        return StartAsync($"am start -a android.intent.action.VIEW -d {Quote(uri.AbsoluteUri)}", ct);
    }

    private async Task StartAsync(string command, CancellationToken ct)
    {
        // depending on the version "am" reports errors only as text
        var text = await ShellOkAsync(command + " 2>&1", ct);
        if (text.Split('\n').FirstOrDefault(l => l.StartsWith("Error", StringComparison.Ordinal)) is { } error) throw new AdbException(error.Trim());
    }

    public Task StopAppAsync(string package, CancellationToken ct = default) => ShellOkAsync("am force-stop " + Package(package), ct);

    public static string Package(string name) => Regex.IsMatch(name, @"\A[A-Za-z]\w*(\.\w+)*\z", RegexOptions.ECMAScript)
        ? name : throw new ArgumentException($"\"{name}\" is not the name of an app package (like com.android.settings).");

    // ------------------------------------------------------------------------------------------------ Apps and files

    public async Task InstallAsync(string apk, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(apk);
        if (!full.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) throw new ArgumentException("Give the path of an existing .apk file.");
        await TransferAsync(["install", "-r", full], "The app could not be installed", ct);
    }

    public Task UninstallAsync(string package, CancellationToken ct = default) => TransferAsync(["uninstall", Package(package)], "The app could not be removed", ct);

    public Task PushAsync(string local, string remote, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(local);
        if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("The file does not exist on this PC.");
        return TransferAsync(["push", full, DevicePath(remote)], "The file could not be copied", ct);
    }

    public Task PullAsync(string remote, string target, CancellationToken ct = default) =>
        TransferAsync(["pull", DevicePath(remote), Path.GetFullPath(target)], "The file could not be copied", ct);

    /// <summary>The name a file of the device gets on this PC.</summary>
    public static string LocalName(string remote)
    {
        var name = DevicePath(remote).TrimEnd('/').Split('/')[^1];
        if (name.Length == 0 || name.IndexOfAny(['\\', ':', .. Path.GetInvalidFileNameChars()]) >= 0) throw new ArgumentException("This file name cannot be used on this PC.");
        return name;
    }

    private static string DevicePath(string path)
    {
        if (!path.StartsWith('/') || path.Contains('\0') || path.Split('/').Contains("..")) throw new ArgumentException("Give an absolute path on the device, like /sdcard/Download/file.txt.");
        return path;
    }

    private async Task TransferAsync(string[] arguments, string problem, CancellationToken ct)
    {
        var r = await RunAsync(arguments, TimeSpan.FromMinutes(10), ct);
        if (r.TimedOut) throw new AdbException(problem + " (timeout).");
        var failure = (r.Error + "\n" + r.Text).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains("Failure", StringComparison.Ordinal) || l.Contains("error:", StringComparison.OrdinalIgnoreCase));
        if (r.ExitCode != 0 || failure != null) throw new AdbException($"{problem}: {failure ?? Adb.FirstLine(r.Error + "\n" + r.Text, "unknown error")}");
    }
}
