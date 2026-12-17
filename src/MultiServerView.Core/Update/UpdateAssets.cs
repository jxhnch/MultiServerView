using System.Runtime.InteropServices;

namespace MultiServerView.Core.Update;

public static class UpdateAssets
{
    public static bool WindowsSetup(string name) =>
        name.Contains("Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public static Func<string, bool> MacApp()
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var suffix = $"-macos-{arch}.zip";
        return name => name.StartsWith("MultiServerView-", StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal);
    }

    public static Func<string, bool> AppImage() =>
        name => name.StartsWith("MultiServerView-", StringComparison.Ordinal) && name.EndsWith("-linux-x64.AppImage", StringComparison.Ordinal);

    public static Func<string, bool> Deb() =>
        name => name.StartsWith("MultiServerView-", StringComparison.Ordinal) && name.EndsWith("-linux-x64.deb", StringComparison.Ordinal);

    public static Func<string, bool> Rpm() =>
        name => name.StartsWith("MultiServerView-", StringComparison.Ordinal) && name.EndsWith("-linux-x64.rpm", StringComparison.Ordinal);

    public static Func<string, bool> Pacman() =>
        name => name.StartsWith("multiserverview-bin-", StringComparison.Ordinal) && name.EndsWith(".pkg.tar.zst", StringComparison.Ordinal);
}
