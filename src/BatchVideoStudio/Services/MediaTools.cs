using System.Globalization;
using System.Text.Json;
using System.Windows.Media.Imaging;
using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

/// <summary>Probing, thumbnails and raw frame extraction through FFmpeg/FFprobe.</summary>
public static class MediaTools
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv", ".flv", ".ts", ".mts", ".m2ts", ".3gp",
    };

    public const string FileDialogFilter =
        "ویدیو|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.m4v;*.wmv;*.flv;*.ts;*.mts;*.m2ts;*.3gp|همه فایل‌ها|*.*";

    public static bool IsVideoFile(string path) =>
        !string.IsNullOrWhiteSpace(path) && VideoExtensions.Contains(Path.GetExtension(path));

    /// <summary>Expands dropped/selected paths: folders are searched recursively for videos.</summary>
    public static List<string> ExpandPaths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                {
                    result.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories)
                        .Where(IsVideoFile)
                        .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase));
                }
                else if (File.Exists(p) && IsVideoFile(p))
                {
                    result.Add(p);
                }
            }
            catch
            {
                // inaccessible folder: skip
            }
        }
        return result;
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    public static async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        var args = new[]
        {
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path,
        };
        var (code, stdout, stderr) = await ProcessRunner.RunAsync(FFmpegPaths.FFprobe, args, ct).ConfigureAwait(false);
        if (code != 0 || stdout.Length == 0)
        {
            throw new InvalidOperationException("فایل ویدیویی قابل خواندن نیست: " + Path.GetFileName(path) +
                                                (string.IsNullOrWhiteSpace(stderr) ? "" : " — " + stderr.Trim()));
        }

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;

        double duration = 0;
        if (root.TryGetProperty("format", out var fmt))
        {
            duration = ReadDouble(fmt, "duration");
        }

        int width = 0, height = 0;
        double fps = 0, videoDuration = 0;
        bool hasAudio = false;
        string? audioCodec = null, videoCodec = null;
        bool foundVideo = false;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streams.EnumerateArray())
            {
                string type = ReadString(s, "codec_type") ?? "";
                if (type == "video" && !foundVideo)
                {
                    // skip cover-art pictures embedded in audio/video files
                    if (s.TryGetProperty("disposition", out var disp) &&
                        disp.TryGetProperty("attached_pic", out var ap) &&
                        ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1)
                    {
                        continue;
                    }
                    foundVideo = true;
                    width = ReadInt(s, "width");
                    height = ReadInt(s, "height");
                    videoCodec = ReadString(s, "codec_name");
                    fps = ParseRate(ReadString(s, "avg_frame_rate"));
                    if (fps <= 0 || fps > 240) fps = ParseRate(ReadString(s, "r_frame_rate"));
                    videoDuration = ReadDouble(s, "duration");

                    int rotation = 0;
                    if (s.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                    {
                        var rot = ReadString(tags, "rotate");
                        if (int.TryParse(rot, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)) rotation = r;
                    }
                    if (s.TryGetProperty("side_data_list", out var sdl) && sdl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sd in sdl.EnumerateArray())
                        {
                            if (sd.TryGetProperty("rotation", out var rv) && rv.ValueKind == JsonValueKind.Number)
                            {
                                rotation = (int)Math.Round(rv.GetDouble());
                            }
                        }
                    }
                    if (Math.Abs(rotation) % 180 == 90)
                    {
                        (width, height) = (height, width);
                    }
                }
                else if (type == "audio" && !hasAudio)
                {
                    hasAudio = true;
                    audioCodec = ReadString(s, "codec_name");
                }
            }
        }

        if (!foundVideo || width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("در این فایل تصویر ویدیویی پیدا نشد: " + Path.GetFileName(path));
        }
        if (duration <= 0) duration = videoDuration;
        if (duration <= 0)
        {
            throw new InvalidOperationException("مدت ویدیو مشخص نیست: " + Path.GetFileName(path));
        }
        if (fps <= 0 || fps > 240) fps = 30;
        return new MediaInfo(duration, width, height, fps, hasAudio, audioCodec, videoCodec);
    }

    /// <summary>Grabs one frame as a frozen bitmap (safe to hand to the UI thread).</summary>
    public static async Task<BitmapSource?> GrabFrameAsync(string path, double seconds, int width, CancellationToken ct = default)
    {
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-ss", F(Math.Max(0, seconds)), "-i", path,
            "-frames:v", "1", "-an", "-sn",
            "-vf", $"scale={width}:-2:flags=bilinear",
            "-c:v", "bmp", "-f", "image2pipe", "-",
        };
        var (code, stdout, _) = await ProcessRunner.RunAsync(FFmpegPaths.FFmpeg, args, ct).ConfigureAwait(false);
        if ((code != 0 || stdout.Length == 0) && seconds > 0)
        {
            // seeking past the end of short/broken files: retry with the first frame
            return await GrabFrameAsync(path, 0, width, ct).ConfigureAwait(false);
        }
        if (stdout.Length == 0) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(stdout);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Grabs one frame as 8-bit gray pixels (row-major, width*height bytes).</summary>
    public static async Task<byte[]?> GrabGrayAsync(string path, double seconds, int width, int height, CancellationToken ct = default)
    {
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-ss", F(Math.Max(0, seconds)), "-i", path,
            "-frames:v", "1", "-an", "-sn",
            "-vf", $"scale={width}:{height}:flags=area",
            "-pix_fmt", "gray", "-f", "rawvideo", "-",
        };
        var (code, stdout, _) = await ProcessRunner.RunAsync(FFmpegPaths.FFmpeg, args, ct).ConfigureAwait(false);
        if (code != 0 || stdout.Length < width * height) return null;
        return stdout;
    }

    private static double ParseRate(string? rate)
    {
        if (string.IsNullOrWhiteSpace(rate)) return 0;
        var parts = rate.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0)
        {
            return n / d;
        }
        return double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static string? ReadString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    private static double ReadDouble(JsonElement e, string name)
    {
        var s = ReadString(e, name);
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
    }

    private static int ReadInt(JsonElement e, string name)
    {
        var s = ReadString(e, name);
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public static string FormatDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                                 : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}
