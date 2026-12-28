using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MultiServerView.Core.Android;

/// <summary>
/// How adb names a device. Over the network that is "address:port" (port above 0), over USB and for emulators it is the serial
/// number (port 0). Everything that reaches the adb command line goes through the check here.
/// </summary>
public sealed record AdbAddress(string Host, int Port)
{
    /// <summary>The port adb uses after "adb tcpip"; taken when an IP address has no port.</summary>
    public const int DefaultNetworkPort = 5555;

    private static readonly Regex Safe = new(@"\A[A-Za-z0-9][A-Za-z0-9._\-]*\z", RegexOptions.CultureInvariant);

    public bool IsNetwork => Port > 0;

    /// <summary>The name for "adb -s".</summary>
    public string Serial => !IsNetwork ? Host : Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public static AdbAddress Parse(string host, int port)
    {
        var text = (host ?? "").Trim();
        if (port is < 0 or > 65535) throw new ArgumentException("The port must be between 0 and 65535 (0 = USB).");

        // "address:port" as "adb devices" shows it; the port in the text wins
        var withPort = Regex.Match(text, @"\A(?:\[(?<v6>[^\]]+)\]|(?<name>[^:\[\]]+)):(?<port>\d{1,5})\z", RegexOptions.CultureInvariant);
        if (withPort.Success)
        {
            text = withPort.Groups["v6"].Success ? withPort.Groups["v6"].Value : withPort.Groups["name"].Value;
            port = int.Parse(withPort.Groups["port"].Value);
            if (port is <= 0 or > 65535) throw new ArgumentException("The port must be between 1 and 65535.");
        }
        text = text.Trim('[', ']');

        if (text.Contains(':'))
        {
            if (!IPAddress.TryParse(text, out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6 || text.Contains('%'))
                throw new ArgumentException("This is not a valid address or serial number of an Android device.");
            return new AdbAddress(v6.ToString(), port > 0 ? port : DefaultNetworkPort);
        }
        if (!Safe.IsMatch(text)) throw new ArgumentException("This is not a valid address or serial number of an Android device.");

        // A serial number can consist of digits only, so only the dotted form counts as an IP address.
        if (port == 0 && text.Count(c => c == '.') == 3 && IPAddress.TryParse(text, out _)) port = DefaultNetworkPort;
        return new AdbAddress(text, port);
    }
}
