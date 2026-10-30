using Clicky.Services;
using Xunit;

namespace Clicky.Tests;

public class HotkeyMapTests
{
    [Fact]
    public void Defaults_MapAllSevenIds_ToExpectedKeys()
    {
        var defaults = HotkeyMap.Defaults;

        Assert.Equal(7, defaults.Count);
        Assert.Contains(defaults, b => b.Id == HotkeyId.PickPosition && b.KeyName == "F6" && b.VirtualKey == 0x75);
        Assert.Contains(defaults, b => b.Id == HotkeyId.RecordToggle && b.KeyName == "F7" && b.VirtualKey == 0x76);
        Assert.Contains(defaults, b => b.Id == HotkeyId.MovementToggle && b.KeyName == "F8" && b.VirtualKey == 0x77);
        Assert.Contains(defaults, b => b.Id == HotkeyId.StartRun && b.KeyName == "F10" && b.VirtualKey == 0x79);
        Assert.Contains(defaults, b => b.Id == HotkeyId.StopRun && b.KeyName == "F11" && b.VirtualKey == 0x7A);
        Assert.Contains(defaults, b => b.Id == HotkeyId.Kill && b.KeyName == "F12" && b.VirtualKey == 0x7B);
        Assert.Contains(defaults, b => b.Id == HotkeyId.ShowPositions && b.KeyName == "F9" && b.VirtualKey == 0x78);
    }

    [Theory]
    [InlineData(0x70, "F1")]
    [InlineData(0x75, "F6")]
    [InlineData(0x76, "F7")]
    [InlineData(0x77, "F8")]
    [InlineData(0x78, "F9")]
    [InlineData(0x79, "F10")]
    [InlineData(0x7A, "F11")]
    [InlineData(0x7B, "F12")]
    [InlineData(0x87, "F24")]
    public void ParseFormat_RoundTrips_FunctionKeys(uint vk, string name)
    {
        Assert.True(HotkeyMap.TryParse(name, out uint parsed));
        Assert.Equal(vk, parsed);

        Assert.True(HotkeyMap.TryFormat(vk, out string formatted));
        Assert.Equal(name, formatted);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("K")]
    [InlineData("A")]
    [InlineData("f6")]
    [InlineData("F0")]
    [InlineData("F25")]
    [InlineData("F100")]
    [InlineData("Escape")]
    [InlineData("Ctrl+F12")]
    public void Parse_RejectsUnknownKeys(string input)
    {
        Assert.False(HotkeyMap.TryParse(input, out uint vk));
        Assert.Equal(0u, vk);
    }

    [Theory]
    [InlineData(0x69)]
    [InlineData(0x88)]
    [InlineData(0x00)]
    [InlineData(0x1B)]
    public void Format_RejectsNonFunctionKeys(uint vk)
    {
        Assert.False(HotkeyMap.TryFormat(vk, out string name));
        Assert.Equal(string.Empty, name);
    }

    [Fact]
    public void Defaults_ParseBackToTheirOwnVirtualKeys()
    {
        foreach (var binding in HotkeyMap.Defaults)
        {
            Assert.True(HotkeyMap.TryParse(binding.KeyName, out uint vk));
            Assert.Equal(binding.VirtualKey, vk);
            Assert.True(HotkeyMap.TryFormat(binding.VirtualKey, out string name));
            Assert.Equal(binding.KeyName, name);
        }
    }
}
