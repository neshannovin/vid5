using System.Globalization;
using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

public sealed class ExportSettings
{
    public int Width { get; init; } = 1080;
    public int Height { get; init; } = 1920;
    public int Fps { get; init; } = 30;
    public EncoderKind Encoder { get; init; } = EncoderKind.X264;
    public QualityLevel Quality { get; init; } = QualityLevel.Balanced;
    public AudioMode Audio { get; init; } = AudioMode.Original;
    public int Parallel { get; init; } = 2;
    public int ThreadsPerJob { get; init; } = 0;
    public bool LowPriority { get; init; } = true;
}

public sealed class ExportJob
{
    public required string SourcePath { get; init; }
    public required MediaInfo SourceInfo { get; init; }
    public required string ReplacementPath { get; init; }
    public required MediaInfo ReplacementInfo { get; init; }
    public required CropRect Crop { get; init; }
    public double ReplacementStart { get; init; }
    public bool LoopReplacement { get; init; }
    public required string OutputPath { get; init; }
    public object? Tag { get; init; }
}

/// <summary>Pixel rectangle of the replacement region in the output frame (all values even).</summary>
public readonly record struct PixelRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;

    public static PixelRect From(CropRect c, int frameW, int frameH)
    {
        int x = CommandBuilder.EvenRound(c.X * frameW);
        int y = CommandBuilder.EvenRound(c.Y * frameH);
        int r = CommandBuilder.EvenRound(c.Right * frameW);
        int b = CommandBuilder.EvenRound(c.Bottom * frameH);
        // snap to the frame edges so a band never leaves a 2px sliver
        if (x <= 2) x = 0;
        if (y <= 2) y = 0;
        if (frameW - r <= 2) r = frameW;
        if (frameH - b <= 2) b = frameH;
        r = Math.Clamp(r, x + 2, frameW);
        b = Math.Clamp(b, y + 2, frameH);
        return new PixelRect(x, y, r - x, b - y);
    }
}

/// <summary>Builds the FFmpeg argument list for one video.</summary>
public static class CommandBuilder
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static int EvenRound(double v) => Math.Max(0, (int)Math.Round(v / 2.0, MidpointRounding.AwayFromZero) * 2);
    public static int EvenFloor(double v) => Math.Max(0, (int)Math.Floor(v / 2.0) * 2);
    private static int EvenAtLeast(int v, int min = 16) => Math.Max(min, v - v % 2);
    private static string F(double v) => v.ToString("0.###", Inv);
    private static string I(int v) => v.ToString(Inv);

    public static List<string> Build(ExportJob job, ExportSettings s, EncoderKind encoder, string outputPath)
    {
        int W = EvenAtLeast(s.Width), H = EvenAtLeast(s.Height);
        int fps = Math.Clamp(s.Fps, 1, 120);
        var px = PixelRect.From(job.Crop, W, H);

        var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
        int decodeThreads = s.ThreadsPerJob > 0 ? Math.Clamp(s.ThreadsPerJob / 2, 1, 4) : 0;
        if (s.ThreadsPerJob > 0)
        {
            a.Add("-filter_complex_threads");
            a.Add(I(Math.Clamp(s.ThreadsPerJob, 1, 4)));
        }

        // input 0: the source video
        if (decodeThreads > 0) { a.Add("-threads"); a.Add(I(decodeThreads)); }
        a.Add("-i"); a.Add(job.SourcePath);

        // input 1: the replacement clip (looped when shorter, or started at a random point)
        if (job.LoopReplacement)
        {
            a.Add("-stream_loop"); a.Add("-1");
        }
        else if (job.ReplacementStart > 0.01)
        {
            a.Add("-ss"); a.Add(F(job.ReplacementStart));
        }
        if (decodeThreads > 0) { a.Add("-threads"); a.Add(I(decodeThreads)); }
        a.Add("-i"); a.Add(job.ReplacementPath);

        a.Add("-filter_complex"); a.Add(BuildGraph(job, W, H, fps, px, encoder));
        a.Add("-map"); a.Add("[v]");

        AddAudio(a, job, s.Audio);
        AddEncoder(a, encoder, s.Quality, s.ThreadsPerJob);

        a.Add("-g"); a.Add(I(fps * 2));
        a.Add("-t"); a.Add(F(job.SourceInfo.Duration));
        a.Add("-max_muxing_queue_size"); a.Add("2048");
        a.Add("-movflags"); a.Add("+faststart");
        a.Add("-progress"); a.Add("pipe:1");
        a.Add("-nostats");
        a.Add(outputPath);
        return a;
    }

    /// <summary>
    /// Filter graph. The common case (full-width region touching the bottom) is
    /// built with vstack: only the kept top part of the source is cropped and
    /// scaled, so nothing that is thrown away is ever scaled or composited.
    /// </summary>
    public static string BuildGraph(ExportJob job, int W, int H, int fps, PixelRect px, EncoderKind encoder)
    {
        string common = $"setsar=1,fps={I(fps)},format=yuv420p";
        string outFmt = encoder == EncoderKind.Qsv ? ",format=nv12" : "";
        string rep = $"[1:v]{CoverCrop(job.ReplacementInfo, px.W, px.H)},scale={I(px.W)}:{I(px.H)}:flags=bicubic,{common}[rep]";

        bool fullWidth = px.X == 0 && px.W == W;

        if (fullWidth && px.Y == 0 && px.H == H)
        {
            // the whole frame is replaced
            return $"[1:v]{CoverCrop(job.ReplacementInfo, W, H)},scale={I(W)}:{I(H)}:flags=bicubic,{common}{outFmt}[v]";
        }
        if (fullWidth && px.Bottom == H)
        {
            // keep the top, replace the bottom (default: cut right under the subtitle)
            string keep = $"[0:v]{SourceCropForRows(job.SourceInfo, W, H, 0, px.Y)},scale={I(W)}:{I(px.Y)}:flags=bicubic,{common}[keep]";
            return $"{keep};{rep};[keep][rep]vstack=inputs=2:shortest=1{outFmt}[v]";
        }
        if (fullWidth && px.Y == 0)
        {
            // keep the bottom, replace the top
            string keep = $"[0:v]{SourceCropForRows(job.SourceInfo, W, H, px.Bottom, H)},scale={I(W)}:{I(H - px.Bottom)}:flags=bicubic,{common}[keep]";
            return $"{keep};{rep};[rep][keep]vstack=inputs=2:shortest=1{outFmt}[v]";
        }
        // generic rectangle: overlay on the full frame
        string baseChain = $"[0:v]scale={I(W)}:{I(H)}:force_original_aspect_ratio=increase:flags=bicubic,crop={I(W)}:{I(H)},{common}[base]";
        return $"{baseChain};{rep};[base][rep]overlay={I(px.X)}:{I(px.Y)}:shortest=1{outFmt}[v]";
    }

    /// <summary>
    /// The source is shown "cover"-scaled into W x H. Returns a crop (in source
    /// pixels) of exactly the rows [rowStart, rowEnd) of that output frame.
    /// </summary>
    public static string SourceCropForRows(MediaInfo src, int W, int H, int rowStart, int rowEnd)
    {
        double sw = src.Width, sh = src.Height;
        double scale = Math.Max(W / sw, H / sh);
        double ox = (sw * scale - W) / 2.0;
        double oy = (sh * scale - H) / 2.0;

        int cx = EvenFloor(ox / scale);
        int cy = EvenFloor((oy + rowStart) / scale);
        int cw = EvenRound(W / scale);
        int ch = EvenRound((rowEnd - rowStart) / scale);
        cw = Math.Max(2, Math.Min(cw, EvenFloor(sw - cx)));
        ch = Math.Max(2, Math.Min(ch, EvenFloor(sh - cy)));
        return $"crop={I(cw)}:{I(ch)}:{I(cx)}:{I(cy)}";
    }

    /// <summary>Centre crop of the replacement clip to the aspect ratio of the target box.</summary>
    public static string CoverCrop(MediaInfo m, int targetW, int targetH)
    {
        double w = m.Width, h = m.Height;
        if (w <= 0 || h <= 0)
        {
            return $"scale={I(targetW)}:{I(targetH)}:force_original_aspect_ratio=increase,crop={I(targetW)}:{I(targetH)}";
        }
        double ar = (double)targetW / targetH;
        double cw, ch;
        if (w / h > ar) { ch = h; cw = h * ar; }
        else { cw = w; ch = w / ar; }
        int iw = Math.Max(2, Math.Min(EvenRound(cw), EvenFloor(w)));
        int ih = Math.Max(2, Math.Min(EvenRound(ch), EvenFloor(h)));
        int ix = EvenFloor((w - iw) / 2.0);
        int iy = EvenFloor((h - ih) / 2.0);
        return $"crop={I(iw)}:{I(ih)}:{I(ix)}:{I(iy)}";
    }

    private static void AddAudio(List<string> a, ExportJob job, AudioMode mode)
    {
        if (mode == AudioMode.None)
        {
            a.Add("-an");
            return;
        }
        if (mode == AudioMode.Replacement && job.ReplacementInfo.HasAudio)
        {
            a.AddRange(new[] { "-map", "1:a:0", "-c:a", "aac", "-b:a", "192k" });
            return;
        }
        if (!job.SourceInfo.HasAudio)
        {
            a.Add("-an");
            return;
        }
        a.Add("-map"); a.Add("0:a:0");
        string codec = (job.SourceInfo.AudioCodec ?? "").ToLowerInvariant();
        if (codec is "aac" or "mp3")
        {
            // original audio is copied untouched: no decoding, no quality loss
            a.Add("-c:a"); a.Add("copy");
        }
        else
        {
            a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        }
    }

    public static void AddEncoder(List<string> a, EncoderKind encoder, QualityLevel q, int threads)
    {
        switch (encoder)
        {
            case EncoderKind.Nvenc:
                a.AddRange(new[]
                {
                    "-c:v", "h264_nvenc",
                    "-preset", q switch { QualityLevel.Fast => "p2", QualityLevel.High => "p6", _ => "p4" },
                    "-tune", "hq", "-rc", "vbr",
                    "-cq", q switch { QualityLevel.Fast => "26", QualityLevel.High => "20", _ => "23" },
                    "-b:v", "0", "-pix_fmt", "yuv420p",
                });
                break;
            case EncoderKind.Qsv:
                a.AddRange(new[]
                {
                    "-c:v", "h264_qsv",
                    "-preset", q switch { QualityLevel.Fast => "veryfast", QualityLevel.High => "medium", _ => "faster" },
                    "-global_quality", q switch { QualityLevel.Fast => "26", QualityLevel.High => "20", _ => "23" },
                });
                break;
            case EncoderKind.Amf:
                string qp = q switch { QualityLevel.Fast => "24", QualityLevel.High => "19", _ => "22" };
                string qpP = q switch { QualityLevel.Fast => "26", QualityLevel.High => "21", _ => "24" };
                a.AddRange(new[]
                {
                    "-c:v", "h264_amf",
                    "-quality", q switch { QualityLevel.Fast => "speed", QualityLevel.High => "quality", _ => "balanced" },
                    "-rc", "cqp", "-qp_i", qp, "-qp_p", qpP, "-pix_fmt", "yuv420p",
                });
                break;
            default:
                a.AddRange(new[]
                {
                    "-c:v", "libx264",
                    "-preset", q switch { QualityLevel.Fast => "veryfast", QualityLevel.High => "medium", _ => "faster" },
                    "-crf", q switch { QualityLevel.Fast => "23", QualityLevel.High => "19", _ => "21" },
                    "-pix_fmt", "yuv420p",
                });
                if (threads > 0) { a.Add("-threads"); a.Add(I(threads)); }
                break;
        }
    }
}
