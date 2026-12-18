namespace BatchVideoStudio.Models;

/// <summary>Probe result. Width/Height are display dimensions (rotation applied).</summary>
public sealed record MediaInfo(
    double Duration,
    int Width,
    int Height,
    double Fps,
    bool HasAudio,
    string? AudioCodec,
    string? VideoCodec)
{
    public double HeightRatio => Width > 0 ? (double)Height / Width : 16.0 / 9.0;
}

/// <summary>Result of the automatic cut-line detection (fractions of the frame height).</summary>
public sealed record LayoutResult(double Boundary, double SubtitleBottom, bool HasSubtitle, double Confidence)
{
    /// <summary>Where the replacement region starts: right under the subtitle if there is one,
    /// otherwise at the border above the presenter.</summary>
    public double CutY => HasSubtitle ? SubtitleBottom : Boundary;
}
