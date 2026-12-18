using System.Diagnostics;

namespace BatchVideoStudio.Services;

/// <summary>Locates the FFmpeg binaries shipped next to the application.</summary>
public static class FFmpegPaths
{
    private static string? _ffmpeg;
    private static string? _ffprobe;

    public static string FFmpeg => _ffmpeg ??= Find("ffmpeg.exe");
    public static string FFprobe => _ffprobe ??= Find("ffprobe.exe");

    private static string Find(string exe)
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "ffmpeg", exe),
            Path.Combine(baseDir, exe),
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var c = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(c)) return c;
            }
            catch
            {
                // ignore malformed PATH entries
            }
        }
        throw new FileNotFoundException($"{exe} پیدا نشد. لطفاً برنامه را دوباره نصب کنید.");
    }
}

/// <summary>Small helper to run a console process without a window and collect its output.</summary>
public static class ProcessRunner
{
    public static ProcessStartInfo CreateStartInfo(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    public static void TryLowerPriority(Process p)
    {
        try
        {
            p.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            // process may already have exited
        }
    }

    public static void TryKill(Process p)
    {
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>Runs a process and returns (exit code, stdout bytes, stderr text).</summary>
    public static async Task<(int Code, byte[] Stdout, string Stderr)> RunAsync(
        string exe, IEnumerable<string> args, CancellationToken ct = default, bool lowPriority = true)
    {
        using var p = new Process { StartInfo = CreateStartInfo(exe, args) };
        p.Start();
        if (lowPriority) TryLowerPriority(p);

        using var registration = ct.Register(() => TryKill(p));
        using var ms = new MemoryStream();
        var outTask = p.StandardOutput.BaseStream.CopyToAsync(ms);
        var errTask = p.StandardError.ReadToEndAsync();
        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        await p.WaitForExitAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, ms.ToArray(), errTask.Result);
    }
}
