namespace DeskBridge.Agent.Core.Input;

/// <summary>Something done instead of injecting a key, after the strokes of a <see cref="KeyboardPlan"/>.</summary>
public enum KeyboardAction
{
    None,
    LockWorkstation,
    OpenTaskManager,
}

/// <summary>What to do for one key event: inject <see cref="Strokes"/> in order, then run <see cref="Action"/>.</summary>
public sealed record KeyboardPlan(IReadOnlyList<KeyStroke> Strokes, KeyboardAction Action = KeyboardAction.None)
{
    public static readonly KeyboardPlan Nothing = new([]);
}

/// <summary>
/// The keys held down through key events, so they can all be released when the controller goes away, and the
/// special cases that need that state (Win+L, Ctrl+Shift+Esc). Not thread-safe: the input thread owns it.
/// </summary>
public sealed class KeyboardState
{
    /// <summary>
    /// Tapped before the agent itself releases Win or Alt, so the lone up doesn't open the Start menu or a menu bar
    /// (Windows opens them only when nothing was pressed between the modifier's down and up). VK 0xE8 is
    /// unassigned, so no app or layout acts on it; it is what AutoHotkey uses for the same purpose. 0xFF was not
    /// used because some keyboard drivers report unmapped keys with it.
    /// </summary>
    public static readonly PhysicalKey MenuMaskKey = PhysicalKey.FromVirtualKey(0xE8);

    /// <summary>Injected downs not yet released, oldest first.</summary>
    private readonly List<PhysicalKey> _held = new();

    /// <summary>Downs that were not injected (Win+L's L, Ctrl+Shift+Esc's Esc); their repeats and ups are dropped too.</summary>
    private readonly HashSet<PhysicalKey> _swallowed = new();

    public IReadOnlyList<PhysicalKey> Held => _held;

    public KeyboardPlan Apply(KeyEvent ev) => ev.IsDown ? Down(ev.Key) : Up(ev.Key);

    /// <summary>
    /// Ups for every key still held: other keys first, modifiers last, with the menu mask tapped before the
    /// modifier ups when Win or Alt is among them. Forgets swallowed keys. Empty when nothing is held.
    /// </summary>
    public IReadOnlyList<KeyStroke> ReleaseAll()
    {
        _swallowed.Clear();
        if (_held.Count == 0)
        {
            return [];
        }
        var strokes = new List<KeyStroke>(_held.Count + 2);
        foreach (PhysicalKey key in _held)
        {
            if (!KeyCodes.IsModifier(key)) strokes.Add(KeyStroke.Up(key));
        }
        if (_held.Exists(key => KeyCodes.IsMeta(key) || KeyCodes.IsAlt(key)))
        {
            AddMenuMask(strokes);
        }
        foreach (PhysicalKey key in _held)
        {
            if (KeyCodes.IsModifier(key)) strokes.Add(KeyStroke.Up(key));
        }
        _held.Clear();
        return strokes;
    }

    private KeyboardPlan Down(PhysicalKey key)
    {
        if (_swallowed.Contains(key))
        {
            return KeyboardPlan.Nothing;
        }
        if (key == KeyCodes.KeyL && _held.Exists(KeyCodes.IsMeta))
        {
            // Lock instead of typing L. Win is released first, so it isn't stuck down when the PC is unlocked.
            _swallowed.Add(key);
            return new KeyboardPlan(ReleaseWinForLock(), KeyboardAction.LockWorkstation);
        }
        if (key == KeyCodes.Escape && _held.Exists(KeyCodes.IsControl) && _held.Exists(KeyCodes.IsShift))
        {
            // Ctrl and Shift stay down: the controller still holds them and will send their ups.
            _swallowed.Add(key);
            return new KeyboardPlan([], KeyboardAction.OpenTaskManager);
        }
        // A repeated down is auto-repeat: injected again, but held once.
        if (!_held.Contains(key))
        {
            _held.Add(key);
        }
        return new KeyboardPlan([KeyStroke.Down(key)]);
    }

    private KeyboardPlan Up(PhysicalKey key)
    {
        if (_swallowed.Remove(key))
        {
            return KeyboardPlan.Nothing;
        }
        // An up for a key that isn't held (already released, or never pressed) has nothing to release.
        return _held.Remove(key) ? new KeyboardPlan([KeyStroke.Up(key)]) : KeyboardPlan.Nothing;
    }

    /// <summary>
    /// Ups for the Win keys held through key events, after a menu mask tap, so Win isn't stuck down when the PC is
    /// unlocked; the controller's later Win up is then dropped. Run before every lock, also a lock from a chord
    /// (the controller sends Win+L from a physical keyboard as a chord while Win is still held). Empty when no Win
    /// key is held.
    /// </summary>
    public IReadOnlyList<KeyStroke> ReleaseWinForLock()
    {
        if (!_held.Exists(KeyCodes.IsMeta))
        {
            return [];
        }
        var strokes = new List<KeyStroke>(4);
        AddMenuMask(strokes);
        foreach (PhysicalKey win in _held.FindAll(KeyCodes.IsMeta))
        {
            strokes.Add(KeyStroke.Up(win));
            _held.Remove(win);
        }
        return strokes;
    }

    private static void AddMenuMask(List<KeyStroke> strokes)
    {
        strokes.Add(KeyStroke.Down(MenuMaskKey));
        strokes.Add(KeyStroke.Up(MenuMaskKey));
    }
}
