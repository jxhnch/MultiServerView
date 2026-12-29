using System.Diagnostics;
using MultiServerView.Core.Update;
using MultiServerView.Host;

namespace MultiServerView.Linux;

internal sealed class SelfUpdater
{
    private enum Kind { None, MacApp, AppImage, Deb, Rpm, Pacman }

    private static readonly HttpClient Http = CreateClient();

    private readonly Kind _kind;
    private readonly string _target = "";
    private readonly Func<string, bool> _close;
    private int _installing;

    public SelfUpdater(Func<string, bool> window)
    {
        _close = window;
        (_kind, _target) = Detect();
    }

    public bool CanUpdate => _kind != Kind.None;

    public Func<string, bool>? Asset => _kind switch
    {
        Kind.MacApp => UpdateAssets.MacApp(),
        Kind.AppImage => UpdateAssets.AppImage(),
        Kind.Deb => UpdateAssets.Deb(),
        Kind.Rpm => UpdateAssets.Rpm(),
        Kind.Pacman => UpdateAssets.Pacman(),
        _ => null
    };

    public string Hint => _kind switch
    {
        Kind.Deb or Kind.Rpm or Kind.Pacman => "Your system will ask for your administrator password once.",
        _ => ""
    };

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiServerView-Updater");
        return http;
    }

    private static (Kind, string) Detect()
    {
        if (OperatingSystem.IsMacOS())
        {
            var dir = AppContext.BaseDirectory.TrimEnd('/');
            while (!string.IsNullOrEmpty(dir) && !dir.EndsWith(".app", StringComparison.Ordinal))
                dir = Path.GetDirectoryName(dir) ?? "";
            return !string.IsNullOrEmpty(dir) && Writable(Path.GetDirectoryName(dir)!) ? (Kind.MacApp, dir) : (Kind.None, "");
        }

        var image = Environment.GetEnvironmentVariable("APPIMAGE");
        if (!string.IsNullOrEmpty(image) && File.Exists(image) && Writable(Path.GetDirectoryName(image)!)) return (Kind.AppImage, image);

        if (AppContext.BaseDirectory.StartsWith("/opt/multiserverview", StringComparison.Ordinal) && Which("pkexec") != null)
        {
            const string main = "/opt/multiserverview/multiserverview";
            if (Which("dpkg") != null && Succeeds("dpkg", "-S", main)) return (Kind.Deb, "");
            if (Which("rpm") != null && Succeeds("rpm", "-qf", main)) return (Kind.Rpm, "");
            if (Which("pacman") != null && Succeeds("pacman", "-Qo", main)) return (Kind.Pacman, "");
        }
        return (Kind.None, "");
    }

    private static bool Writable(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, ".msv-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? Which(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries).Concat(new[] { "/usr/sbin", "/sbin" }))
        {
            var candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static bool Succeeds(string exe, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(Which(exe) ?? exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info)!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit(5000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    public async Task InstallAsync(string url, string version, string? expectedSha256)
    {
        if (_kind == Kind.None) throw new InvalidOperationException("This copy cannot update itself. Download the new version from the releases page.");
        var safeVersion = UpdateChecker.SanitizeVersionForFileName(version);
        if (Interlocked.Exchange(ref _installing, 1) != 0) throw new InvalidOperationException("An update download is already in progress.");

        var work = Path.Combine(Path.GetTempPath(), "msv-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var keepWork = false;
        try
        {
            switch (_kind)
            {
                case Kind.MacApp:
                    await InstallMacAsync(url, safeVersion, expectedSha256 ?? "", work);
                    keepWork = true;
                    break;
                case Kind.AppImage:
                    await InstallAppImageAsync(url, expectedSha256 ?? "", work);
                    keepWork = true;
                    break;
                default:
                    await InstallPackageAsync(url, safeVersion, expectedSha256 ?? "", work);
                    keepWork = true;
                    break;
            }
            _close("close");
        }
        finally
        {
            Interlocked.Exchange(ref _installing, 0);
            if (!keepWork) TryDelete(work);
        }
    }

    private async Task InstallMacAsync(string url, string version, string sha, string work)
    {
        var zip = Path.Combine(work, "MultiServerView-" + version + ".zip");
        await UpdateDownloader.DownloadVerifiedAsync(Http, url, sha, zip);

        var parent = Path.GetDirectoryName(_target)!;
        var staging = Path.Combine(parent, ".msv-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            Run("/usr/bin/ditto", "-x", "-k", zip, staging);
            var fresh = Path.Combine(staging, "MultiServerView.app");
            if (!Directory.Exists(fresh)) throw new InvalidOperationException("The update package does not contain the app.");
            Run("/usr/bin/xattr", "-dr", "com.apple.quarantine", fresh);
            Run("/usr/bin/codesign", "--force", "--deep", "--sign", "-", fresh);
            Run("/usr/bin/codesign", "--verify", "--deep", "--strict", fresh);
            Relaunch($"""
                while kill -0 "$1" 2>/dev/null; do sleep 0.3; done
                rm -rf "$2.previous"
                if mv "$2" "$2.previous" && mv "$3" "$2"; then
                  rm -rf "$2.previous"
                elif [ -e "$2.previous" ] && [ ! -e "$2" ]; then
                  mv "$2.previous" "$2"
                fi
                rm -rf "$4" "$5"
                open "$2"
                """, _target, fresh, staging, work);
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    private async Task InstallAppImageAsync(string url, string sha, string work)
    {
        var fresh = _target + ".update";
        await UpdateDownloader.DownloadVerifiedAsync(Http, url, sha, fresh);
        File.SetUnixFileMode(fresh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Relaunch("""
            while kill -0 "$1" 2>/dev/null; do sleep 0.3; done
            mv -f "$3" "$2"
            rm -rf "$4"
            env -u APPIMAGE -u APPDIR -u ARGV0 -u OWD "$2" >/dev/null 2>&1 &
            """, _target, fresh, work);
    }

    private async Task InstallPackageAsync(string url, string version, string sha, string work)
    {
        var extension = _kind switch { Kind.Deb => ".deb", Kind.Rpm => ".rpm", _ => ".pkg.tar.zst" };
        var file = Path.Combine(work, "multiserverview-" + version + extension);
        await UpdateDownloader.DownloadVerifiedAsync(Http, url, sha, file);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        string[] command = _kind switch
        {
            Kind.Deb => new[] { "apt-get", "install", "-y", file },
            Kind.Rpm when Which("dnf") != null => new[] { "dnf", "install", "-y", file },
            Kind.Rpm => new[] { "rpm", "-U", "--replacepkgs", file },
            _ => new[] { "pacman", "-U", "--noconfirm", file }
        };
        var info = new ProcessStartInfo(Which("pkexec")!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var part in command) info.ArgumentList.Add(part);
        using var process = Process.Start(info)!;
        var output = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            throw new InvalidOperationException("The installation took too long and was stopped.");
        }
        if (process.ExitCode is 126 or 127)
            throw new InvalidOperationException("The installation was cancelled or not authorized. Nothing was changed.");
        if (process.ExitCode != 0)
        {
            var text = (await output).Trim();
            throw new InvalidOperationException("The installation failed: " + (text.Length > 300 ? text[^300..] : text));
        }
        Relaunch("""
            while kill -0 "$1" 2>/dev/null; do sleep 0.3; done
            rm -rf "$2"
            /opt/multiserverview/multiserverview >/dev/null 2>&1 &
            """, work);
    }

    private static void Relaunch(string script, params string[] arguments)
    {
        var info = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(script);
        info.ArgumentList.Add("msv-update");
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        foreach (var a in arguments) info.ArgumentList.Add(a);
        Process.Start(info);
    }

    private static void Run(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} failed: {error.GetAwaiter().GetResult().Trim()}");
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
