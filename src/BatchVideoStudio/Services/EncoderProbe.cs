using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

/// <summary>Detects which hardware H.264 encoders really work on this PC.</summary>
public static class EncoderProbe
{
    public static async Task<HashSet<EncoderKind>> DetectAsync(CancellationToken ct = default)
    {
        var result = new HashSet<EncoderKind> { EncoderKind.X264 };
        var candidates = new[] { EncoderKind.Nvenc, EncoderKind.Qsv, EncoderKind.Amf };
        var tasks = candidates.Select(async kind => (kind, ok: await TestAsync(kind, ct).ConfigureAwait(false))).ToList();
        foreach (var t in await Task.WhenAll(tasks).ConfigureAwait(false))
        {
            if (t.ok) result.Add(t.kind);
        }
        return result;
    }

    public static EncoderKind Best(HashSet<EncoderKind> available)
    {
        foreach (var k in new[] { EncoderKind.Nvenc, EncoderKind.Qsv, EncoderKind.Amf })
        {
            if (available.Contains(k)) return k;
        }
        return EncoderKind.X264;
    }

    public static string DisplayName(EncoderKind k) => k switch
    {
        EncoderKind.Nvenc => "NVIDIA NVENC",
        EncoderKind.Qsv => "Intel Quick Sync",
        EncoderKind.Amf => "AMD AMF",
        EncoderKind.X264 => "پردازنده (x264)",
        _ => "خودکار",
    };

    private static async Task<bool> TestAsync(EncoderKind kind, CancellationToken ct)
    {
        try
        {
            var args = new List<string>
            {
                "-hide_banner", "-nostdin", "-loglevel", "error",
                "-f", "lavfi", "-i", "color=c=black:s=320x240:r=30:d=0.3",
            };
            if (kind == EncoderKind.Qsv)
            {
                args.Add("-vf"); args.Add("format=nv12");
            }
            CommandBuilder.AddEncoder(args, kind, QualityLevel.Balanced, 0);
            args.AddRange(new[] { "-frames:v", "8", "-f", "null", "-" });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var (code, _, _) = await ProcessRunner.RunAsync(FFmpegPaths.FFmpeg, args, timeout.Token, lowPriority: false)
                .ConfigureAwait(false);
            return code == 0;
        }
        catch
        {
            return false;
        }
    }
}
