using Stegosaur.Core.Metrics;

namespace Stegosaur.Core.Probes;

public interface IPingRunner
{
    PingMetrics Metrics { get; }
    double? LastRttMs { get; }
    IReadOnlyList<double> GetRecentRtts(int count);
    Task RunAsync(CancellationToken ct);
}
