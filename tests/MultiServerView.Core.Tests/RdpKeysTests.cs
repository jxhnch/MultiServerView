using MultiServerView.Core.Net;
using Xunit;

namespace MultiServerView.Core.Tests;

public class RdpKeysTests
{
    [Fact]
    public void Ctrl_alt_del_presses_in_order_and_releases_in_reverse()
    {
        var events = RdpKeys.Combo("cad");
        Assert.Equal(new[] { 0x1D, 0x38, 0x53, 0x53, 0x38, 0x1D }, events.Select(e => e.Key.ScanCode));
        Assert.Equal(new[] { false, false, false, true, true, true }, events.Select(e => e.Up));
        Assert.True(events[2].Key.Extended);
    }

    [Theory]
    [InlineData("cad")]
    [InlineData("taskmgr")]
    [InlineData("win")]
    [InlineData("win+r")]
    [InlineData("win+e")]
    [InlineData("win+d")]
    [InlineData("win+l")]
    [InlineData("alt+tab")]
    [InlineData("alt+f4")]
    public void Every_menu_entry_releases_all_its_keys_and_fits_into_one_call(string id)
    {
        var events = RdpKeys.Combo(id);
        Assert.InRange(events.Count, 2, RdpKeys.MaxEvents);
        Assert.Equal(events.Where(e => !e.Up).Select(e => e.Key).OrderBy(k => k.ScanCode), events.Where(e => e.Up).Select(e => e.Key).OrderBy(k => k.ScanCode));
    }

    [Fact]
    public void Key_data_has_the_layout_of_a_windows_key_message()
    {
        Assert.Equal(0x01530001, new RdpKeyEvent(new RdpKey(0x53, true), false).KeyData);
        Assert.Equal(unchecked((int)0xC01D0001), new RdpKeyEvent(RdpKey.Ctrl, true).KeyData);
        Assert.Equal(0x203E0001, RdpKeys.Combo("alt+f4")[1].KeyData);
    }

    [Fact]
    public void An_unknown_combination_is_refused() => Assert.Throws<ArgumentException>(() => RdpKeys.Combo("format c:"));
}
