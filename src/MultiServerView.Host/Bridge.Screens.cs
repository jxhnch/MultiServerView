using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using MultiServerView.Core;
using MultiServerView.Core.Net;
using MultiServerView.Core.Web;

namespace MultiServerView.Host;

public sealed partial class Bridge
{
    private async Task<object?> ScreensAsync(string method, JsonElement p)
    {
        switch (method)
        {
            case "vnc.open":
            {
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                var hid = _history.Begin(server, "vnc");
                ServerEntry target;
                try
                {
                    target = await TunnelFor(Opt(p, "sessionId").Length > 0 ? Opt(p, "sessionId") : server.Id, server);
                    _history.End(hid, true);
                }
                catch (Exception ex)
                {
                    _history.End(hid, false, Friendly(ex));
                    throw;
                }
                var url = _vncProxy.Register(target.Host, target.Port > 0 ? target.Port : 5900);
                return new { url, username = server.Username, password = server.Password };
            }
            case "vnc.close":
                CloseTunnel(Str(p, "sessionId"));
                return null;
            case "web.open":
            {
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                var sessionId = Opt(p, "sessionId").Length > 0 ? Opt(p, "sessionId") : server.Id;
                // Trying the address takes a moment. If the tab is closed or reloaded meanwhile, this attempt must not open anything.
                var attempt = new object();
                _webOpening[sessionId] = attempt;
                var correction = await CorrectWebAddress(server);
                if (!_webOpening.TryGetValue(sessionId, out var current) || current != attempt) return new { native = false, url = "", address = "", origin = "", correction };
                var target = WebTarget.Parse(server);
                var hid = _history.Begin(server, "web");
                try
                {
                    var effective = await TunnelFor(sessionId, server);
                    if (_platform.Browser is { } browser)
                    {
                        // A real browser: the page is opened as it is. Behind a jump host its address is the local end of the tunnel.
                        var place = effective == server ? target : target with { Host = effective.Host, Port = effective.Port };
                        var page = new BrowserPage(place.Origin + place.StartPath, place.Origin, server.Id, server.Username, server.Password,
                            fingerprint => CheckHost("web/" + target.Host, target.Port, fingerprint),
                            $"The certificate of {target.Host} is different from the one saved earlier. This can mean that someone sits between you and the device. If you changed the certificate on purpose, remove the entry \"web/{target.Host}:{target.Port}\" on the Known hosts page and open the page again.");
                        browser.Open(sessionId, page, Bounds(p));
                        _history.End(hid, true);
                        return new { native = true, url = page.Url, address = page.Url, origin = page.Origin, correction };
                    }
                    // behind a jump host the tunnel's local port replaces the real port
                    var frameUrl = _web.Open(sessionId, target, effective == server ? target.Host : effective.Host, effective == server ? target.Port : effective.Port, server.Username, server.Password);
                    _history.End(hid, true);
                    return new { native = false, url = frameUrl, address = target.Origin + target.StartPath, origin = target.Origin, correction };
                }
                catch (Exception ex)
                {
                    _history.End(hid, false, Friendly(ex));
                    throw;
                }
            }
            case "web.layout":
                _platform.Browser?.Layout(Str(p, "sessionId"), Bounds(p), Bool(p, "visible"));
                return null;
            case "web.command":
            {
                var command = Str(p, "command");
                var url = Opt(p, "url");
                if (command == "go") url = await UrlResolver.FindAsync(url) ?? url;
                _platform.Browser?.Command(Str(p, "sessionId"), command, url);
                return null;
            }
            case "web.navigate":
            {
                // The proxy frame has no browser of its own to command: the UI keeps the history and asks for the address of each page.
                var sessionId = Str(p, "sessionId");
                var text = Str(p, "url");
                var device = _web.Device(sessionId) ?? throw new KeyNotFoundException("The web page is not open.");
                if (Bool(p, "typed"))
                    text = WebAddress.TryOnDevice(text, device, out var own) ? own : await UrlResolver.FindAsync(text) ?? text;
                if (!WebAddress.TryNormalize(text, out var address)) throw new ArgumentException("This is not a valid http or https address.");
                return new { url = _web.Navigate(sessionId, address) ?? "", address };
            }
            case "web.openExternal":
            {
                // Pages of the device go through the proxy with a fresh, short-lived, single-use entry URL (never a static token).
                // Other sites are opened directly, http and https only.
                var sessionId = Str(p, "sessionId");
                var device = _web.Device(sessionId) ?? throw new KeyNotFoundException("The web page is not open.");
                if (!WebAddress.TryNormalize(Opt(p, "url"), out var page)) page = device.Origin + device.StartPath;
                var external = _web.Navigate(sessionId, page) ?? page;
                using var launched = Process.Start(new ProcessStartInfo(external) { UseShellExecute = true });
                return null;
            }
            case "web.close":
                _webOpening.TryRemove(Str(p, "sessionId"), out _);
                _platform.Browser?.Close(Str(p, "sessionId"));
                _web.Close(Str(p, "sessionId"));
                CloseTunnel(Str(p, "sessionId"));
                return null;
            case "rdp.open":
            {
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                var sessionId = Str(p, "sessionId");
                var hid = _history.Begin(server, "rdp");
                try
                {
                    var effective = await TunnelFor(sessionId, server);
                    _rdp.Open(sessionId, effective, Bounds(p));
                    _history.End(hid, true);
                }
                catch (Exception ex)
                {
                    CloseTunnel(sessionId);
                    _history.End(hid, false, Friendly(ex));
                    throw;
                }
                return null;
            }
            case "rdp.web":
            {
                // RDP drawn by the UI itself (IronRDP in a canvas): the UI gets a one-time WebSocket address of the local proxy.
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                var sessionId = Str(p, "sessionId");
                var hid = _history.Begin(server, "rdp");
                try
                {
                    var effective = await TunnelFor(sessionId, server);
                    var proxy = _rdpWeb ??= new RdpWebProxy(CheckHost);
                    var rdpPort = server.Port > 0 ? server.Port : 3389;
                    var credssp = await proxy.CheckServerAsync(effective.Host, effective.Port > 0 ? effective.Port : 3389, server.Host, rdpPort);
                    var url = proxy.Register(effective.Host, effective.Port > 0 ? effective.Port : 3389, server.Host, rdpPort);
                    var user = server.Username ?? "";
                    var domain = "";
                    var slash = user.IndexOf((char)92);
                    if (slash > 0) { domain = user[..slash]; user = user[(slash + 1)..]; }
                    _history.End(hid, true);
                    return new { url, host = server.Host, username = user, domain, password = server.Password ?? "", credssp, keyboardLayout = await KeyboardLayout.DetectAsync() };
                }
                catch (Exception ex)
                {
                    CloseTunnel(sessionId);
                    _history.End(hid, false, Friendly(ex));
                    throw;
                }
            }
            case "rdp.layout":
            {
                var hasCutout = p.TryGetProperty("cutout", out var cutout) && cutout.ValueKind == JsonValueKind.Object;
                _rdp.Layout(Str(p, "sessionId"), Bounds(p), Bool(p, "visible"), hasCutout ? Bounds(cutout) : default, hasCutout ? Math.Clamp(Int(cutout, "radius", 0), 0, 100) : 0);
                return null;
            }
            case "rdp.fullscreen":
                _rdp.FullScreen(Str(p, "sessionId"));
                return null;
            case "rdp.keys":
                _rdp.SendKeys(Str(p, "sessionId"), Str(p, "combo"));
                return null;
            case "rdp.type":
            {
                var text = Str(p, "text");
                if (text.Length > RdpKeys.MaxTextLength) throw new InvalidOperationException($"The clipboard has more than {RdpKeys.MaxTextLength} characters. That is too much to type.");
                return new { skipped = await _rdp.TypeTextAsync(Str(p, "sessionId"), text) };
            }
            case "rdp.close":
                _rdp.Close(Str(p, "sessionId"));
                CloseTunnel(Str(p, "sessionId"));
                return null;
            case "rdp.suspend":
                _rdp.SetSuspended(Bool(p, "suspended"));
                _platform.Browser?.SetSuspended(Bool(p, "suspended"));
                return null;
            case "rdp.external":
            {
                // Fallback: the RDP client of the system (mstsc, xfreerdp, ...). You enter the credentials there yourself.
                var server = _vault.FindResolved(Str(p, "serverId")) ?? throw new KeyNotFoundException("Server not found.");
                _platform.OpenExternalRdp(server);
                return null;
            }
            default:
                throw UnknownMethod(method);
        }
    }

    /// <summary>
    /// The address of a web host does not need to be exact: the app tries which scheme and port really answer, and saves that.
    /// Hosts behind a jump host cannot be tried from here. Changes <paramref name="server"/> and returns the new address for a
    /// message, or "" when nothing was changed.
    /// </summary>
    private async Task<string> CorrectWebAddress(ServerEntry server)
    {
        if (server.JumpHostId.Length > 0) return "";
        // the usual port in the port field means "nothing chosen"
        var chosenPort = server.Port == ServerEntry.DefaultPort(Protocol.Web) ? 0 : server.Port;
        var found = await UrlResolver.FindAsync(server.Host, chosenPort);
        if (found == null) return "";
        var target = WebTarget.Parse(found, 0);
        string before;
        try
        {
            var old = WebTarget.Parse(server);
            before = old.Origin + old.StartPath;
        }
        catch (ArgumentException) { before = ""; }

        var changed = before != target.Origin + target.StartPath;
        // Also a right guess is saved, always with scheme AND port: from then on only the scheme on that port can be corrected,
        // so a device that is down for a moment never makes the host jump to another port (and https never becomes http).
        var exact = UrlResolver.Exact(found);
        if (exact != server.Host)
        {
            var stored = _vault.Find(server.Id);
            if (stored != null)
            {
                stored.Host = exact;
                stored.Port = target.Port;
                _vault.Upsert(stored);
                _emit(new { @event = "vault.changed" });
            }
            server.Host = exact;
            server.Port = target.Port;
        }
        return changed ? target.Origin : "";
    }

    private static Rectangle Bounds(JsonElement p) =>
        new(Int(p, "x", 0), Int(p, "y", 0), Math.Max(Int(p, "w", 640), 1), Math.Max(Int(p, "h", 480), 1));
}
