using DeskBridge.Agent.Core.Input;

namespace DeskBridge.Agent.Mac.Input;

/// <summary>One keyboard event to post: a Mac key going down or up, with the modifier flags it carries.</summary>
public readonly record struct MacKeyStroke(ushort Key, bool IsDown, ulong Flags)
{
    public bool IsModifier => MacKeyCodes.IsModifier(Key);
}

/// <summary>
/// Turns key events and chords into Mac key strokes, and keeps the keys held through key events so they can all be
/// released when the controller goes away. macOS doesn't derive modifier state from posted modifier keys reliably, so
/// every stroke carries the flags of the modifiers down at that moment. Not thread-safe: the input thread owns it.
/// </summary>
/// <remarks>
/// Unlike Windows there are no special cases: Cmd+L is the browser's address bar, not a lock, so it is typed as is.
/// </remarks>
public sealed class MacKeyboard
{
    private readonly IKeyboardLayout _layout;

    /// <summary>Keys held through key events, oldest first.</summary>
    private readonly List<ushort> _held = new();

    public MacKeyboard(IKeyboardLayout? layout = null) => _layout = layout ?? UsAnsiLayout.Instance;

    public IReadOnlyList<ushort> Held => _held;

    /// <summary>Flags of the modifiers held through key events; mouse events carry them too (Cmd-click).</summary>
    public ulong Flags => FlagsOf(_held);

    /// <summary>The stroke for a key event, or none when the Mac has no such key or the up has nothing to release.</summary>
    /// <param name="unmapped">True when the key has no Mac equivalent (for the ignored-input log).</param>
    public IReadOnlyList<MacKeyStroke> Apply(KeyEvent ev, out bool unmapped)
    {
        unmapped = !MacKeyCodes.TryMap(ev.Key, out ushort key);
        if (unmapped) return [];
        if (ev.IsDown)
        {
            // A repeated down is auto-repeat: posted again, held once.
            if (!_held.Contains(key)) _held.Add(key);
            return [new MacKeyStroke(key, true, Flags)];
        }
        if (!_held.Remove(key)) return [];
        return [new MacKeyStroke(key, false, Flags)];
    }

    /// <summary>
    /// The strokes for a chord, with modifiers already held through key events kept in the flags. Null when its
    /// character has no key on the layout or one of its keys has no Mac equivalent.
    /// </summary>
    public IReadOnlyList<MacKeyStroke>? Chord(Chord chord)
    {
        IReadOnlyList<KeyStroke>? strokes = ChordResolver.Resolve(chord, _layout);
        return strokes is null ? null : Translate(strokes);
    }

    /// <summary>The strokes for <paramref name="key"/> (a Windows virtual key) with <paramref name="modifiers"/> around it.</summary>
    public IReadOnlyList<MacKeyStroke>? Press(Modifiers modifiers, ushort key) => Translate(ChordResolver.Build(modifiers, key));

    /// <summary>Ups for every key still held: other keys first, modifiers last. Empty when nothing is held.</summary>
    public IReadOnlyList<MacKeyStroke> ReleaseAll()
    {
        if (_held.Count == 0) return [];
        var strokes = new List<MacKeyStroke>(_held.Count);
        var remaining = new List<ushort>(_held);
        foreach (ushort key in _held.Where(k => !MacKeyCodes.IsModifier(k)).ToList())
        {
            remaining.Remove(key);
            strokes.Add(new MacKeyStroke(key, false, FlagsOf(remaining)));
        }
        foreach (ushort key in _held.Where(MacKeyCodes.IsModifier).ToList())
        {
            remaining.Remove(key);
            strokes.Add(new MacKeyStroke(key, false, FlagsOf(remaining)));
        }
        _held.Clear();
        return strokes;
    }

    private List<MacKeyStroke>? Translate(IReadOnlyList<KeyStroke> strokes)
    {
        var down = new List<ushort>(_held.Where(MacKeyCodes.IsModifier));
        var result = new List<MacKeyStroke>(strokes.Count);
        foreach (KeyStroke stroke in strokes)
        {
            if (!MacKeyCodes.TryMap(stroke.Key, out ushort key)) return null;
            if (MacKeyCodes.IsModifier(key))
            {
                // A modifier the controller already holds through key events is neither pressed again nor released.
                if (_held.Contains(key)) continue;
                if (stroke.IsDown)
                {
                    if (!down.Contains(key)) down.Add(key);
                }
                else
                {
                    down.Remove(key);
                }
            }
            result.Add(new MacKeyStroke(key, stroke.IsDown, FlagsOf(down)));
        }
        return result;
    }

    private static ulong FlagsOf(IEnumerable<ushort> keys)
    {
        ulong flags = 0;
        foreach (ushort key in keys) flags |= MacKeyCodes.ModifierFlags(key);
        return flags;
    }
}
