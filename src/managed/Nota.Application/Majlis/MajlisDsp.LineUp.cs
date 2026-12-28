// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// Lining up two recordings of the same majlis. Each microphone hears a little of what the other one
// does, so both have the same attacks (words, slaps) at the same moments, whatever their tone and
// level. The attacks in 16 bands are correlated over the whole length, then to about a millisecond
// in windows spread over the part both cover.

namespace Nota.Application.Majlis;

/// <param name="LagSeconds">When a sound comes in the first recording minus when it comes in the second.</param>
/// <param name="Certainty">The best match against the next best one elsewhere: 1 is a guess, 2 and more is sure.</param>
/// <param name="DriftSeconds">How much the lag changes from the start to the end of the shared part (two machines whose clocks differ).</param>
public sealed record LineUp(double LagSeconds, double Certainty, double DriftSeconds);

public static partial class MajlisDsp
{
    private const int LineRate = 16000, Bands = 16;

    public static LineUp FindLineUp(ReadOnlySpan<float> a, int channelsA, double rateA, ReadOnlySpan<float> b, int channelsB, double rateB)
    {
        float[] x = Downsample(a, channelsA, rateA), y = Downsample(b, channelsB, rateB);
        const int hop = LineRate / 100;                 // 10 ms
        float[][] p = Attacks(x, 0, x.Length, hop, 512), q = Attacks(y, 0, y.Length, hop, 512);
        int n = p[0].Length, m = q[0].Length;
        if (n < 300 || m < 300) return new LineUp(0, 0, 0);

        int size = 1;
        while (size < n + m) size <<= 1;
        var fft = new Fft(size);
        var re = new double[size];
        var im = new double[size];
        var gate = new object();
        Parallel.For(0, Bands, new ParallelOptions { MaxDegreeOfParallelism = 4 }, k =>
        {
            // Two real signals in one transform; their cross spectrum from its two halves.
            var u = new double[size];
            var v = new double[size];
            Normal(p[k], u);
            Normal(q[k], v);
            fft.Forward(u, v);
            lock (gate)
                for (int i = 0; i < size; i++)
                {
                    int j = (size - i) & (size - 1);
                    double ar = (u[i] + u[j]) / 2, ai = (v[i] - v[j]) / 2, br = (v[i] + v[j]) / 2, bi = (u[j] - u[i]) / 2;
                    re[i] += ar * br + ai * bi;
                    im[i] += ai * br - ar * bi;
                }
        });
        fft.Inverse(re, im);
        double At(int lag) => re[lag & (size - 1)];
        int best = 0;
        double top = double.MinValue, next = double.MinValue;
        // At least three seconds must overlap.
        for (int lag = -(m - 300); lag <= n - 300; lag++) if (At(lag) > top) (top, best) = (At(lag), lag);
        for (int lag = -(m - 300); lag <= n - 300; lag++) if (Math.Abs(lag - best) > 30) next = Math.Max(next, At(lag));
        double certainty = next > 0 ? top / next : top > 0 ? 99 : 0;

        // Closer: 20 s windows at 1 ms steps, spread over the shared part.
        const int fine = LineRate / 1000, reach = 250, length = LineRate * 20;
        long from = Math.Max(0, (long)best * hop), to = Math.Min(x.Length, y.Length + (long)best * hop);
        int count = (int)Math.Clamp((to - from) / length, 1, 9);
        int span = (int)Math.Min(length, to - from) - 2 * reach * fine;
        var lags = new List<double>();
        for (int w = 0; w < count && span > LineRate; w++)
        {
            long at = from + reach * fine + (count == 1 ? 0 : (to - from - length) * w / (count - 1));
            float[][] s = Attacks(x, at, span, fine, 256), t = Attacks(y, at - (long)best * hop - reach * fine, span + 2 * reach * fine, fine, 256);
            var sum = new double[2 * reach + 1];
            Parallel.For(0, sum.Length, d =>
            {
                double c = 0;
                for (int k = 0; k < Bands; k++)
                {
                    float[] one = s[k], two = t[k];
                    int shared = Math.Min(one.Length, two.Length - d);
                    float part = 0;
                    for (int i = 0; i < shared; i++) part += one[i] * two[i + d];
                    c += part;
                }
                sum[d] = c;
            });
            int peak = Array.IndexOf(sum, sum.Max());
            if (peak is 0 || peak == sum.Length - 1) continue;
            double l = sum[peak - 1], c0 = sum[peak], r = sum[peak + 1], bend = l - 2 * c0 + r;
            lags.Add(best * 0.01 - (peak - reach + (bend < 0 ? 0.5 * (l - r) / bend : 0)) / 1000);
        }
        if (lags.Count == 0) return new LineUp(best * 0.01, certainty, 0);
        double drift = 0;
        if (lags.Count >= 6)
        {
            int third = lags.Count / 3;
            drift = Middle(lags.Skip(lags.Count - third)) - Middle(lags.Take(third));
        }
        return new LineUp(Middle(lags), certainty, drift);
    }

    private static double Middle(IEnumerable<double> v)
    {
        var s = v.Order().ToArray();
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }

    private static void Normal(float[] v, double[] into)
    {
        double mean = v.Average(), power = 0;
        foreach (float f in v) power += (f - mean) * (f - mean);
        double scale = power > 0 ? 1 / Math.Sqrt(power) : 0;
        for (int i = 0; i < v.Length; i++) into[i] = (v[i] - mean) * scale;
    }

    private static float[] Downsample(ReadOnlySpan<float> x, int channels, double rate)
    {
        double step = rate / LineRate;
        long frames = x.Length / channels;
        var y = new float[(int)(frames / step)];
        for (int i = 0; i < y.Length; i++)
        {
            long s = (long)(i * step), e = Math.Min(frames, Math.Max(s + 1, (long)((i + 1) * step)));
            double sum = 0;
            for (long f = s; f < e; f++) sum += Mono(x, channels, f);
            y[i] = (float)(sum / (e - s));
        }
        return y;
    }

    /// <summary>How fast each band's level rises, one value a step.</summary>
    private static float[][] Attacks(float[] x, long start, long length, int hop, int n)
    {
        int steps = (int)Math.Max(1, (length - n) / hop);
        var edges = new int[Bands + 1];
        for (int k = 0; k <= Bands; k++) edges[k] = (int)Math.Round(150 * Math.Pow(7000.0 / 150, k / (double)Bands) * n / LineRate);
        for (int k = 1; k <= Bands; k++) edges[k] = Math.Max(edges[k], edges[k - 1] + 1);
        var window = new double[n];
        for (int i = 0; i < n; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        var rise = new float[Bands][];
        for (int k = 0; k < Bands; k++) rise[k] = new float[steps];
        var fft = new Fft(n);
        int back = Math.Max(1, LineRate / 100 / hop);   // the rise over 10 ms, whatever the step
        Parallel.For(0, (steps + 4095) / 4096, part =>
        {
            var re = new double[n];
            var im = new double[n];
            int first = part * 4096;
            var past = new double[back][];
            for (int i = 0; i < back; i++) past[i] = new double[Bands];
            for (int s = Math.Max(0, first - back); s < Math.Min(steps, first + 4096); s++)
            {
                long at = start + (long)s * hop;
                for (int i = 0; i < n; i++) (re[i], im[i]) = (at + i >= 0 && at + i < x.Length ? x[at + i] * window[i] : 0, 0);
                fft.Forward(re, im);
                var then = past[s % back];
                for (int k = 0; k < Bands; k++)
                {
                    double e = 1e-7;
                    for (int j = edges[k]; j < edges[k + 1]; j++) e += re[j] * re[j] + im[j] * im[j];
                    double level = Math.Log(e);
                    if (s >= first && s >= back) rise[k][s] = (float)Math.Max(0, level - then[k]);
                    then[k] = level;
                }
            }
        });
        return rise;
    }
}
