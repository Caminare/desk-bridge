using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Input;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DeskBridge.Agent.Windows.Input;

/// <summary>
/// Turns input commands into SendInput calls. Coordinates are physical pixels, so the process must
/// be per-monitor DPI aware before the first call (see the DPI convention in AGENTS.md).
/// </summary>
/// <remarks>
/// Keyboard: key events are injected by scancode (<c>KEYEVENTF_SCANCODE</c>, plus <c>KEYEVENTF_EXTENDEDKEY</c> for
/// E0 keys), so the PC's layout produces the character, including dead keys and AltGr. Chords are resolved on the
/// foreground window's layout and injected by virtual key, which says exactly which key is meant whatever the
/// layout, with the scancode from <c>MapVirtualKeyEx</c> passed along for apps that read it. Text goes out as
/// Unicode. Held keys are tracked in <see cref="KeyboardState"/>, which this class owns on the input thread.
/// </remarks>
public sealed class InputInjector : IInputInjector
{
    /// <summary>Pause between the clicks of a double click.</summary>
    private const int DoubleClickGapMs = 25;

    /// <summary>Settle time after moving onto a click target, so hover state updates first.</summary>
    private const int MoveSettleMs = 12;

    private readonly Func<(int X, int Y, int Width, int Height)> _activeMonitor;
    private readonly Action<string>? _log;
    private readonly KeyboardState _keyboard = new();

    /// <param name="activeMonitor">Bounds of the monitor being streamed, in virtual-desktop physical pixels.</param>
    /// <param name="log">Receives chords dropped because the PC's layout has no key for their character.</param>
    public InputInjector(Func<(int X, int Y, int Width, int Height)> activeMonitor, Action<string>? log = null)
    {
        _activeMonitor = activeMonitor;
        _log = log;
    }

    public void Inject(InputCommand command)
    {
        switch (command)
        {
            case MouseMoveAbsolute move:
                MoveToNormalized(move.X, move.Y);
                break;
            case MouseMoveRelative move:
                MoveBy(move.Dx, move.Dy);
                break;
            case MouseClick click:
                ClickCommand(click);
                break;
            case MouseButtonState state:
                SendInputs([MouseInput(0, 0, 0, ButtonFlag(state.Button, state.IsDown))]);
                break;
            case Scroll scroll:
                ScrollWheel(scroll);
                break;
            case TypeText text:
                TypeUnicode(text.Text);
                break;
            case KeyEvent key:
                KeyboardPlan plan = _keyboard.Apply(key);
                SendStrokes(plan.Strokes, null);
                Run(plan.Action);
                break;
            case Chord chord:
                PressChord(chord);
                break;
            case ReleaseAllKeys:
                SendStrokes(_keyboard.ReleaseAll(), null);
                break;
            case LockWorkstation:
                Run(KeyboardAction.LockWorkstation);
                break;
            case OpenTaskManager:
                Run(KeyboardAction.OpenTaskManager);
                break;
        }
    }

    private void MoveToNormalized(double x, double y)
    {
        ScreenRect monitor = ActiveMonitor();
        (int px, int py) = InputMath.NormalizedToPixel(x, y, monitor);
        MoveToPixel(px, py);
    }

    private void MoveBy(int dx, int dy)
    {
        if ((dx == 0 && dy == 0) || !PInvoke.GetCursorPos(out var cursor))
        {
            return;
        }
        (int px, int py) = InputMath.RelativeTarget(cursor.X, cursor.Y, dx, dy, ActiveMonitor());
        MoveToPixel(px, py);
    }

    private static void MoveToPixel(int px, int py)
    {
        (int ax, int ay) = InputMath.PixelToAbsolute(px, py, VirtualScreen());
        SendInputs([MouseInput(ax, ay, 0, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK)]);
    }

    private void ClickCommand(MouseClick click)
    {
        if (click.MoveTo is { } target)
        {
            MoveToNormalized(target.X, target.Y);
            Thread.Sleep(MoveSettleMs);
        }

        Click(click.Button);
        if (click.DoubleClick)
        {
            Thread.Sleep(DoubleClickGapMs);
            Click(click.Button);
        }
    }

    private static void Click(MouseButton button)
    {
        SendInputs(
        [
            MouseInput(0, 0, 0, ButtonFlag(button, isDown: true)),
            MouseInput(0, 0, 0, ButtonFlag(button, isDown: false)),
        ]);
    }

    private static void ScrollWheel(Scroll scroll)
    {
        var inputs = new List<INPUT>(2);
        int vertical = InputMath.WheelData(scroll.DeltaY, horizontal: false);
        if (vertical != 0)
        {
            inputs.Add(MouseInput(0, 0, unchecked((uint)vertical), MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL));
        }
        int horizontal = InputMath.WheelData(scroll.DeltaX, horizontal: true);
        if (horizontal != 0)
        {
            inputs.Add(MouseInput(0, 0, unchecked((uint)horizontal), MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL));
        }
        SendInputs(inputs);
    }

    private static void TypeUnicode(string text)
    {
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (TextStep step in InputMath.PlanText(text))
        {
            if (step.VirtualKey != 0)
            {
                inputs.Add(KeyInput(step.VirtualKey, 0, 0));
                inputs.Add(KeyInput(step.VirtualKey, 0, KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP));
            }
            else
            {
                // One event per UTF-16 unit: an emoji arrives as its two surrogate halves.
                inputs.Add(KeyInput(0, step.Unit, KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE));
                inputs.Add(KeyInput(0, step.Unit, KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP));
            }
        }
        SendInputs(inputs);
    }

    private void PressChord(Chord chord)
    {
        KeyboardLayoutSnapshot layout = KeyboardLayoutSnapshot.ForForegroundWindow();
        IReadOnlyList<KeyStroke>? strokes = ChordResolver.Resolve(chord, layout);
        if (strokes is null)
        {
            // Logged as a code point: the character comes from the controller.
            _log?.Invoke($"Chord dropped: no key types U+{(int)chord.Key.Character:X4} on this keyboard layout.");
            return;
        }
        SendStrokes(strokes, layout);
    }

    private void Run(KeyboardAction action)
    {
        switch (action)
        {
            case KeyboardAction.LockWorkstation:
                // Windows ignores an injected Win+L. Release a Win key held through key events first (after a
                // menu mask tap), so it isn't stuck down after unlocking; a no-op when the key-event path already did.
                SendStrokes(_keyboard.ReleaseWinForLock(), null);
                PInvoke.LockWorkStation();
                break;
            case KeyboardAction.OpenTaskManager:
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })) { }
                break;
        }
    }

    /// <summary>Sends the strokes as one SendInput batch. <paramref name="layout"/> is read on first need when null.</summary>
    private static void SendStrokes(IReadOnlyList<KeyStroke> strokes, KeyboardLayoutSnapshot? layout)
    {
        if (strokes.Count == 0)
        {
            return;
        }
        var inputs = new List<INPUT>(strokes.Count);
        foreach (KeyStroke stroke in strokes)
        {
            inputs.Add(StrokeInput(stroke, ref layout));
        }
        SendInputs(inputs);
    }

    private static INPUT StrokeInput(KeyStroke stroke, ref KeyboardLayoutSnapshot? layout)
    {
        PhysicalKey key = stroke.Key;
        KEYBD_EVENT_FLAGS up = stroke.IsDown ? 0 : KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
        if (!key.UsesVirtualKey)
        {
            KEYBD_EVENT_FLAGS extended = key.Extended ? KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY : 0;
            return KeyInput(0, key.ScanCode, KEYBD_EVENT_FLAGS.KEYEVENTF_SCANCODE | extended | up);
        }

        ushort scan = key.ScanCode;
        bool isExtended = key.Extended || InputMath.IsExtendedKey(key.VirtualKey);
        if (scan == 0)
        {
            layout ??= KeyboardLayoutSnapshot.ForForegroundWindow();
            (ushort mappedScan, bool mappedExtended) = InputMath.VirtualKeyScan(key.VirtualKey, layout.MapToScan(key.VirtualKey));
            scan = mappedScan;
            isExtended |= mappedExtended;
        }
        KEYBD_EVENT_FLAGS flags = isExtended ? KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY : 0;
        return KeyInput(key.VirtualKey, scan, flags | up);
    }

    private static MOUSE_EVENT_FLAGS ButtonFlag(MouseButton button, bool isDown) => (button, isDown) switch
    {
        (MouseButton.Left, true) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN,
        (MouseButton.Left, false) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP,
        (MouseButton.Right, true) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN,
        (MouseButton.Right, false) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP,
        (MouseButton.Middle, true) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN,
        _ => MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP,
    };

    private static INPUT MouseInput(int dx, int dy, uint mouseData, MOUSE_EVENT_FLAGS flags)
    {
        var input = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
        input.Anonymous.mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = mouseData, dwFlags = flags };
        return input;
    }

    private static INPUT KeyInput(ushort vk, ushort scan, KEYBD_EVENT_FLAGS flags)
    {
        var input = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
        input.Anonymous.ki = new KEYBDINPUT { wVk = (VIRTUAL_KEY)vk, wScan = scan, dwFlags = flags };
        return input;
    }

    private static void SendInputs(IReadOnlyList<INPUT> inputs)
    {
        if (inputs.Count == 0)
        {
            return;
        }
        // SendInput returns how many events were inserted. A value of 0 usually means UIPI blocked
        // the input (an elevated window has focus). That is not an error worth stopping the queue for.
        PInvoke.SendInput(inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private ScreenRect ActiveMonitor()
    {
        (int x, int y, int width, int height) = _activeMonitor();
        return new ScreenRect(x, y, width, height);
    }

    private static ScreenRect VirtualScreen() => new(
        PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN),
        PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN),
        PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN),
        PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN));
}
