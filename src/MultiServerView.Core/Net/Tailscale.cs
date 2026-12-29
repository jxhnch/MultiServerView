using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MultiServerView.Core.Net;

/// <summary>What the Tailscale client on this computer is doing.</summary>
/// <param name="State">One of the constants of <see cref="Tailscale"/>.</param>
/// <param name="OfflineRouter">Name of the device that leads to the asked address but is offline, otherwise empty.</param>
public sealed record TailscaleStatus(string State, string OfflineRouter = "");

/// <summary>
/// Many hosts are only reachable through Tailscale. On Windows and macOS its service waits for the tray app: without the app
/// (autostart off, app closed) there is no tunnel and every connection just times out. This finds that out and starts it.
/// </summary>
public static class Tailscale
{
    public const string Missing = "missing", NotStarted = "notStarted", Off = "off", Login = "login", Starting = "starting", Running = "running";

    public static bool CanStart(string state) => state == Off || (state == NotStarted && !OperatingSystem.IsLinux());

    public static async Task<TailscaleStatus> StatusAsync(string host = "", CancellationToken ct = default)
    {
        var cli = FindCli();
        if (cli == null) return new TailscaleStatus(Missing);
        var (_, output, _) = await RunAsync(cli, new[] { "status", "--json" }, TimeSpan.FromSeconds(5), ct);
        return Parse(output, host);
    }

    /// <summary>Starts the client or switches it on and waits until the tunnel is up. Returns the state it ended in.</summary>
    public static async Task<TailscaleStatus> StartAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var cli = FindCli() ?? throw new InvalidOperationException("Tailscale is not installed on this computer.");
        var status = await StatusAsync(ct: ct);
        if (status.State == NotStarted) LaunchApp(cli);

        var switchedOn = false;
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (status.State is Running or Login) return status;
            if (status.State == Off && !switchedOn)
            {
                switchedOn = true;
                var (code, _, error) = await RunAsync(cli, new[] { "up" }, timeout, ct);
                if (code != 0) throw new InvalidOperationException("Tailscale could not be switched on: " + (error.Trim() is { Length: > 0 } e ? e : "no answer") + ".");
            }
            if (watch.Elapsed > timeout) return status;
            await Task.Delay(500, ct);
            status = await StatusAsync(ct: ct);
        }
    }

    public static TailscaleStatus Parse(string json, string host = "")
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var state = root.TryGetProperty("BackendState", out var b) ? b.GetString() : null;
            return state switch
            {
                "Running" => new TailscaleStatus(Running, OfflineRouterFor(root, host)),
                "Starting" => new TailscaleStatus(Starting),
                "Stopped" => new TailscaleStatus(Off),
                "NeedsLogin" or "NeedsMachineAuth" => new TailscaleStatus(Login),
                _ => new TailscaleStatus(NotStarted),
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new TailscaleStatus(NotStarted);
        }
    }

    private static string OfflineRouterFor(JsonElement root, string host)
    {
        if (!IPAddress.TryParse(host, out var address) || !root.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object) return "";
        var offline = "";
        foreach (var peer in peers.EnumerateObject().Select(p => p.Value))
        {
            if (!Leads(peer, address)) continue;
            if (peer.TryGetProperty("Online", out var online) && online.ValueKind == JsonValueKind.True) return "";
            offline = peer.TryGetProperty("HostName", out var name) ? name.GetString() ?? "" : "";
        }
        return offline;
    }

    private static bool Leads(JsonElement peer, IPAddress address) =>
        peer.TryGetProperty("AllowedIPs", out var routes) && routes.ValueKind == JsonValueKind.Array
        && routes.EnumerateArray().Any(r => IPNetwork.TryParse(r.GetString(), out var net) && net.PrefixLength > 0 && net.Contains(address));

    /// <summary>Only the fixed install locations, never the PATH.</summary>
    private static string? FindCli()
    {
        string[] places = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe") }
            : OperatingSystem.IsMacOS()
                ? new[] { "/Applications/Tailscale.app/Contents/MacOS/Tailscale", "/usr/local/bin/tailscale", "/opt/homebrew/bin/tailscale" }
                : new[] { "/usr/bin/tailscale", "/usr/local/bin/tailscale" };
        return places.FirstOrDefault(File.Exists);
    }

    private static void LaunchApp(string cli)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(cli)!, "tailscale-ipn.exe")) { UseShellExecute = true })?.Dispose();
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-a", "Tailscale" }, UseShellExecute = false })?.Dispose();
            else
                throw new InvalidOperationException("The Tailscale service is not running. Start it with: sudo systemctl start tailscaled");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Tailscale could not be started: " + ex.Message, ex);
        }
    }

    private static async Task<(int Code, string Output, string Error)> RunAsync(string file, string[] args, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        // the macOS app binary only behaves as the command line tool when told so
        if (OperatingSystem.IsMacOS()) info.Environment["TAILSCALE_BE_CLI"] = "1";
        try
        {
            using var process = Process.Start(info);
            if (process == null) return (-1, "", "");
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var error = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return (process.ExitCode, await output, await error);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                ct.ThrowIfCancellationRequested();
                return (-1, "", "it did not answer in time");
            }
        }
        catch (Win32Exception ex) { return (-1, "", ex.Message); }
    }
}
