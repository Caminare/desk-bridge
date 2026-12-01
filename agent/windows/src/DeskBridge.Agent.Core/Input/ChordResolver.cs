namespace DeskBridge.Agent.Core.Input;

/// <summary>The host's keyboard layout, as far as chords need it.</summary>
public interface IKeyboardLayout
{
    /// <summary>
    /// Finds the key that types <paramref name="c"/> and the modifiers the layout needs for it (Shift, and
    /// Ctrl+Alt for AltGr). Returns false when no key on the layout types it.
    /// </summary>
    bool TryMapCharacter(char c, out ushort virtualKey, out Modifiers required);
}

/// <summary>Turns a <see cref="Chord"/> into the key strokes of one <c>SendInput</c> batch.</summary>
public static class ChordResolver
{
    /// <summary>Press order of modifiers; they are released in reverse.</summary>
    private static readonly (Modifiers Flag, ushort VirtualKey)[] ModifierKeys =
    [
        (Modifiers.Ctrl, NamedKeys.VkLControl),
        (Modifiers.Alt, NamedKeys.VkLMenu),
        (Modifiers.Shift, NamedKeys.VkLShift),
        (Modifiers.Win, NamedKeys.VkLWin),
    ];

    /// <summary>
    /// Modifier downs, key down, key up, modifier ups in reverse. A character adds the modifiers the layout needs
    /// for it to the requested ones. A letter is resolved without its case, so <c>Ctrl+A</c> and <c>Ctrl+a</c>
    /// both mean Ctrl+A: Shift is only pressed when the chord asks for it. Returns null when the layout has no
    /// key for the character.
    /// </summary>
    public static IReadOnlyList<KeyStroke>? Resolve(Chord chord, IKeyboardLayout layout)
    {
        Modifiers modifiers = chord.Modifiers;
        ushort vk = chord.Key.VirtualKey;
        if (chord.Key.IsCharacter)
        {
            if (!TryMapCharacter(chord.Key.Character, layout, out vk, out Modifiers required))
            {
                return null;
            }
            modifiers |= required;
        }
        return Build(modifiers, vk);
    }

    /// <summary>The strokes for <paramref name="virtualKey"/> with <paramref name="modifiers"/> held around it.</summary>
    public static IReadOnlyList<KeyStroke> Build(Modifiers modifiers, ushort virtualKey)
    {
        var held = new List<PhysicalKey>(ModifierKeys.Length);
        foreach ((Modifiers flag, ushort modifierVk) in ModifierKeys)
        {
            // A chord whose key is itself a modifier ("Shift" with shift) presses it once.
            if (modifiers.HasFlag(flag) && modifierVk != virtualKey)
            {
                held.Add(PhysicalKey.FromVirtualKey(modifierVk));
            }
        }

        var key = PhysicalKey.FromVirtualKey(virtualKey);
        var strokes = new List<KeyStroke>(held.Count * 2 + 2);
        foreach (PhysicalKey modifier in held)
        {
            strokes.Add(KeyStroke.Down(modifier));
        }
        strokes.Add(KeyStroke.Down(key));
        strokes.Add(KeyStroke.Up(key));
        for (int i = held.Count - 1; i >= 0; i--)
        {
            strokes.Add(KeyStroke.Up(held[i]));
        }
        return strokes;
    }

    private static bool TryMapCharacter(char c, IKeyboardLayout layout, out ushort vk, out Modifiers required)
    {
        char lower = char.ToLowerInvariant(c);
        if (lower != c && layout.TryMapCharacter(lower, out vk, out required))
        {
            return true;
        }
        if (layout.TryMapCharacter(c, out vk, out required))
        {
            // Typing an upper-case letter needs Shift, but a chord on a letter means the key, not the case.
            if (lower != c || char.ToUpperInvariant(c) != c)
            {
                required &= ~Modifiers.Shift;
            }
            return true;
        }
        return false;
    }
}
