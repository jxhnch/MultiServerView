using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiServerView.Core.Android;

/// <summary>An error adb or the device reported, with a text for the user. NotSent = the device was not reachable, nothing was run on it.</summary>
public sealed class AdbException(string message, bool notSent = false) : InvalidOperationException(message)
{
    public bool NotSent { get; } = notSent;
}

public sealed record AdbResult(int ExitCode, byte[] Output, string Error, bool TimedOut = false)
{
    public string Text => Encoding.UTF8.GetString(Output);
}

/// <summary>A line of "adb devices -l". State: device, unauthorized, offline, ...</summary>
public sealed record AdbDeviceInfo(string Serial, string State, string Model);

/// <summary>Runs adb with a list of arguments (never through a shell of this PC).</summary>
public interface IAdb
{
    Task StartServerAsync(CancellationToken ct = default);
    Task<AdbResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct = default);
}

/// <summary>
/// Drives the adb program of the Android SDK platform tools. It is not part of this app; like the local shells it is only looked for
/// in fixed places (and in ANDROID_HOME), never in the PATH and never at a path that comes from the vault.
/// </summary>
public sealed class Adb : IAdb
{
    private const int MaxOutputBytes = 64 * 1024 * 1024;

    public string Path { get; }

    public Adb(string path) => Path = path;

    public static Adb? Find() => Candidates().FirstOrDefault(File.Exists) is { } path ? new Adb(path) : null;

    public static Adb Require() => Find() ?? throw new AdbException(
        "adb was not found on this PC. Install the Android SDK platform tools (" +
        (OperatingSystem.IsWindows() ? "winget install Google.PlatformTools" : "package adb or android-tools") +
        ") or set ANDROID_HOME to the folder of the Android SDK.");

    private static IEnumerable<string> Candidates()
    {
        var exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        foreach (var name in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } sdk && System.IO.Path.IsPathFullyQualified(sdk))
                yield return System.IO.Path.Combine(sdk, "platform-tools", exe);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return System.IO.Path.Combine(local, "Android", "Sdk", "platform-tools", exe);
            yield return System.IO.Path.Combine(local, "Microsoft", "WinGet", "Packages", "Google.PlatformTools_Microsoft.Winget.Source_8wekyb3d8bbwe", "platform-tools", exe);
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var programs = Environment.GetFolderPath(folder);
                if (programs.Length == 0) continue;
                yield return System.IO.Path.Combine(programs, "Android", "platform-tools", exe);
                yield return System.IO.Path.Combine(programs, "Android", "android-sdk", "platform-tools", exe);
            }
        }
        else
        {
            yield return "/usr/bin/adb";
            yield return "/usr/local/bin/adb";
            yield return "/opt/android-sdk/platform-tools/adb";
            yield return System.IO.Path.Combine(home, "Android", "Sdk", "platform-tools", exe);
        }
    }

    /// <summary>
    /// Starts the background server of adb if it is not running. Its output is not redirected: the server would inherit the pipe
    /// and keep it open, and reading it would never end.
    /// </summary>
    public async Task StartServerAsync(CancellationToken ct = default)
    {
        using var process = Start(["start-server"], redirect: false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            Kill(process);
            ct.ThrowIfCancellationRequested();
            throw new AdbException("The adb server did not start in time.", notSent: true);
        }
        if (process.ExitCode != 0) throw new AdbException("The adb server could not be started.", notSent: true);
    }

    public async Task<AdbResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct = default)
    {
        using var process = Start(arguments, redirect: true);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        try
        {
            process.StandardInput.Close();
            await Task.WhenAll(CopyAsync(process.StandardOutput.BaseStream, output, limit.Token), CopyAsync(process.StandardError.BaseStream, error, limit.Token));
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            ct.ThrowIfCancellationRequested();
            return new AdbResult(-1, output.ToArray(), Encoding.UTF8.GetString(error.ToArray()), TimedOut: true);
        }
        catch
        {
            Kill(process);
            throw;
        }
        return new AdbResult(process.ExitCode, output.ToArray(), Encoding.UTF8.GetString(error.ToArray()));
    }

    private Process Start(IReadOnlyList<string> arguments, bool redirect)
    {
        var info = new ProcessStartInfo(Path)
        {
            RedirectStandardInput = redirect,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        try { return Process.Start(info) ?? throw new AdbException("adb could not be started.", notSent: true); }
        catch (System.ComponentModel.Win32Exception ex) { throw new AdbException("adb could not be started: " + ex.Message, notSent: true); }
    }

    private static async Task CopyAsync(Stream from, MemoryStream to, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            if (to.Length + n > MaxOutputBytes) throw new AdbException("The device sent too much output (more than 64 MB).");
            to.Write(buffer, 0, n);
        }
    }

    private static void Kill(Process process)
    {
        // Only this process: a server that was started along the way belongs to all programs that use adb.
        try { process.Kill(); } catch (Exception) { /* already exited */ }
    }

    // ------------------------------------------------------------------------------------------------ Devices

    public static async Task<IReadOnlyList<AdbDeviceInfo>> ListDevicesAsync(IAdb adb, CancellationToken ct = default)
    {
        await adb.StartServerAsync(ct);
        var r = await adb.RunAsync(["devices", "-l"], TimeSpan.FromSeconds(10), ct);
        if (r.ExitCode != 0) throw new AdbException(FirstLine(r.Error, "adb could not list the devices."), notSent: true);
        return ParseDevices(r.Text);
    }

    /// <summary>"R58M12ABCDE   device usb:1-1 product:x model:Pixel_8 device:y transport_id:3" after a headline.</summary>
    public static IReadOnlyList<AdbDeviceInfo> ParseDevices(string output)
    {
        var list = new List<AdbDeviceInfo>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('*') || line.StartsWith("List of devices", StringComparison.Ordinal)) continue;
            var m = Regex.Match(line, @"\A(?<serial>\S+)\s+(?<state>no permissions|\S+)(?<rest>.*)\z");
            if (!m.Success) continue;
            var model = Regex.Match(m.Groups["rest"].Value, @"\bmodel:(\S+)");
            list.Add(new AdbDeviceInfo(m.Groups["serial"].Value, m.Groups["state"].Value, model.Success ? model.Groups[1].Value.Replace('_', ' ') : ""));
        }
        return list;
    }

    /// <summary>Pairs this PC with a device (Developer options, Wireless debugging, "Pair device with pairing code").</summary>
    public static async Task PairAsync(IAdb adb, string address, string code, CancellationToken ct = default)
    {
        var target = AdbAddress.Parse(address, 0);
        if (!target.IsNetwork || !address.Trim().EndsWith(":" + target.Port, StringComparison.Ordinal))
            throw new ArgumentException("Enter the address and port of the pairing dialog, e.g. 192.168.1.20:37123.");
        code = (code ?? "").Trim();
        if (!Regex.IsMatch(code, @"\A[0-9]{6}\z")) throw new ArgumentException("The pairing code has 6 digits.");
        await adb.StartServerAsync(ct);
        var r = await adb.RunAsync(["pair", target.Serial, code], TimeSpan.FromSeconds(30), ct);
        if (r.TimedOut) throw new AdbException("The device did not answer. Is the pairing dialog still open?");
        // older versions of adb report a failure with exit code 0
        if (r.ExitCode != 0 || !r.Text.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
            throw new AdbException("Pairing failed: " + FirstLine(r.Error + "\n" + r.Text, "wrong code or address.") + " The code and the port change every time the dialog is opened.");
    }

    internal static string FirstLine(string text, string fallback)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('*')) ?? fallback;
        foreach (var prefix in new[] { "error: ", "adb: error: ", "adb: ", "Error: " })
            if (line.StartsWith(prefix, StringComparison.Ordinal)) { line = line[prefix.Length..]; break; }
        return line;
    }
}
