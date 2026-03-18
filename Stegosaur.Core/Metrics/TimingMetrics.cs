using System;
using System.Linq;

namespace Stegosaur.Core.Metrics;

public sealed record TimingMetrics(
    int Count,
    int SuccessCount,
    double SuccessPercent,
    double? MinMs,
    double? AvgMs,
    double? P95Ms,
    double? MaxMs
);

public static class TimingMetricsCalculator
{
    public static TimingMetrics Calculate(IReadOnlyList<long> durationsMs, IReadOnlyList<bool> successFlags)
    {
        var count = Math.Min(durationsMs.Count, successFlags.Count);
        if (count == 0)
        {
            return new TimingMetrics(0, 0, 0, null, null, null, null);
        }

        var successCount = 0;
        var successes = new double[count];
        var idx = 0;

        for (var i = 0; i < count; i++)
        {
            if (successFlags[i])
            {
                successCount++;
                successes[idx++] = durationsMs[i];
            }
        }

        if (idx == 0)
        {
            return new TimingMetrics(count, 0, 0, null, null, null, null);
        }

        Array.Resize(ref successes, idx);

        var min = successes.Min();
        var max = successes.Max();
        var avg = successes.Average();
        var p95 = Percentile(successes, 0.95);
        var successPercent = 100.0 * successCount / count;

        return new TimingMetrics(count, successCount, successPercent, min, avg, p95, max);
    }

    private static double Percentile(double[] values, double p)
    {
        Array.Sort(values);
        var n = values.Length;
        var rank = (int)Math.Ceiling(p * n);
        rank = Math.Clamp(rank, 1, n);
        return values[rank - 1];
    }
}
