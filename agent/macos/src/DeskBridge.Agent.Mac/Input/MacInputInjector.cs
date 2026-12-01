using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Mac.Displays;
using DeskBridge.Agent.Mac.Native;
using static DeskBridge.Agent.Mac.Native.CoreGraphicsNative;

namespace DeskBridge.Agent.Mac.Input;

/// <summary>
/// Turns input commands into Core Graphics events posted at the HID level. Positions are global points; the
/// controller's pixel deltas are divided by the display's scale. Posting needs the Accessibility permission; without
/// it macOS drops the events silently.
/// </summary>
/// <remarks>
/// Keys are posted by Mac key position (<see cref="MacKeyCodes"/>), so the Mac's layout picks the character, and
/// every event carries the modifier flags held at that moment (<see cref="MacKeyboard"/>). Text goes out as Unicode
/// key events. Moves while a button is down are posted as drags, which is what apps need to see a drag.
/// </remarks>
public sealed unsafe class MacInputInjector : IInputInjector, IDisposable
{
    private const int DoubleClickGapMs = 25;
    private const int MoveSettleMs = 12;

    private readonly Func<MacDisplay> _activeDisplay;
    private readonly Action<string>? _log;
    private readonly MacKeyboard _keyboard = new();
    private readonly ScrollAccumulator _scroll = new();
    private readonly HashSet<ushort> _unmappedLogged = new();
    private readonly bool[] _buttonsDown = new bool[3];
    private nint _source;

    /// <param name="activeDisplay">The display being streamed.</param>
    /// <param name="log">Receives keys and chords dropped because the Mac has no such key.</param>
    public MacInputInjector(Func<MacDisplay> activeDisplay, Action<string>? log = null)
    {
        _activeDisplay = activeDisplay;
        _log = log;
        _source = CGEventSourceCreate(SourceStateHidSystem);
    }

    public void Inject(InputCommand command)
    {
        switch (command)
        {
            case MouseMoveAbsolute move:
                MoveTo(MacInputMath.NormalizedToPoint(move.X, move.Y, _activeDisplay()));
                break;
            case MouseMoveRelative move:
                if (move.Dx != 0 || move.Dy != 0)
                {
                    CGPoint at = Location();
                    MoveTo(MacInputMath.RelativeTarget(at.X, at.Y, move.Dx, move.Dy, _activeDisplay()));
                }
                break;
            case MouseClick click:
                Click(click);
                break;
            case MouseButtonState state:
                Button(state.Button, state.IsDown, Location(), clickState: 1);
                break;
            case Scroll scroll:
                (int vertical, int horizontal) = _scroll.Add(scroll.DeltaX, scroll.DeltaY);
                if (vertical != 0 || horizontal != 0) Post(CGEventCreateScrollWheelEvent2(_source, ScrollUnitLine, 2, vertical, horizontal, 0), _keyboard.Flags);
                break;
            case TypeText text:
                Type(text.Text);
                break;
            case KeyEvent key:
                Keys(_keyboard.Apply(key, out bool unmapped));
                if (unmapped && _unmappedLogged.Add(key.Key.ScanCode)) _log?.Invoke($"Key dropped: {key.Code} has no Mac equivalent.");
                break;
            case Chord chord:
                IReadOnlyList<MacKeyStroke>? strokes = _keyboard.Chord(chord);
                if (strokes is null) _log?.Invoke("Chord dropped: no Mac key for it on the US layout.");
                else Keys(strokes);
                break;
            case LockWorkstation:
                // The controller's Win+L, which on a Mac controller is Cmd+L (the address bar): type it as such.
                Keys(_keyboard.Chord(new Chord(Modifiers.Win, ChordKey.ForCharacter('l'))) ?? Array.Empty<MacKeyStroke>());
                break;
            case OpenTaskManager:
                // Ctrl+Shift+Esc is the Force Quit shortcut in the controller's Mac list: Cmd+Option+Esc on the Mac.
                Keys(_keyboard.Press(Modifiers.Win | Modifiers.Alt, NamedKeys.VkEscape) ?? Array.Empty<MacKeyStroke>());
                break;
            case ReleaseAllKeys:
                Keys(_keyboard.ReleaseAll());
                ReleaseButtons();
                break;
        }
    }

    private void Click(MouseClick click)
    {
        if (click.MoveTo is { } target)
        {
            MoveTo(MacInputMath.NormalizedToPoint(target.X, target.Y, _activeDisplay()));
            Thread.Sleep(MoveSettleMs);
        }
        CGPoint at = Location();
        Button(click.Button, true, at, 1);
        Button(click.Button, false, at, 1);
        if (click.DoubleClick)
        {
            Thread.Sleep(DoubleClickGapMs);
            Button(click.Button, true, at, 2);
            Button(click.Button, false, at, 2);
        }
    }

    private void Button(MouseButton button, bool down, CGPoint at, int clickState)
    {
        (uint type, uint cgButton) = (button, down) switch
        {
            (MouseButton.Left, true) => (LeftMouseDown, ButtonLeft),
            (MouseButton.Left, false) => (LeftMouseUp, ButtonLeft),
            (MouseButton.Right, true) => (RightMouseDown, ButtonRight),
            (MouseButton.Right, false) => (RightMouseUp, ButtonRight),
            (_, true) => (OtherMouseDown, ButtonCenter),
            _ => (OtherMouseUp, ButtonCenter),
        };
        nint ev = CGEventCreateMouseEvent(_source, type, at, cgButton);
        if (ev != 0) CGEventSetIntegerValueField(ev, MouseEventClickState, clickState);
        Post(ev, _keyboard.Flags);
        _buttonsDown[(int)button] = down;
    }

    private void ReleaseButtons()
    {
        CGPoint at = Location();
        for (int i = 0; i < _buttonsDown.Length; i++)
        {
            if (_buttonsDown[i]) Button((MouseButton)i, false, at, 1);
        }
    }

    private void MoveTo((double X, double Y) point)
    {
        (uint type, uint button) = _buttonsDown[(int)MouseButton.Left] ? (LeftMouseDragged, ButtonLeft)
            : _buttonsDown[(int)MouseButton.Right] ? (RightMouseDragged, ButtonRight)
            : _buttonsDown[(int)MouseButton.Middle] ? (OtherMouseDragged, ButtonCenter)
            : (MouseMoved, ButtonLeft);
        Post(CGEventCreateMouseEvent(_source, type, new CGPoint(point.X, point.Y), button), _keyboard.Flags);
    }

    private void Type(string text)
    {
        foreach (TextStep step in MacInputMath.PlanText(text))
        {
            if (step.Text is null)
            {
                PostKey(step.Key, true, 0);
                PostKey(step.Key, false, 0);
                continue;
            }
            // Text is typed without the modifiers held through key events, so held Cmd doesn't turn it into shortcuts.
            fixed (char* chars = step.Text)
            {
                for (int i = 0; i < 2; i++)
                {
                    bool down = i == 0;
                    nint ev = CGEventCreateKeyboardEvent(_source, 0, down);
                    if (ev == 0) continue;
                    CGEventKeyboardSetUnicodeString(ev, (nuint)step.Text.Length, chars);
                    Post(ev, 0);
                }
            }
        }
    }

    private void Keys(IReadOnlyList<MacKeyStroke> strokes)
    {
        foreach (MacKeyStroke stroke in strokes) PostKey(stroke.Key, stroke.IsDown, stroke.Flags, stroke.IsModifier);
    }

    private void PostKey(ushort key, bool down, ulong flags, bool modifier = false)
    {
        nint ev = CGEventCreateKeyboardEvent(_source, key, down);
        // A real keyboard reports modifier keys as flag changes, not key downs and ups.
        if (ev != 0 && modifier) CGEventSetType(ev, FlagsChanged);
        Post(ev, flags);
    }

    private static void Post(nint ev, ulong flags)
    {
        if (ev == 0) return;
        try
        {
            CGEventSetFlags(ev, flags);
            CGEventPost(HidEventTap, ev);
        }
        finally
        {
            CFRelease(ev);
        }
    }

    private static CGPoint Location()
    {
        nint ev = CGEventCreate(0);
        if (ev == 0) return default;
        try
        {
            return CGEventGetLocation(ev);
        }
        finally
        {
            CFRelease(ev);
        }
    }

    public void Dispose()
    {
        nint source = Interlocked.Exchange(ref _source, 0);
        if (source != 0) CFRelease(source);
    }
}
