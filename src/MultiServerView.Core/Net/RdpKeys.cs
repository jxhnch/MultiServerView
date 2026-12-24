namespace MultiServerView.Core.Net;

public readonly record struct RdpKey(int ScanCode, bool Extended = false)
{
    public static readonly RdpKey Ctrl = new(0x1D);
    public static readonly RdpKey Shift = new(0x2A);
    public static readonly RdpKey Alt = new(0x38);
    public static readonly RdpKey AltGr = new(0x38, true);
    public static readonly RdpKey Win = new(0x5B, true);
    public static readonly RdpKey Enter = new(0x1C);
    public static readonly RdpKey Tab = new(0x0F);
    public static readonly RdpKey Space = new(0x39);
}

public readonly record struct RdpKeyEvent(RdpKey Key, bool Up, bool AltHeld = false)
{
    /// <summary>The lParam of WM_KEYDOWN / WM_KEYUP, the format the Windows RDP control expects.</summary>
    public int KeyData =>
        1 | (Key.ScanCode & 0xFF) << 16 | (Key.Extended ? 1 << 24 : 0) | (AltHeld ? 1 << 29 : 0) | (Up ? unchecked((int)0xC0000000) : 0);
}

/// <summary>Key combinations of the "Remote" menu for the Windows RDP control (the other systems send them from the UI).</summary>
public static class RdpKeys
{
    /// <summary>The control refuses more key events than this in one call.</summary>
    public const int MaxEvents = 20;

    public const int MaxTextLength = 4096;

    private static readonly Dictionary<string, RdpKey[]> Combos = new()
    {
        ["cad"] = new[] { RdpKey.Ctrl, RdpKey.Alt, new RdpKey(0x53, true) },
        ["taskmgr"] = new[] { RdpKey.Ctrl, RdpKey.Shift, new RdpKey(0x01) },
        ["win"] = new[] { RdpKey.Win },
        ["win+r"] = new[] { RdpKey.Win, new RdpKey(0x13) },
        ["win+e"] = new[] { RdpKey.Win, new RdpKey(0x12) },
        ["win+d"] = new[] { RdpKey.Win, new RdpKey(0x20) },
        ["win+l"] = new[] { RdpKey.Win, new RdpKey(0x26) },
        ["alt+tab"] = new[] { RdpKey.Alt, RdpKey.Tab },
        ["alt+f4"] = new[] { RdpKey.Alt, new RdpKey(0x3E) }
    };

    public static IReadOnlyList<RdpKeyEvent> Combo(string id) =>
        Combos.TryGetValue(id, out var keys) ? Press(keys) : throw new ArgumentException("Unknown key combination.");

    /// <summary>Presses the keys in order and releases them in reverse order.</summary>
    public static IReadOnlyList<RdpKeyEvent> Press(params RdpKey[] keys)
    {
        var alt = keys.Contains(RdpKey.Alt) && !keys.Contains(RdpKey.Ctrl);
        return keys.Select(k => new RdpKeyEvent(k, false, alt))
            .Concat(keys.Reverse().Select(k => new RdpKeyEvent(k, true, alt && k != RdpKey.Alt)))
            .ToList();
    }
}
