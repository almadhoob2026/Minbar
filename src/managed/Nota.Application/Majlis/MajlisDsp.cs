// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// Offline analysis and clean-up for majlis recordings: steady-noise removal, chest-slap (latm)
// detection and the ends of sung phrases. Pure code on interleaved float samples; no engine
// types, any thread.

namespace Nota.Application.Majlis;

/// <summary>Chest slaps heard in a recording. Levels are dBFS.</summary>
public sealed record SlapReport(double Seconds, int Count, double PerMinute, double TypicalPeakDb, double LoudPeakDb, double[] Times);

/// <summary>The last word of a phrase and the pause after it, in seconds.</summary>
public readonly record struct PhraseEnd(double WordSeconds, double EndSeconds);

public static partial class MajlisDsp
{
    private const int N = 2048, Hop = 512;
    private const double DecisionDirected = 0.92, OverSubtract = 1.6, Release = 0.6;

    // ---- noise ----------------------------------------------------------------------------

    /// <summary>Mean noise power per bin from a passage that holds only noise.</summary>
    public static double[] NoiseFrom(ReadOnlySpan<float> x, int channels, long start, long frames)
    {
        long total = x.Length / channels;
        start = Math.Clamp(start, 0, total);
        frames = Math.Min(frames, total - start);
        if (frames < N * 4) throw new InvalidOperationException("The noise sample is too short: choose at least a quarter of a second.");
        var fft = new Fft(N);
        var w = Window();
        var sum = new double[N / 2 + 1];
        int count = 0;
        for (long at = start; at + N <= start + frames; at += Hop, count++) AddPower(x, channels, at, w, fft, sum);
        for (int k = 0; k < sum.Length; k++) sum[k] = sum[k] / count + 1e-14;
        return sum;
    }

    /// <summary>The noise estimated from the quietest twentieth of the recording.</summary>
    public static double[] NoiseOf(ReadOnlySpan<float> x, int channels)
    {
        long total = x.Length / channels;
        int picks = (int)Math.Clamp(total / N, 1, 6000);
        var at = new List<(double Energy, long Frame)>(picks);
        for (int i = 0; i < picks; i++)
        {
            long f = picks == 1 ? 0 : (long)(i * (double)Math.Max(0, total - N) / (picks - 1));
            double e = 0;
            for (long k = f; k < Math.Min(total, f + N); k++) { double m = Mono(x, channels, k); e += m * m; }
            if (e / N > 1e-12) at.Add((e, f));
        }
        var fft = new Fft(N);
        var w = Window();
        var sum = new double[N / 2 + 1];
        if (at.Count == 0) { Array.Fill(sum, 1e-14); return sum; }
        at.Sort((a, b) => a.Energy.CompareTo(b.Energy));
        int use = Math.Min(at.Count, Math.Max(8, at.Count / 20));
        for (int i = 0; i < use; i++) AddPower(x, channels, at[i].Frame, w, fft, sum);
        for (int k = 0; k < sum.Length; k++) sum[k] = sum[k] / use + 1e-14;
        return sum;
    }

    /// <summary>Lowers steady noise by up to <paramref name="amountDb"/> and hands the result to
    /// <paramref name="write"/> in blocks of interleaved frames, as long as the input.</summary>
    public static void RemoveNoise(float[] x, int channels, double[] noise, double amountDb, Action<float[], int> write,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        long total = x.Length / channels;
        double floor = Math.Pow(10, -Math.Abs(amountDb) / 20);
        int bins = N / 2 + 1;
        var fft = new Fft(N);
        var w = Window();
        var re = new double[channels][];
        var im = new double[channels][];
        for (int c = 0; c < channels; c++) { re[c] = new double[N]; im[c] = new double[N]; }
        var prior = new double[bins];
        var held = new double[bins];
        bool first = true;
        var acc = new double[N * channels];
        const int outFrames = Hop * 64;
        var buf = new float[outFrames * channels];
        int filled = 0;
        long frame = 0;
        for (long pos = -(N - Hop); pos < total; pos += Hop, frame++)
        {
            if ((frame & 255) == 0) { ct.ThrowIfCancellationRequested(); progress?.Report(Math.Max(0, pos) / (double)total); }
            for (int c = 0; c < channels; c++)
            {
                for (int i = 0; i < N; i++)
                {
                    long at = pos + i;
                    re[c][i] = at >= 0 && at < total ? x[at * channels + c] * w[i] : 0;
                    im[c][i] = 0;
                }
                fft.Forward(re[c], im[c]);
            }
            for (int k = 0; k < bins; k++)
            {
                double p = 0;
                for (int c = 0; c < channels; c++) p += re[c][k] * re[c][k] + im[c][k] * im[c][k];
                double post = p / channels / noise[k];
                double xi = DecisionDirected * prior[k] + (1 - DecisionDirected) * Math.Max(post / OverSubtract - 1, 0);
                double g = xi / (1 + xi);
                prior[k] = g * g * post;
                g = Math.Max(g, floor);
                // Open at once, close slowly: no watery sound.
                held[k] = first ? g : Math.Max(g, held[k] * Release + g * (1 - Release));
            }
            first = false;
            for (int c = 0; c < channels; c++)
            {
                for (int k = 0; k < bins; k++)
                {
                    re[c][k] *= held[k]; im[c][k] *= held[k];
                    if (k > 0 && k < N / 2) { re[c][N - k] = re[c][k]; im[c][N - k] = -im[c][k]; }
                }
                fft.Inverse(re[c], im[c]);
                for (int i = 0; i < N; i++) acc[i * channels + c] += re[c][i] * w[i] * 0.5;
            }
            for (int i = 0; i < Hop; i++)
            {
                long at = pos + i;
                if (at < 0 || at >= total) continue;
                for (int c = 0; c < channels; c++) buf[filled * channels + c] = (float)acc[i * channels + c];
                if (++filled == outFrames) { write(buf, filled); filled = 0; }
            }
            Array.Copy(acc, Hop * channels, acc, 0, (N - Hop) * channels);
            Array.Clear(acc, (N - Hop) * channels, Hop * channels);
        }
        if (filled > 0) write(buf, filled);
        progress?.Report(1);
    }

    // ---- slaps ----------------------------------------------------------------------------

    /// <summary>Finds slaps: sudden wide-band rises that lift the highs and the mids together (a
    /// consonant lifts only one of them).</summary>
    public static SlapReport FindSlaps(ReadOnlySpan<float> x, int channels, double rate)
    {
        int h = (int)Math.Round(rate / 100);
        long total = x.Length / channels;
        int n = (int)(total / h);
        if (n < 40) return new SlapReport(total / rate, 0, 0, -120, -120, []);
        OnePole hp1 = new(2500, rate, true), hp2 = new(2500, rate, true), lp1 = new(9000, rate, false);
        OnePole mh1 = new(350, rate, true), mh2 = new(350, rate, true), ml1 = new(1800, rate, false), ml2 = new(1800, rate, false);
        var high = new double[n];
        var mid = new double[n];
        var peak = new float[n];
        for (int i = 0; i < n; i++)
        {
            double a = 0, b = 0;
            float pk = 0;
            for (int j = 0; j < h; j++)
            {
                long f = (long)i * h + j;
                double m = Mono(x, channels, f);
                double u = lp1.Run(hp2.Run(hp1.Run(m)));
                double v = ml2.Run(ml1.Run(mh2.Run(mh1.Run(m))));
                a += u * u; b += v * v;
                for (int c = 0; c < channels; c++) pk = Math.Max(pk, Math.Abs(x[(int)(f * channels + c)]));
            }
            high[i] = 10 * Math.Log10(a / h + 1e-10);
            mid[i] = 10 * Math.Log10(b / h + 1e-10);
            peak[i] = pk;
        }
        double top = Percentile(high, 99.7);
        var times = new List<double>();
        var peaks = new List<double>();
        int last = -99;
        for (int i = 0; i < n; i++)
        {
            if (!(high[i] > top - 16 && Rise(high, i) > 13 && Rise(mid, i) > 9)) continue;
            bool apart = i - last > 18;
            last = i;
            if (!apart) continue;
            times.Add(i / 100.0);
            float pk = 0;
            for (int j = i; j < Math.Min(n, i + 8); j++) pk = Math.Max(pk, peak[j]);
            peaks.Add(Db(pk));
        }
        double seconds = total / rate;
        var p = peaks.ToArray();
        return new SlapReport(seconds, p.Length, p.Length * 60 / seconds,
            p.Length == 0 ? -120 : Percentile(p, 50), p.Length == 0 ? -120 : Percentile(p, 90), times.ToArray());
    }

    // How far a 10 ms step rises over the median of the 130 ms before it.
    private static double Rise(double[] v, int i)
    {
        Span<double> w = stackalloc double[13];
        for (int j = 0; j < 13; j++) w[j] = v[Math.Max(0, i - 15 + j)];
        w.Sort();
        return Math.Max(v[i], v[Math.Min(v.Length - 1, i + 1)]) - w[6];
    }

    // ---- phrase ends ----------------------------------------------------------------------

    /// <summary>The ends of phrases: a voice of at least 1.2 s followed by a pause of at least 0.7 s.</summary>
    public static PhraseEnd[] FindPhraseEnds(ReadOnlySpan<float> x, int channels, double rate, double gap = 0.7, double minimum = 1.2)
    {
        int h = (int)Math.Round(rate * 512 / 48000);
        long total = x.Length / channels;
        int m = (int)(total / h) + 1;
        var lev = new double[m];
        for (int i = 0; i < m; i++)
        {
            float pk = 0;
            for (long f = (long)i * h; f < Math.Min(total, (long)(i + 1) * h); f++)
                for (int c = 0; c < channels; c++) pk = Math.Max(pk, Math.Abs(x[(int)(f * channels + c)]));
            lev[i] = pk;
        }
        double r = rate / h;
        var e = new double[m];
        for (int i = 0; i < m; i++)
        {
            double s = 0;
            for (int j = -2; j <= 2; j++) if (i + j >= 0 && i + j < m) s += lev[i + j];
            e[i] = 20 * Math.Log10(s / 5 + 1e-6);
        }
        int wide = (int)(4 * r);
        var runs = new List<(int A, int B)>();
        int from = -1;
        double top = 0;
        for (int i = 0; i <= m; i++)
        {
            if (i < m && i % 20 == 0)
            {
                int a = Math.Max(0, i - wide), b = Math.Min(m, i + wide);
                top = Percentile(e.AsSpan(a, b - a).ToArray(), 90);
            }
            bool on = i < m && e[i] > top - 20 && e[i] > -50;
            if (on) { if (from < 0) from = i; continue; }
            if (from < 0) continue;
            if (runs.Count > 0 && from - runs[^1].B < 0.3 * r) runs[^1] = (runs[^1].A, i);
            else if (i - from > 0.08 * r) runs.Add((from, i));
            from = -1;
        }
        var ends = new List<PhraseEnd>();
        for (int i = 0; i < runs.Count; i++)
        {
            var (a, b) = runs[i];
            double next = i + 1 < runs.Count ? runs[i + 1].A : m + 10 * r;
            if (next - b < gap * r || b - a < minimum * r) continue;
            double word = Math.Min(1.4 * r, (b - a) * 0.5);
            ends.Add(new PhraseEnd((b - word) / r, b / r));
        }
        return ends.ToArray();
    }

    // ---- loudness -------------------------------------------------------------------------

    /// <summary>Integrated loudness (ITU-R BS.1770, gated). A mono recording counts as on both speakers.</summary>
    public static double Loudness(ReadOnlySpan<float> x, int channels, double rate)
    {
        int hop = (int)Math.Round(rate / 10);
        long total = x.Length / channels;
        int n = (int)(total / hop);
        if (n < 4) return -70;
        var step = new double[n];
        for (int c = 0; c < Math.Min(2, channels); c++)
        {
            var shelf = Biquad.KShelf(rate);
            var high = Biquad.KHigh(rate);
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int j = 0; j < hop; j++)
                {
                    double v = high.Run(shelf.Run(x[(int)(((long)i * hop + j) * channels + c)]));
                    s += v * v;
                }
                step[i] += s / hop * (channels == 1 ? 2 : 1);
            }
        }
        var blocks = new List<double>(n);
        for (int i = 0; i + 4 <= n; i++) blocks.Add((step[i] + step[i + 1] + step[i + 2] + step[i + 3]) / 4);
        double gate = Math.Pow(10, (-70 + 0.691) / 10);
        var loud = blocks.Where(b => b > gate).ToList();
        if (loud.Count == 0) return -70;
        double relative = loud.Average() * 0.1;
        return -0.691 + 10 * Math.Log10(loud.Where(b => b > relative).Average());
    }

    // ---- helpers --------------------------------------------------------------------------

    private static double Db(double v) => 20 * Math.Log10(Math.Max(v, 1e-6));

    private static double Mono(ReadOnlySpan<float> x, int channels, long frame)
    {
        double s = 0;
        for (int c = 0; c < channels; c++) s += x[(int)(frame * channels + c)];
        return s / channels;
    }

    private static void AddPower(ReadOnlySpan<float> x, int channels, long at, double[] w, Fft fft, double[] sum)
    {
        var re = new double[N];
        var im = new double[N];
        long total = x.Length / channels;
        for (int i = 0; i < N && at + i < total; i++) re[i] = Mono(x, channels, at + i) * w[i];
        fft.Forward(re, im);
        for (int k = 0; k < sum.Length; k++) sum[k] += re[k] * re[k] + im[k] * im[k];
    }

    private static double[] Window()
    {
        var w = new double[N];
        for (int i = 0; i < N; i++) w[i] = Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));
        return w;
    }

    private static double Percentile(double[] v, double p)
    {
        var s = (double[])v.Clone();
        Array.Sort(s);
        double at = p / 100 * (s.Length - 1);
        int i = (int)at;
        return i + 1 < s.Length ? s[i] + (s[i + 1] - s[i]) * (at - i) : s[i];
    }

    private struct OnePole
    {
        private readonly double _b0, _b1, _a1;
        private double _x, _y;
        public OnePole(double hz, double rate, bool high)
        {
            double n = Math.Tan(Math.PI * hz / rate), d = n + 1;
            _b0 = (high ? 1 : n) / d;
            _b1 = (high ? -1 : n) / d;
            _a1 = (n - 1) / d;
            _x = _y = 0;
        }
        public double Run(double v)
        {
            _y = _b0 * v + _b1 * _x - _a1 * _y;
            _x = v;
            return _y;
        }
    }

    private struct Biquad
    {
        private double _b0, _b1, _b2, _a1, _a2, _z1, _z2;
        public double Run(double v)
        {
            double y = _b0 * v + _z1;
            _z1 = _b1 * v - _a1 * y + _z2;
            _z2 = _b2 * v - _a2 * y;
            return y;
        }
        // The two K-weighting stages for any rate (the usual closed forms behind the BS.1770 table).
        public static Biquad KShelf(double rate)
        {
            double k = Math.Tan(Math.PI * 1681.974450955533 / rate), q = 0.7071752369554196;
            double vh = Math.Pow(10, 3.999843853973347 / 20), vb = Math.Pow(vh, 0.4996667741545416), a0 = 1 + k / q + k * k;
            return new Biquad { _b0 = (vh + vb * k / q + k * k) / a0, _b1 = 2 * (k * k - vh) / a0, _b2 = (vh - vb * k / q + k * k) / a0,
                _a1 = 2 * (k * k - 1) / a0, _a2 = (1 - k / q + k * k) / a0 };
        }
        public static Biquad KHigh(double rate)
        {
            double k = Math.Tan(Math.PI * 38.13547087602444 / rate), q = 0.5003270373238773, a0 = 1 + k / q + k * k;
            return new Biquad { _b0 = 1, _b1 = -2, _b2 = 1, _a1 = 2 * (k * k - 1) / a0, _a2 = (1 - k / q + k * k) / a0 };
        }
    }

    private sealed class Fft
    {
        private readonly int _n;
        private readonly double[] _cos, _sin;
        private readonly int[] _swap;
        public Fft(int n)
        {
            _n = n;
            _cos = new double[n / 2];
            _sin = new double[n / 2];
            for (int i = 0; i < n / 2; i++) (_sin[i], _cos[i]) = Math.SinCos(2 * Math.PI * i / n);
            _swap = new int[n];
            for (int i = 0, bits = (int)Math.Log2(n); i < n; i++)
            {
                int r = 0;
                for (int b = 0; b < bits; b++) if ((i >> b & 1) != 0) r |= 1 << (bits - 1 - b);
                _swap[i] = r;
            }
        }
        public void Forward(double[] re, double[] im) => Run(re, im, -1);
        public void Inverse(double[] re, double[] im)
        {
            Run(re, im, 1);
            for (int i = 0; i < _n; i++) { re[i] /= _n; im[i] /= _n; }
        }
        private void Run(double[] re, double[] im, int sign)
        {
            for (int i = 0; i < _n; i++)
            {
                int j = _swap[i];
                if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int size = 2; size <= _n; size <<= 1)
            {
                int half = size / 2, step = _n / size;
                for (int s = 0; s < _n; s += size)
                    for (int k = 0; k < half; k++)
                    {
                        double c = _cos[k * step], d = sign * _sin[k * step];
                        int a = s + k, b = a + half;
                        double tr = re[b] * c - im[b] * d, ti = re[b] * d + im[b] * c;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                    }
            }
        }
    }
}
