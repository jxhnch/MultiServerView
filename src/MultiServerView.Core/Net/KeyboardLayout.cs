using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MultiServerView.Core;

/// <summary>
/// The keyboard layout of this computer as a Windows layout id (0x807 = Swiss German). RDP sends key positions, not characters:
/// without the right id the server reads them as a US keyboard. 0 = unknown, the server then uses its own default.
/// </summary>
public static class KeyboardLayout
{
    private static readonly Dictionary<string, int> MacNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Swiss German"] = 0x807, ["Swiss French"] = 0x100C, ["German"] = 0x407, ["Austrian"] = 0x407,
        ["U.S."] = 0x409, ["ABC"] = 0x409, ["USInternational-PC"] = 0x20409, ["British"] = 0x809, ["British-PC"] = 0x809,
        ["French"] = 0x40C, ["French-PC"] = 0x40C, ["Belgian"] = 0x80C, ["Italian"] = 0x410, ["Italian - Pro"] = 0x410,
        ["Spanish"] = 0x40A, ["Spanish - ISO"] = 0x40A, ["Portuguese"] = 0x816, ["Brazilian - Pro"] = 0x416, ["Dutch"] = 0x413,
        ["Swedish"] = 0x41D, ["Swedish - Pro"] = 0x41D, ["Norwegian"] = 0x414, ["Danish"] = 0x406, ["Finnish"] = 0x40B,
        ["Polish Pro"] = 0x415, ["Czech"] = 0x405,
    };

    private static readonly Dictionary<string, int> XkbNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ch"] = 0x807, ["de"] = 0x407, ["at"] = 0x407, ["us"] = 0x409, ["gb"] = 0x809, ["fr"] = 0x40C, ["be"] = 0x80C,
        ["it"] = 0x410, ["es"] = 0x40A, ["pt"] = 0x816, ["br"] = 0x416, ["nl"] = 0x413, ["se"] = 0x41D, ["no"] = 0x414,
        ["dk"] = 0x406, ["fi"] = 0x40B, ["pl"] = 0x415, ["cz"] = 0x405,
    };

    public static async Task<int> DetectAsync(CancellationToken ct = default)
    {
        if (OperatingSystem.IsMacOS())
            return FromMacDefaults(await ReadAsync("/usr/bin/defaults", new[] { "read", "com.apple.HIToolbox", "AppleSelectedInputSources" }, ct));
        if (OperatingSystem.IsLinux())
            return FromSetxkbmap(await ReadAsync("/usr/bin/setxkbmap", new[] { "-query" }, ct));
        if (OperatingSystem.IsWindows())
            return CultureInfo.CurrentCulture.KeyboardLayoutId & 0xFFFF;
        return 0;
    }

    public static int FromMacDefaults(string output)
    {
        var match = Regex.Match(output, "\"?KeyboardLayout Name\"?\\s*=\\s*(?:\"([^\"]+)\"|([^;\\s]+))\\s*;");
        var name = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return MacNames.GetValueOrDefault(name);
    }

    public static int FromSetxkbmap(string output)
    {
        string First(string field) => Regex.Match(output, $@"^{field}:[ \t]*([^,\s]*)", RegexOptions.Multiline).Groups[1].Value;
        var layout = First("layout");
        return layout == "ch" && First("variant").StartsWith("fr", StringComparison.Ordinal) ? 0x100C : XkbNames.GetValueOrDefault(layout);
    }

    private static async Task<string> ReadAsync(string file, string[] args, CancellationToken ct)
    {
        if (!File.Exists(file)) return "";
        try
        {
            var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            if (process == null) return "";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await error;
                return output;
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                return "";
            }
        }
        catch (Exception)
        {
            return "";
        }
    }
}
