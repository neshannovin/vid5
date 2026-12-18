using System.Diagnostics;
using System.Globalization;
using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

/// <summary>
/// Runs the export jobs in parallel (bounded), with progress per job,
/// low process priority, automatic fallback from a failing hardware encoder
/// to x264, and atomic output (written to a .partial file, renamed at the end).
/// </summary>
public sealed class ExportEngine
{
    private readonly ExportSettings _settings;
    private readonly Action<string> _log;

    public ExportEngine(ExportSettings settings, Action<string> log)
    {
        _settings = settings;
        _log = log;
    }

    public sealed record Summary(int Succeeded, int Failed, bool Cancelled);

    public async Task<Summary> RunAsync(
        IReadOnlyList<ExportJob> jobs,
        Action<ExportJob, double, double> onProgress,         // job, fraction 0..1, speed (x realtime)
        Action<ExportJob, JobState, string?> onState,
        CancellationToken ct)
    {
        int ok = 0, failed = 0;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, _settings.Parallel),
            CancellationToken = ct,
        };

        try
        {
            await Parallel.ForEachAsync(jobs, options, async (job, token) =>
            {
                onState(job, JobState.Running, null);
                try
                {
                    await RunWithFallbackAsync(job, onProgress, token).ConfigureAwait(false);
                    Interlocked.Increment(ref ok);
                    onState(job, JobState.Done, null);
                }
                catch (OperationCanceledException)
                {
                    onState(job, JobState.Cancelled, null);
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    onState(job, JobState.Failed, ex.Message);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new Summary(ok, failed, true);
        }
        return new Summary(ok, failed, ct.IsCancellationRequested);
    }

    private async Task RunWithFallbackAsync(ExportJob job, Action<ExportJob, double, double> onProgress, CancellationToken ct)
    {
        var encoder = _settings.Encoder == EncoderKind.Auto ? EncoderKind.X264 : _settings.Encoder;
        try
        {
            await RunOneAsync(job, encoder, onProgress, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && encoder != EncoderKind.X264)
        {
            _log($"⚠ {Path.GetFileName(job.SourcePath)}: {EncoderProbe.DisplayName(encoder)} خطا داد؛ دوباره با پردازنده انجام می‌شود. ({FirstLine(ex.Message)})");
            onProgress(job, 0, 0);
            await RunOneAsync(job, EncoderKind.X264, onProgress, ct).ConfigureAwait(false);
        }
    }

    private async Task RunOneAsync(ExportJob job, EncoderKind encoder, Action<ExportJob, double, double> onProgress, CancellationToken ct)
    {
        string dir = Path.GetDirectoryName(job.OutputPath) ?? ".";
        Directory.CreateDirectory(dir);
        string temp = Path.Combine(dir, Path.GetFileNameWithoutExtension(job.OutputPath) + ".partial.mp4");
        TryDelete(temp);

        var args = CommandBuilder.Build(job, _settings, encoder, temp);
        try
        {
            var (code, error) = await RunFfmpegAsync(args, job.SourceInfo.Duration,
                (f, speed) => onProgress(job, f, speed), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (code != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                    ? $"FFmpeg با کد {code} متوقف شد."
                    : error.Trim());
            }
            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
            {
                throw new InvalidOperationException("فایل خروجی ساخته نشد.");
            }
            if (File.Exists(job.OutputPath)) File.Delete(job.OutputPath);
            File.Move(temp, job.OutputPath);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private async Task<(int Code, string Error)> RunFfmpegAsync(
        List<string> args, double duration, Action<double, double> progress, CancellationToken ct)
    {
        var errors = new Queue<string>();
        double lastSpeed = 0;
        using var p = new Process { StartInfo = ProcessRunner.CreateStartInfo(FFmpegPaths.FFmpeg, args) };
        p.OutputDataReceived += (_, e) =>
        {
            var line = e.Data;
            if (string.IsNullOrEmpty(line)) return;
            int eq = line.IndexOf('=');
            if (eq <= 0) return;
            string key = line.Substring(0, eq).Trim();
            string value = line.Substring(eq + 1).Trim();
            if (key == "speed")
            {
                var v = value.TrimEnd('x', 'X');
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var sp)) lastSpeed = sp;
            }
            else if (key == "out_time_us" || key == "out_time_ms")
            {
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                {
                    double f = duration > 0 ? Math.Clamp(us / 1_000_000.0 / duration, 0, 1) : 0;
                    progress(f, lastSpeed);
                }
            }
        };
        p.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (errors)
            {
                errors.Enqueue(e.Data);
                while (errors.Count > 12) errors.Dequeue();
            }
        };

        p.Start();
        if (_settings.LowPriority) ProcessRunner.TryLowerPriority(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using (ct.Register(() => ProcessRunner.TryKill(p)))
        {
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        string err;
        lock (errors) err = string.Join(Environment.NewLine, errors);
        return (p.ExitCode, err);
    }

    private static string FirstLine(string s)
    {
        var line = s.Split('\n', 2)[0].Trim();
        return line.Length > 140 ? line[..140] + "…" : line;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // file still locked: ignore
        }
    }
}

public static class OutputNaming
{
    public static string Reserve(string folder, string sourcePath, string suffix, ISet<string> reserved)
    {
        Directory.CreateDirectory(folder);
        string stem = Path.GetFileNameWithoutExtension(sourcePath);
        foreach (var c in Path.GetInvalidFileNameChars()) suffix = suffix.Replace(c, '_');
        string candidate = Path.Combine(folder, $"{stem}{suffix}.mp4");
        int n = 2;
        while (File.Exists(candidate) || reserved.Contains(candidate))
        {
            candidate = Path.Combine(folder, $"{stem}{suffix}_{n}.mp4");
            n++;
        }
        reserved.Add(candidate);
        return candidate;
    }
}
