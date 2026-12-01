using DeskBridge.Agent.Mac.Displays;

namespace DeskBridge.Agent.Mac.Input;

/// <summary>One step of typing text: a key (Return, Tab) or a run of UTF-16 units posted as one Unicode key event.</summary>
public readonly record struct TextStep(ushort Key, string? Text);

/// <summary>Pure coordinate, wheel and text math for <see cref="MacInputInjector"/>.</summary>
public static class MacInputMath
{
    /// <summary>A Unicode key event carries at most this many UTF-16 units (<c>CGEventKeyboardSetUnicodeString</c>).</summary>
    public const int MaxUnicodeRun = 20;

    /// <summary>A normalized 0..1 position on the display to a global point. 1.0 lands on the last point, not past it.</summary>
    public static (double X, double Y) NormalizedToPoint(double x, double y, MacDisplay display)
    {
        double nx = double.IsFinite(x) ? Math.Clamp(x, 0, 1) : 0;
        double ny = double.IsFinite(y) ? Math.Clamp(y, 0, 1) : 0;
        return (display.X + Math.Min(nx * display.PointWidth, LastX(display)),
                display.Y + Math.Min(ny * display.PointHeight, LastY(display)));
    }

    /// <summary>The pointer moved by a delta in display pixels (what the controller works in), kept on the display.</summary>
    public static (double X, double Y) RelativeTarget(double currentX, double currentY, int dx, int dy, MacDisplay display) =>
        (Math.Clamp(currentX + dx / display.ScaleX, display.X, display.X + LastX(display)),
         Math.Clamp(currentY + dy / display.ScaleY, display.Y, display.Y + LastY(display)));

    /// <summary>
    /// Splits text into steps: LF becomes Return, TAB becomes Tab, CR is dropped, and the rest goes out in runs of at
    /// most <see cref="MaxUnicodeRun"/> units that never split a surrogate pair.
    /// </summary>
    public static IReadOnlyList<TextStep> PlanText(string text)
    {
        var steps = new List<TextStep>();
        var run = new System.Text.StringBuilder(MaxUnicodeRun);
        void Flush()
        {
            if (run.Length == 0) return;
            steps.Add(new TextStep(0, run.ToString()));
            run.Clear();
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r') continue;
            if (c is '\n' or '\t')
            {
                Flush();
                steps.Add(new TextStep(c == '\n' ? MacKeyCodes.Return : MacKeyCodes.Tab, null));
                continue;
            }
            bool pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (run.Length + (pair ? 2 : 1) > MaxUnicodeRun) Flush();
            run.Append(c);
            if (pair) run.Append(text[++i]);
        }
        Flush();
        return steps;
    }

    private static double LastX(MacDisplay d) => Math.Max(0, d.PointWidth - 1 / d.ScaleX);

    private static double LastY(MacDisplay d) => Math.Max(0, d.PointHeight - 1 / d.ScaleY);
}

/// <summary>
/// Wheel notches (browser sign: positive scrolls down or right) to whole Core Graphics scroll lines (positive scrolls up
/// or left), keeping the fraction for the next event so slow trackpad scrolling still adds up.
/// </summary>
public sealed class ScrollAccumulator(double linesPerNotch = ScrollAccumulator.DefaultLinesPerNotch)
{
    /// <summary>Windows scrolls 3 lines per notch by default; this matches it.</summary>
    public const double DefaultLinesPerNotch = 3;

    private double _x;
    private double _y;

    public (int Vertical, int Horizontal) Add(double notchesX, double notchesY)
    {
        if (double.IsFinite(notchesY)) _y -= notchesY * linesPerNotch;
        if (double.IsFinite(notchesX)) _x -= notchesX * linesPerNotch;
        int vertical = (int)Math.Truncate(Math.Clamp(_y, -10_000, 10_000));
        int horizontal = (int)Math.Truncate(Math.Clamp(_x, -10_000, 10_000));
        _y -= vertical;
        _x -= horizontal;
        return (vertical, horizontal);
    }
}
