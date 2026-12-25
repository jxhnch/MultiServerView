using System.Runtime.InteropServices;
using System.Text;
using MultiServerView.Core.Net;

namespace MultiServerView.App.Rdp;

/// <summary>Turns text into key presses of the keyboard layout of this PC (the RDP control announces the same layout to the server).</summary>
internal static class KeyboardText
{
    /// <summary>null = this layout has no key for the character.</summary>
    public static IReadOnlyList<RdpKeyEvent>? Keys(char c) => Keys(c, GetKeyboardLayout(0));

    internal static IReadOnlyList<RdpKeyEvent>? Keys(char c, IntPtr layout)
    {
        if (c == '\n') return RdpKeys.Press(RdpKey.Enter);
        if (c == '\t') return RdpKeys.Press(RdpKey.Tab);

        var mapped = VkKeyScanEx(c, layout);
        if (mapped == -1) return null;
        var vk = (uint)(mapped & 0xFF);
        var modifiers = mapped >> 8 & 0xFF;
        var scan = (int)MapVirtualKeyEx(vk, 0, layout);
        if (scan == 0 || modifiers > 7) return null;

        var keys = new List<RdpKey>();
        if ((modifiers & 1) != 0) keys.Add(RdpKey.Shift);
        if ((modifiers & 6) == 6) keys.Add(RdpKey.AltGr);
        else if ((modifiers & 6) != 0) return null;
        keys.Add(new RdpKey(scan));

        var events = RdpKeys.Press(keys.ToArray());
        return IsDeadKey(vk, (uint)scan, modifiers, layout) ? events.Concat(RdpKeys.Press(RdpKey.Space)).ToList() : events;
    }

    private static bool IsDeadKey(uint vk, uint scan, int modifiers, IntPtr layout)
    {
        var state = new byte[256];
        if ((modifiers & 1) != 0) state[0x10] = 0x80;
        if ((modifiers & 2) != 0) state[0x11] = 0x80;
        if ((modifiers & 4) != 0) state[0x12] = 0x80;
        const uint keepKeyboardState = 4;
        return ToUnicodeEx(vk, scan, state, new StringBuilder(8), 8, keepKeyboardState, layout) < 0;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "VkKeyScanExW")]
    private static extern short VkKeyScanEx(char c, IntPtr layout);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder text, int size, uint flags, IntPtr layout);
}
