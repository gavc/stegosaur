using Stegosaur.Core.Metrics;
using Xunit;

namespace Stegosaur.Core.Tests.Metrics;

public sealed class TimingMetricsCalculatorTests
{
    [Fact]
    public void Calculate_UsesOnlySuccessfulDurations_ForLatencyStatistics()
    {
        var metrics = TimingMetricsCalculator.Calculate([100, 200, 300, 400], [true, false, true, true]);

        Assert.Equal(4, metrics.Count);
        Assert.Equal(3, metrics.SuccessCount);
        Assert.Equal(75.0, metrics.SuccessPercent, 3);
        Assert.NotNull(metrics.MinMs);
        Assert.NotNull(metrics.AvgMs);
        Assert.NotNull(metrics.P95Ms);
        Assert.NotNull(metrics.MaxMs);
        Assert.Equal(100.0, metrics.MinMs.Value, 3);
        Assert.Equal((100.0 + 300.0 + 400.0) / 3.0, metrics.AvgMs.Value, 3);
        Assert.Equal(400.0, metrics.P95Ms.Value, 3);
        Assert.Equal(400.0, metrics.MaxMs.Value, 3);
    }

    [Fact]
    public void Calculate_ReturnsNullLatencyMetrics_WhenNoCallsSucceed()
    {
        var metrics = TimingMetricsCalculator.Calculate([100, 200], [false, false]);

        Assert.Equal(2, metrics.Count);
        Assert.Equal(0, metrics.SuccessCount);
        Assert.Equal(0.0, metrics.SuccessPercent, 3);
        Assert.Null(metrics.MinMs);
        Assert.Null(metrics.AvgMs);
        Assert.Null(metrics.P95Ms);
        Assert.Null(metrics.MaxMs);
    }
}