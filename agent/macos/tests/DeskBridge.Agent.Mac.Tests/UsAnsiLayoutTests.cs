using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Mac.Input;

namespace DeskBridge.Agent.Mac.Tests;

public class UsAnsiLayoutTests
{
    [Theory]
    [InlineData('a', 0x41, false)]
    [InlineData('z', 0x5A, false)]
    [InlineData('A', 0x41, true)]
    [InlineData('1', 0x31, false)]
    [InlineData('!', 0x31, true)]
    [InlineData('0', 0x30, false)]
    [InlineData(')', 0x30, true)]
    [InlineData('/', 0xBF, false)]
    [InlineData('?', 0xBF, true)]
    [InlineData('`', 0xC0, false)]
    [InlineData('~', 0xC0, true)]
    [InlineData('\\', 0xDC, false)]
    [InlineData('"', 0xDE, true)]
    [InlineData(' ', 0x20, false)]
    public void Characters_map_to_us_keys(char c, int vk, bool shift)
    {
        Assert.True(UsAnsiLayout.Instance.TryMapCharacter(c, out ushort actual, out Modifiers required));
        Assert.Equal(vk, actual);
        Assert.Equal(shift ? Modifiers.Shift : Modifiers.None, required);
    }

    [Theory]
    [InlineData('é')]
    [InlineData('€')]
    [InlineData('\n')]
    public void Characters_off_the_us_layout_are_not_mapped(char c) =>
        Assert.False(UsAnsiLayout.Instance.TryMapCharacter(c, out _, out _));
}
