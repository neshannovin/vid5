using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

/// <summary>
/// Finds the horizontal border between the clip at the top and the presenter
/// at the bottom, and a subtitle bar sitting on that border. Tuned on the
/// sample videos: without subtitle the border is at row 569/854; with a
/// subtitle the bar spans rows 569..601 and the cut goes right under it.
/// </summary>
public static class LayoutDetector
{
    private const int AnalysisWidth = 480;

    public static async Task<LayoutResult?> DetectAsync(string path, MediaInfo info, CancellationToken ct = default, int samples = 12)
    {
        const int W = AnalysisWidth;
        int H = (int)Math.Round(W * info.HeightRatio / 2.0) * 2;
        if (H < 120 || info.Duration <= 0) return null;

        var frames = new List<byte[]>(samples);
        for (int s = 0; s < samples; s++)
        {
            ct.ThrowIfCancellationRequested();
            double t = info.Duration * (0.04 + 0.92 * s / (samples - 1));
            var bytes = await MediaTools.GrabGrayAsync(path, t, W, H, ct).ConfigureAwait(false);
            if (bytes != null) frames.Add(bytes);
        }
        if (frames.Count < 3) return null;
        return Analyze(frames, W, H);
    }

    /// <summary>Pure analysis step (separated for testing).</summary>
    public static LayoutResult? Analyze(IReadOnlyList<byte[]> frames, int W, int H)
    {
        int n = frames.Count;
        int x0 = (int)(W * 0.08), x1 = (int)(W * 0.92);
        int rows = H - 1;

        // mean absolute vertical gradient per row, per frame
        var grads = new double[n][];
        for (int f = 0; f < n; f++)
        {
            var px = frames[f];
            var g = new double[rows];
            for (int r = 0; r < rows; r++)
            {
                int a = r * W, b = (r + 1) * W;
                long sum = 0;
                for (int x = x0; x < x1; x++) sum += Math.Abs(px[b + x] - px[a + x]);
                g[r] = (double)sum / (x1 - x0);
            }
            grads[f] = g;
        }

        // median over frames: static borders survive, moving content does not
        var med = new double[rows];
        var tmp = new double[n];
        for (int r = 0; r < rows; r++)
        {
            for (int f = 0; f < n; f++) tmp[f] = grads[f][r];
            med[r] = Median(tmp);
        }

        int lo = (int)(H * 0.30);
        int hi = Math.Min((int)(H * 0.90), rows);
        if (hi - lo < 10) return null;
        int i = ArgMax(med, lo, hi);
        double conf = med[i] / (Median(med[lo..hi]) + 1e-6);
        if (conf < 3.0) return null;

        int b0 = i + 1; // first row below the strongest step
        int need = Math.Max(2, (int)(n * 0.4));
        int mL0 = (int)(W * 0.06), mL1 = (int)(W * 0.12);
        int mR0 = (int)(W * 0.88), mR1 = (int)(W * 0.94);

        // Frames in which a dark bar ends exactly at row y2 with brighter content below.
        int BarBelow(int y2)
        {
            int count = 0;
            foreach (var px in frames)
            {
                var above = new Accumulator();
                for (int r = Math.Max(y2 - 2, 0); r <= y2 && r < H; r++)
                {
                    above.AddRow(px, r, W, mL0, mL1);
                    above.AddRow(px, r, W, mR0, mR1);
                }
                var below = new Accumulator();
                for (int r = y2 + 3; r < y2 + 6 && r < H; r++) below.AddRow(px, r, W, x0, x1);
                if (above.Count > 0 && below.Count > 0 && above.Mean < 110 && below.Mean - above.Mean > 45) count++;
            }
            return count;
        }

        // Frames in which rows near top..bot are a flat dark bar at the left/right margins.
        int BarInterior(int top, int bot)
        {
            int count = 0;
            foreach (var px in frames)
            {
                var acc = new Accumulator();
                int rowCount = 0;
                for (int r = Math.Max(top + 3, 0); r < top + 6 && r < H; r++)
                {
                    rowCount++;
                    acc.AddRow(px, r, W, mL0, mL1);
                    acc.AddRow(px, r, W, mR0, mR1);
                }
                for (int r = Math.Max(bot - 3, 0); r < bot && r < H; r++)
                {
                    rowCount++;
                    acc.AddRow(px, r, W, mL0, mL1);
                    acc.AddRow(px, r, W, mR0, mR1);
                }
                if (rowCount < 4) continue;
                if (acc.Mean < 110 && acc.Std < 22) count++;
            }
            return count;
        }

        // Case A: the strongest edge is the bottom edge of a subtitle bar lying
        // on the lower section; the clip border is a few rows above it.
        if (BarBelow(i) >= need)
        {
            int aLo = Math.Max(i - (int)(H * 0.05), 0);
            int aHi = Math.Max(i - (int)(H * 0.033), 1);
            if (aHi > aLo)
            {
                int j = ArgMax(med, aLo, aHi);
                if (BarInterior(j + 1, i) >= need)
                {
                    return new LayoutResult((j + 1) / (double)H, b0 / (double)H, true, conf);
                }
            }
        }

        // Case B: the strongest edge is the clip border, a subtitle bar may follow it.
        int sLo = b0 + (int)(H * 0.025);
        int sHi = Math.Min(Math.Min(b0 + (int)(H * 0.05), H - 8), rows);
        if (sHi > sLo)
        {
            int y2 = ArgMax(med, sLo, sHi);
            if (BarBelow(y2) >= need && BarInterior(b0, y2) >= need)
            {
                return new LayoutResult(b0 / (double)H, (y2 + 1) / (double)H, true, conf);
            }
        }
        return new LayoutResult(b0 / (double)H, b0 / (double)H, false, conf);
    }

    private static int ArgMax(double[] values, int from, int to)
    {
        int best = from;
        for (int k = from + 1; k < to; k++)
        {
            if (values[k] > values[best]) best = k;
        }
        return best;
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0) return 0;
        var copy = (double[])values.Clone();
        Array.Sort(copy);
        int m = copy.Length / 2;
        return copy.Length % 2 == 1 ? copy[m] : (copy[m - 1] + copy[m]) / 2.0;
    }

    private struct Accumulator
    {
        private double _sum;
        private double _sumSq;
        public int Count { get; private set; }

        public void AddRow(byte[] px, int row, int width, int c0, int c1)
        {
            int off = row * width;
            for (int x = c0; x < c1; x++)
            {
                double v = px[off + x];
                _sum += v;
                _sumSq += v * v;
                Count++;
            }
        }

        public readonly double Mean => Count > 0 ? _sum / Count : 0;

        public readonly double Std
        {
            get
            {
                if (Count == 0) return 0;
                double mean = _sum / Count;
                return Math.Sqrt(Math.Max(0, _sumSq / Count - mean * mean));
            }
        }
    }
}
