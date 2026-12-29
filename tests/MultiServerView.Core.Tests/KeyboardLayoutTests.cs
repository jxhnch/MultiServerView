using Xunit;

namespace MultiServerView.Core.Tests;

public class KeyboardLayoutTests
{
    [Theory]
    [InlineData("\"KeyboardLayout Name\" = \"Swiss German\";", 0x807)]
    [InlineData("\"KeyboardLayout Name\" = \"Swiss French\";", 0x100C)]
    [InlineData("\"KeyboardLayout Name\" = German;", 0x407)]
    [InlineData("\"KeyboardLayout Name\" = \"U.S.\";", 0x409)]
    [InlineData("\"KeyboardLayout Name\" = Klingon;", 0)]
    public void Reads_the_selected_layout_of_a_mac(string line, int expected) =>
        Assert.Equal(expected, KeyboardLayout.FromMacDefaults("(\n        {\n        InputSourceKind = \"Keyboard Layout\";\n        \"KeyboardLayout ID\" = 19;\n        " + line + "\n    }\n)\n"));

    [Theory]
    [InlineData("rules:      evdev\nmodel:      pc105\nlayout:     ch\n", 0x807)]
    [InlineData("rules:      evdev\nlayout:     ch,us\nvariant:    fr,\n", 0x100C)]
    [InlineData("rules:      evdev\nlayout:     de\nvariant:    nodeadkeys\n", 0x407)]
    [InlineData("", 0)]
    public void Reads_the_layout_of_x11(string output, int expected) => Assert.Equal(expected, KeyboardLayout.FromSetxkbmap(output));

    [Fact]
    public void No_answer_means_unknown() => Assert.Equal(0, KeyboardLayout.FromMacDefaults(""));
}
