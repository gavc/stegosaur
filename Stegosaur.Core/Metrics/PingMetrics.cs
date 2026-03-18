using System;
using System.Collections.Generic;
using System.Linq;

namespace Stegosaur.Core.Metrics;

public sealed record PingMetrics(
    int Sent,
    int Received,
    double LossPercent,
    double? MinRttMs,
    double? AvgRttMs,
    double? MaxRttMs,
    double? P95RttMs,
    double? StdDevRttMs,
    double? AvgJitterMs,
    double? P95JitterMs,
    double? MaxJitterMs
);

public static class PingMetricsCalculator
{
    public static PingMetrics Calculate(IReadOnlyList<long?> roundTripTimesMs)
    {
        var sent = roundTripTimesMs.Count;
        var receivedRtts = roundTripTimesMs.Where(x => x.HasValue).Select(x => (double)x!.Value).ToArray();
        var received = receivedRtts.Length;

        var lossPercent = sent == 0 ? 0 : 100.0 * (sent - received) / sent;

        double? min = received == 0 ? null : receivedRtts.Min();
        double? max = received == 0 ? null : receivedRtts.Max();
        double? avg = received == 0 ? null : receivedRtts.Average();
        double? p95 = received == 0 ? null : Percentile(receivedRtts, 0.95);
        double? stddev = received <= 1 ? null : StdDev(receivedRtts);

        // Jitter definition: absolute difference between successive successful RTTs.
        var jitterSeries = new List<double>();
        double? prev = null;
        foreach (var v in roundTripTimesMs)
        {
            if (!v.HasValue)
            {
                continue;
            }

            var current = (double)v.Value;
            if (prev.HasValue)
            {
                jitterSeries.Add(Math.Abs(current - prev.Value));
            }
            prev = current;
        }

        double? avgJitter = jitterSeries.Count == 0 ? null : jitterSeries.Average();
        double? p95Jitter = jitterSeries.Count == 0 ? null : Percentile(jitterSeries.ToArray(), 0.95);
        double? maxJitter = jitterSeries.Count == 0 ? null : jitterSeries.Max();

        return new PingMetrics(
            Sent: sent,
            Received: received,
            LossPercent: lossPercent,
            MinRttMs: min,
            AvgRttMs: avg,
            MaxRttMs: max,
            P95RttMs: p95,
            StdDevRttMs: stddev,
            AvgJitterMs: avgJitter,
            P95JitterMs: p95Jitter,
            MaxJitterMs: maxJitter);
    }

    private static double Percentile(double[] values, double p)
    {
        if (values.Length == 0)
        {
            return double.NaN;
        }

        Array.Sort(values);
        var n = values.Length;

        // Nearest-rank percentile.
        var rank = (int)Math.Ceiling(p * n);
        rank = Math.Clamp(rank, 1, n);
        return values[rank - 1];
    }

    private static double StdDev(double[] values)
    {
        var mean = values.Average();
        var sumSq = 0.0;
        foreach (var v in values)
        {
            var d = v - mean;
            sumSq += d * d;
        }
        return Math.Sqrt(sumSq / (values.Length - 1));
    }
}
