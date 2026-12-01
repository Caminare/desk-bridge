using DeskBridge.Agent.Core.Input;

namespace DeskBridge.Agent.Mac.Input;

/// <summary>
/// Chord characters to keys on the US layout, as Windows virtual keys so <see cref="ChordResolver"/> can be shared;
/// <see cref="MacKeyCodes"/> then takes them to Mac key positions. A chord on a letter therefore presses the key in
/// that letter's US position. That is right on US, ABNT and most Latin layouts; on AZERTY or QWERTZ a few letter
/// shortcuts land on the key with the US letter.
/// </summary>
public sealed class UsAnsiLayout : IKeyboardLayout
{
    public static readonly UsAnsiLayout Instance = new();

    private const string Unshifted = "`1234567890-=[]\\;',./";
    private const string Shifted = "~!@#$%^&*()_+{}|:\"<>?";
    private static readonly ushort[] Keys = [0xC0, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30, 0xBD, 0xBB, 0xDB, 0xDD, 0xDC, 0xBA, 0xDE, 0xBC, 0xBE, 0xBF];

    public bool TryMapCharacter(char c, out ushort virtualKey, out Modifiers required)
    {
        required = Modifiers.None;
        if (c is >= 'a' and <= 'z')
        {
            virtualKey = (ushort)(c - 'a' + 'A');
            return true;
        }
        if (c is >= 'A' and <= 'Z')
        {
            virtualKey = c;
            required = Modifiers.Shift;
            return true;
        }
        if (c == ' ')
        {
            virtualKey = NamedKeys.VkSpace;
            return true;
        }
        int i = Unshifted.IndexOf(c);
        if (i >= 0)
        {
            virtualKey = Keys[i];
            return true;
        }
        i = Shifted.IndexOf(c);
        if (i >= 0)
        {
            virtualKey = Keys[i];
            required = Modifiers.Shift;
            return true;
        }
        virtualKey = 0;
        return false;
    }
}
