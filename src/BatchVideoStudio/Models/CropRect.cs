using System.Globalization;

namespace BatchVideoStudio.Models;

/// <summary>
/// The replacement region, as fractions (0..1) of the output frame.
/// Everything inside this rectangle is removed from the source video and
/// filled with the replacement clip; everything outside it is kept.
/// </summary>
public readonly record struct CropRect(double X, double Y, double W, double H)
{
    public const double MinSize = 0.02;

    /// <summary>Measured on the sample videos (480x854): the subtitle bar ends at row 601.</summary>
    public const double CutBelowSubtitle = 601.0 / 854.0;   // 0.7037

    /// <summary>Measured on the sample videos: the border above the presenter's head is at row 569.</summary>
    public const double CutAboveHead = 569.0 / 854.0;       // 0.6663

    public double Right => X + W;
    public double Bottom => Y + H;

    /// <summary>Full-width region from <paramref name="cutY"/> down to the bottom of the frame.</summary>
    public static CropRect BottomBand(double cutY) => FromEdges(0, cutY, 1, 1);

    public static CropRect Default => BottomBand(CutBelowSubtitle);

    public static CropRect FromEdges(double left, double top, double right, double bottom)
    {
        left = Math.Clamp(Sanitize(left), 0, 1 - MinSize);
        top = Math.Clamp(Sanitize(top), 0, 1 - MinSize);
        right = Math.Clamp(Sanitize(right, 1), left + MinSize, 1);
        bottom = Math.Clamp(Sanitize(bottom, 1), top + MinSize, 1);
        return new CropRect(left, top, right - left, bottom - top);
    }

    public CropRect Normalize() => FromEdges(X, Y, X + W, Y + H);

    public CropRect WithTop(double top) => FromEdges(X, Math.Min(top, Bottom - MinSize), Right, Bottom);
    public CropRect WithBottom(double bottom) => FromEdges(X, Y, Right, Math.Max(bottom, Y + MinSize));
    public CropRect WithLeft(double left) => FromEdges(Math.Min(left, Right - MinSize), Y, Right, Bottom);
    public CropRect WithRight(double right) => FromEdges(X, Y, Math.Max(right, X + MinSize), Bottom);

    public bool IsClose(CropRect other, double tolerance = 0.0015) =>
        Math.Abs(X - other.X) <= tolerance && Math.Abs(Y - other.Y) <= tolerance &&
        Math.Abs(W - other.W) <= tolerance && Math.Abs(H - other.H) <= tolerance;

    public string Describe() => string.Format(CultureInfo.InvariantCulture,
        "بالا {0:0.0}٪ · پایین {1:0.0}٪ · چپ {2:0.0}٪ · راست {3:0.0}٪", Y * 100, Bottom * 100, X * 100, Right * 100);

    public double[] ToEdges() => new[] { X, Y, Right, Bottom };

    public static CropRect FromEdgesArray(double[]? edges, CropRect fallback) =>
        edges is { Length: 4 } e ? FromEdges(e[0], e[1], e[2], e[3]) : fallback;

    private static double Sanitize(double v, double fallback = 0) =>
        double.IsFinite(v) ? v : fallback;
}
