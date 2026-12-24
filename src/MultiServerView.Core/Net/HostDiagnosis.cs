namespace MultiServerView.Core.Net;

/// <summary>Why a host does not answer, in words a person can act on.</summary>
/// <param name="State">"up", "closed", "down" or "unknown" (cannot be checked from here).</param>
/// <param name="CanStartTailscale">Offer a button that starts Tailscale.</param>
public sealed record HostDiagnosis(string State, string Message, string Hint, bool CanStartTailscale)
{
    public static async Task<HostDiagnosis> RunAsync(ServerEntry server, TimeSpan timeout, CancellationToken ct = default)
    {
        if (Reachability.TargetOf(server) is not { } target) return new HostDiagnosis("unknown", "", "", false);
        var state = await Reachability.ProbeAsync(target.Host, target.Port, timeout, ct);
        var tailscale = state == Reachability.Down ? await Tailscale.StatusAsync(target.Host, ct) : new TailscaleStatus(Tailscale.Missing);
        return Explain(state, target.Host, target.Port, server.Protocol, tailscale);
    }

    public static HostDiagnosis Explain(string state, string host, int port, Protocol protocol, TailscaleStatus tailscale)
    {
        if (state == Reachability.Up) return new HostDiagnosis(state, "", "", false);
        if (state == Reachability.Closed)
            return new HostDiagnosis(state, $"{host} is on, but nothing answers on port {port}.",
                protocol == Protocol.Rdp ? "Remote desktop is not running there. On Linux check the xrdp service, on Windows switch on Remote Desktop." : "Check the port and whether the service is running there.",
                false);

        var hint = tailscale.State switch
        {
            Tailscale.NotStarted => "Tailscale is not started on this computer. If you reach this host through Tailscale, start it.",
            Tailscale.Off => "Tailscale is switched off on this computer. If you reach this host through Tailscale, switch it on.",
            Tailscale.Login => "Tailscale is waiting for you to sign in. Open Tailscale and sign in, then try again.",
            Tailscale.Starting => "Tailscale is still starting. Try again in a moment.",
            Tailscale.Running when tailscale.OfflineRouter.Length > 0 => $"The Tailscale device \"{tailscale.OfflineRouter}\" that leads to this network is offline.",
            _ => "Check that the machine is on, and the address, the VPN and the firewall.",
        };
        return new HostDiagnosis(state, $"{host} does not answer on port {port}.", hint, Tailscale.CanStart(tailscale.State));
    }
}
