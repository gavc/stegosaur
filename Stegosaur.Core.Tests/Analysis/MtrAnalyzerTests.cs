using System.Net;
using Stegosaur.Core.Analysis;
using Stegosaur.Core.Metrics;
using Stegosaur.Core.Probes;
using Xunit;

namespace Stegosaur.Core.Tests.Analysis;

public sealed class MtrAnalyzerTests
{
    [Fact]
    public void Analyze_RecognizesIntermediateReplyLoss_WhenDestinationIsClean()
    {
        var hops = new List<MtrHopStatus>
        {
            CreateHop(1, "192.168.1.1", [4, 5, 4, 5, 4, 5, 4, 5, 4, 5]),
            CreateHop(2, "116.255.1.1", [11, 10, 11, 10, 11, 10, 11, 10, 11, 10]),
            CreateHop(3, "27.122.114.220", [12, 11, 13, 12, 12, 11, 12, 13, 12, 11]),
            CreateHop(4, "103.200.13.104", [27, 27, null, 26, null, 29, 27, null, 26, 28]),
            CreateHop(5, "27.122.122.199", [25, 25, 26, 25, 24, 25, 25, 26, 25, 24]),
            CreateHop(6, "192.178.97.141", [25, 26, 25, 26, 25, 26, 25, 26, 25, 26]),
            CreateHop(7, "142.250.212.135", [25, 25, 26, 25, 25, 26, 25, 26, 25, 25]),
            CreateHop(8, "8.8.8.8", [24, 24, 25, 24, 24, 25, 24, 25, 24, 24], isDestination: true),
        };

        var report = MtrAnalyzer.Analyze(hops);

        Assert.Equal(IssueSeverity.Good, report.OverallSeverity);
        Assert.Equal("Path looks healthy end-to-end", report.Headline);
        Assert.Contains(report.Findings, finding =>
            finding.HopNumber == 4 &&
            finding.Message.Contains("control-plane policing", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Analyze_RecognizesRealDownstreamLoss_WhenDestinationAlsoLosesTraffic()
    {
        var hops = new List<MtrHopStatus>
        {
            CreateHop(1, "192.168.1.1", [2, 2, 2, 3, 2, 2, 2, 3, 2, 2]),
            CreateHop(2, "10.0.0.1", [8, 8, 8, 9, 8, 8, 8, 9, 8, 8]),
            CreateHop(3, "203.0.113.1", [20, 21, null, 20, null, 21, 20, null, 20, 21]),
            CreateHop(4, "203.0.113.2", [22, 22, null, 23, null, 22, 23, null, 22, 23]),
            CreateHop(5, "198.51.100.10", [24, 25, null, 24, null, 25, 24, null, 24, 25], isDestination: true),
        };

        var report = MtrAnalyzer.Analyze(hops);

        Assert.Equal("End-to-end loss is present", report.Headline);
        Assert.Contains(report.Findings, finding =>
            finding.HopNumber == 3 &&
            finding.Message.Contains("real downstream packet loss", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Analyze_PreservesWarningSeverity_WhenLatencyJumpPersistsToDestination()
    {
        var hops = new List<MtrHopStatus>
        {
            CreateHop(1, "192.168.1.1", [4, 5, 4, 5, 4, 5, 4, 5, 4, 5]),
            CreateHop(2, "10.0.0.1", [8, 9, 8, 9, 8, 9, 8, 9, 8, 9]),
            CreateHop(3, "203.0.113.1", [66, 68, 67, 69, 66, 68, 67, 69, 66, 68]),
            CreateHop(4, "198.51.100.10", [69, 70, 69, 71, 69, 70, 69, 71, 69, 70], isDestination: true),
        };

        var report = MtrAnalyzer.Analyze(hops);

        Assert.Equal(IssueSeverity.Warning, report.OverallSeverity);
        Assert.Equal("Path shows degradations to investigate", report.Headline);
        Assert.Contains(report.Findings, finding =>
            finding.HopNumber == 3 &&
            finding.Severity == IssueSeverity.Warning &&
            finding.Message.Contains("Latency steps up by about", StringComparison.OrdinalIgnoreCase));
    }

    private static MtrHopStatus CreateHop(int hopNumber, string address, IReadOnlyList<long?> samples, bool isDestination = false)
    {
        var ip = IPAddress.Parse(address);
        var lastSample = samples.LastOrDefault(sample => sample.HasValue);

        return new MtrHopStatus
        {
            HopNumber = hopNumber,
            Address = ip,
            Hostname = ip.ToString(),
            Metrics = PingMetricsCalculator.Calculate(samples),
            LastRttMs = lastSample,
            IsDestination = isDestination,
            HasAnyReply = samples.Any(sample => sample.HasValue),
            HasAddressVariance = false
        };
    }
}