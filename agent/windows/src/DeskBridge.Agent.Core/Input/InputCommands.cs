namespace DeskBridge.Agent.Core.Input;

[Flags]
public enum Modifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

public enum MouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>A typed input command parsed from a <c>client:input</c> payload.</summary>
public abstract record InputCommand;

/// <summary>Move to a position normalized to 0..1 on the active monitor.</summary>
public sealed record MouseMoveAbsolute(double X, double Y) : InputCommand;

/// <summary>Move the cursor by a pixel delta, clamped to the active monitor.</summary>
public sealed record MouseMoveRelative(int Dx, int Dy) : InputCommand;

/// <param name="MoveTo">Position to move to before clicking, if the payload carried one.</param>
public sealed record MouseClick(MouseButton Button, bool DoubleClick, MouseMoveAbsolute? MoveTo) : InputCommand;

public sealed record MouseButtonState(MouseButton Button, bool IsDown) : InputCommand;

/// <summary>Wheel movement in notches (1 notch = WHEEL_DELTA 120). Positive DeltaY scrolls down, as in the browser.</summary>
public sealed record Scroll(double DeltaX, double DeltaY) : InputCommand;

/// <summary>
/// Text input (<c>{ type: 'text', text }</c>): typed as Unicode, independent of the keyboard layout. Line feeds
/// become Enter and tabs become Tab at injection time.
/// </summary>
public sealed record TypeText(string Text) : InputCommand;

/// <summary>
/// Key event (<c>{ type: 'key', code, down }</c>): one physical key going down or up. Repeated downs are
/// auto-repeat. The host's layout decides the character, so dead keys and AltGr compose on the PC.
/// </summary>
/// <param name="Code">The DOM <c>KeyboardEvent.code</c> it came from, for logs.</param>
/// <param name="Key">The key's position, resolved from <see cref="KeyCodes"/>.</param>
public sealed record KeyEvent(string Code, PhysicalKey Key, bool IsDown) : InputCommand;

/// <summary>
/// Chord (<c>{ type: 'chord', modifiers, key }</c>): modifiers plus one key or character, pressed and released in
/// one batch. A character is resolved on the host's layout at injection time (<see cref="ChordResolver"/>).
/// </summary>
public sealed record Chord(Modifiers Modifiers, ChordKey Key) : InputCommand;

/// <summary>The key of a <see cref="Chord"/>: a named key's virtual key, or a character to resolve on the host's layout.</summary>
public readonly record struct ChordKey(ushort VirtualKey, char Character)
{
    public static ChordKey Named(ushort virtualKey) => new(virtualKey, '\0');

    public static ChordKey ForCharacter(char character) => new(0, character);

    public bool IsCharacter => VirtualKey == 0;
}

/// <summary>Ctrl+Shift+Esc: injecting it is unreliable from an unelevated process, so Task Manager is started instead.</summary>
public sealed record OpenTaskManager : InputCommand;

/// <summary>Win+L: Windows ignores an injected Win+L, so <c>LockWorkStation()</c> is called instead.</summary>
public sealed record LockWorkstation : InputCommand;

/// <summary>
/// Not sent by the controller: the agent queues it when a controller goes away (disconnect, fewer controllers,
/// relay drop, sharing paused or the agent stopping) so no key held through key events stays stuck on the PC.
/// </summary>
public sealed record ReleaseAllKeys : InputCommand;

/// <summary>
/// Switch the streamed monitor. Not injected: the agent routes it to the display selection, which
/// applies it on the capture thread.
/// </summary>
public sealed record SelectMonitor(int Index) : InputCommand;
