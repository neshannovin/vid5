using System.Text;
using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

/// <summary>
/// Headless end-to-end check used by the GitHub workflow:
/// BatchVideoStudio.exe --selftest &lt;folder with src.mp4 and rep.mp4&gt;
/// Probes, detects, exports three layouts with the bundled FFmpeg and verifies the outputs.
/// </summary>
public static class SelfTest
{
    public static async Task<int> RunAsync(string dir)
    {
        var log = new StringBuilder();
        int code = 0;
        try
        {
            string src = Path.Combine(dir, "src.mp4");
            string rep = Path.Combine(dir, "rep.mp4");
            log.AppendLine("ffmpeg: " + FFmpegPaths.FFmpeg);
            log.AppendLine("ffprobe: " + FFmpegPaths.FFprobe);

            var si = await MediaTools.ProbeAsync(src);
            var ri = await MediaTools.ProbeAsync(rep);
            log.AppendLine($"source: {si}");
            log.AppendLine($"replacement: {ri}");

            var thumb = await MediaTools.GrabFrameAsync(src, 1, 320);
            log.AppendLine("thumbnail: " + (thumb != null ? $"{thumb.PixelWidth}x{thumb.PixelHeight}" : "FAILED"));
            if (thumb == null) code = 1;

            var layout = await LayoutDetector.DetectAsync(src, si);
            log.AppendLine("layout: " + (layout?.ToString() ?? "none (expected for synthetic video)"));

            var encoders = await EncoderProbe.DetectAsync();
            log.AppendLine("encoders: " + string.Join(", ", encoders));

            var cases = new (CropRect Crop, string Name, AudioMode Audio)[]
            {
                (CropRect.Default, "bottom_band", AudioMode.Original),
                (CropRect.FromEdges(0, 0, 1, 0.3), "top_band", AudioMode.None),
                (CropRect.FromEdges(0.1, 0.2, 0.9, 0.6), "rectangle", AudioMode.Replacement),
            };

            foreach (var c in cases)
            {
                var job = new ExportJob
                {
                    SourcePath = src,
                    SourceInfo = si,
                    ReplacementPath = rep,
                    ReplacementInfo = ri,
                    Crop = c.Crop,
                    LoopReplacement = ri.Duration < si.Duration + 0.05,
                    OutputPath = Path.Combine(dir, $"out_{c.Name}.mp4"),
                };
                var settings = new ExportSettings
                {
                    Width = 720,
                    Height = 1280,
                    Fps = 30,
                    Encoder = EncoderKind.X264,
                    Quality = QualityLevel.Fast,
                    Audio = c.Audio,
                    Parallel = 1,
                    ThreadsPerJob = 2,
                    LowPriority = false,
                };
                var args = CommandBuilder.Build(job, settings, EncoderKind.X264, job.OutputPath);
                log.AppendLine($"[{c.Name}] ffmpeg " + string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));

                string? error = null;
                var engine = new ExportEngine(settings, m => log.AppendLine("  " + m));
                var summary = await engine.RunAsync(new[] { job }, (_, _, _) => { },
                    (_, state, err) => { if (state == JobState.Failed) error = err; }, CancellationToken.None);
                if (summary.Succeeded != 1)
                {
                    log.AppendLine($"[{c.Name}] FAILED: {error}");
                    code = 1;
                    continue;
                }
                var oi = await MediaTools.ProbeAsync(job.OutputPath);
                bool ok = oi.Width == 720 && oi.Height == 1280 && Math.Abs(oi.Duration - si.Duration) < 0.5;
                log.AppendLine($"[{c.Name}] output: {oi} -> {(ok ? "OK" : "WRONG")}");
                if (!ok) code = 1;
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("FAIL: " + ex);
            code = 1;
        }
        log.AppendLine(code == 0 ? "SELFTEST PASSED" : "SELFTEST FAILED");
        try
        {
            File.WriteAllText(Path.Combine(dir, "selftest.log"), log.ToString(), Encoding.UTF8);
        }
        catch
        {
            // nothing else we can do
        }
        return code;
    }
}
