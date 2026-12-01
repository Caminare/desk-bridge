using System.Text.Json;

namespace DeskBridge.Agent.Core.Streaming;

/// <summary>Part of the active monitor in normalized coordinates (0..1), as <c>host:region</c> sends it.</summary>
public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    /// <summary>
    /// Reads <c>[x, y, w, h]</c>. Returns null for <c>null</c> or anything malformed (not four finite numbers,
    /// empty size), which means the whole monitor.
    /// </summary>
    public static NormalizedRect? FromJson(JsonElement rect)
    {
        if (rect.ValueKind != JsonValueKind.Array || rect.GetArrayLength() != 4) return null;
        Span<double> v = stackalloc double[4];
        int i = 0;
        foreach (JsonElement e in rect.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Number || !e.TryGetDouble(out double d) || !double.IsFinite(d)) return null;
            v[i++] = d;
        }
        if (v[2] <= 0 || v[3] <= 0) return null;
        return new NormalizedRect(v[0], v[1], v[2], v[3]);
    }
}

/// <summary>
/// Zoom-aware streaming (T12): turns the requested region into the monitor crop to capture, or null to stream
/// the whole monitor. The crop is streamed with the same pixel budget as the whole monitor would be, so it gets
/// more stream pixels per monitor pixel.
/// </summary>
public static class RegionCrop
{
    /// <summary>Smallest crop edge, monitor pixels.</summary>
    public const int MinSize = 64;

    /// <summary>A crop covering at least this share of the monitor's area is not worth a separate stream.</summary>
    public const double WholeScreenShare = 0.8;

    public static PixelRect? Compute(NormalizedRect? request, int sourceWidth, int sourceHeight, int maxWidth)
    {
        if (request is not { } r || sourceWidth <= 0 || sourceHeight <= 0) return null;

        // The whole monitor already streams unscaled: a crop cannot add detail.
        var (fullW, _) = StreamSizer.Compute(maxWidth, sourceWidth, sourceHeight);
        if (fullW >= sourceWidth) return null;

        var (x0, x1) = Axis(r.X, r.Width, sourceWidth);
        var (y0, y1) = Axis(r.Y, r.Height, sourceHeight);
        long area = (long)(x1 - x0) * (y1 - y0);
        if (area >= WholeScreenShare * sourceWidth * sourceHeight) return null;
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>One axis in monitor pixels: clamped to the monitor, rounded outward, grown to <see cref="MinSize"/> around its centre.</summary>
    private static (int Start, int End) Axis(double start, double length, int size)
    {
        double a = Math.Clamp(start, 0, 1), b = Math.Clamp(start + length, 0, 1);
        int lo = (int)Math.Floor(a * size), hi = (int)Math.Ceiling(b * size);
        lo = Math.Clamp(lo, 0, size);
        hi = Math.Clamp(hi, 0, size);
        int min = Math.Min(MinSize, size);
        if (hi - lo < min)
        {
            int centre = (lo + hi) / 2;
            lo = Math.Clamp(centre - min / 2, 0, size - min);
            hi = lo + min;
        }
        return (lo, hi);
    }
}
