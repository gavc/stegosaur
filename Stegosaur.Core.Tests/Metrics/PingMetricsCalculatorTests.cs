using Stegosaur.Core.Metrics;
using Xunit;

namespace Stegosaur.Core.Tests.Metrics;

public sealed class PingMetricsCalculatorTests
{
    [Fact]
    public void Calculate_ComputesLossLatencyAndJitter_FromSuccessfulSamplesOnly()
    {
        var metrics = PingMetricsCalculator.Calculate([10, 20, null, 40]);

        Assert.Equal(4, metrics.Sent);
        Assert.Equal(3, metrics.Received);
        Assert.Equal(25.0, metrics.LossPercent, 3);
        Assert.NotNull(metrics.MinRttMs);
        Assert.NotNull(metrics.AvgRttMs);
        Assert.NotNull(metrics.MaxRttMs);
        Assert.NotNull(metrics.P95RttMs);
        Assert.NotNull(metrics.AvgJitterMs);
        Assert.NotNull(metrics.P95JitterMs);
        Assert.NotNull(metrics.MaxJitterMs);
        Assert.NotNull(metrics.StdDevRttMs);
        Assert.Equal(10.0, metrics.MinRttMs.Value, 3);
        Assert.Equal(70.0 / 3.0, metrics.AvgRttMs.Value, 3);
        Assert.Equal(40.0, metrics.MaxRttMs.Value, 3);
        Assert.Equal(40.0, metrics.P95RttMs.Value, 3);
        Assert.Equal(15.0, metrics.AvgJitterMs.Value, 3);
        Assert.Equal(20.0, metrics.P95JitterMs.Value, 3);
        Assert.Equal(20.0, metrics.MaxJitterMs.Value, 3);
    }

    [Fact]
    public void Calculate_ReturnsNullLatencyMetrics_WhenNoSamplesSucceed()
    {
        var metrics = PingMetricsCalculator.Calculate([null, null, null]);

        Assert.Equal(3, metrics.Sent);
        Assert.Equal(0, metrics.Received);
        Assert.Equal(100.0, metrics.LossPercent, 3);
        Assert.Null(metrics.MinRttMs);
        Assert.Null(metrics.AvgRttMs);
        Assert.Null(metrics.MaxRttMs);
        Assert.Null(metrics.P95RttMs);
        Assert.Null(metrics.StdDevRttMs);
        Assert.Null(metrics.AvgJitterMs);
        Assert.Null(metrics.P95JitterMs);
        Assert.Null(metrics.MaxJitterMs);
    }
}