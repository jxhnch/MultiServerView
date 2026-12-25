namespace MultiServerView.Core.Web;

/// <summary>What somebody types into the address bar of the integrated browser.</summary>
public static class WebAddress
{
    /// <summary>Only http and https pages can be opened (no file:, javascript:, ...). Without a scheme, https is used.</summary>
    public static bool TryNormalize(string? typed, out string address)
    {
        address = "";
        var text = UrlResolver.Repair(typed);
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return false;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) return false;
        address = uri.AbsoluteUri;
        return true;
    }

    /// <summary>
    /// The full address when the typed one is a page of the device itself. Such an address needs no search for the right port, and
    /// behind a jump host none is possible. A name without scheme and port means the device.
    /// </summary>
    public static bool TryOnDevice(string? typed, WebTarget device, out string address)
    {
        address = "";
        if (!TryNormalize(typed, out var normalized) || !UrlResolver.TrySplit(typed, out var parts)) return false;
        var page = new Uri(normalized);
        var target = WebTarget.Parse(normalized, 0);
        if (!string.Equals(target.Host, device.Host, StringComparison.OrdinalIgnoreCase)) return false;
        var sameScheme = parts.Scheme.Length == 0 || parts.Scheme == device.Scheme;
        var samePort = parts.Port == 0 ? parts.Scheme.Length == 0 || target.Port == device.Port : parts.Port == device.Port;
        if (!sameScheme || !samePort) return false;
        address = device.Origin + target.StartPath + page.Fragment;
        return true;
    }
}
