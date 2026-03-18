using System.Net;
using System.Net.NetworkInformation;
using Stegosaur.Core.Metrics;

namespace Stegosaur.Core.Probes;

public class SingleTargetPingRunner : IPingRunner
{
    private readonly IPAddress _target;
    private readonly int _intervalMs;
    private readonly int _timeoutMs;
    private readonly int? _maxPings;
    private readonly List<double> _rtts = new();
    private int _sent;
    private int _received;
    
    public PingMetrics Metrics { get; private set; } = new(0, 0, 0, null, null, null, null, null, null, null, null);
    public double? LastRttMs { get; private set; }

    public SingleTargetPingRunner(IPAddress target, int intervalMs, int timeoutMs, int? maxPings = null)
    {
        _target = target;
        _intervalMs = intervalMs;
        _timeoutMs = timeoutMs;
        _maxPings = maxPings;
    }

    public IReadOnlyList<double> GetRecentRtts(int count)
    {
        lock (_rtts)
        {
            if (_rtts.Count == 0) return Array.Empty<double>();
            return _rtts.TakeLast(count).ToList();
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var ping = new Ping();
        var buffer = new byte[32];

        while (!ct.IsCancellationRequested)
        {
            if (_maxPings.HasValue && _sent >= _maxPings.Value)
            {
                break;
            }

            try
            {
                _sent++;
                var reply = await ping.SendPingAsync(_target, _timeoutMs, buffer);
                
                if (reply.Status == IPStatus.Success)
                {
                    _received++;
                    LastRttMs = reply.RoundtripTime;
                    lock (_rtts)
                    {
                        _rtts.Add(reply.RoundtripTime);
                    }
                }
                else
                {
                    LastRttMs = null;
                }
                
                UpdateMetrics();
            }
            catch
            {
                // Ignore errors, just count as loss (sent incremented, received not)
                LastRttMs = null;
                UpdateMetrics();
            }

            try
            {
                await Task.Delay(_intervalMs, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void UpdateMetrics()
    {
        lock (_rtts)
        {
            double loss = _sent > 0 ? (double)(_sent - _received) / _sent * 100.0 : 0;
            double? min = _rtts.Count > 0 ? _rtts.Min() : null;
            double? max = _rtts.Count > 0 ? _rtts.Max() : null;
            double? avg = _rtts.Count > 0 ? _rtts.Average() : null;
            double? stdDev = CalculateStdDev(_rtts, avg);
            double? jitter = CalculateJitter(_rtts);

            Metrics = new PingMetrics(
                _sent,
                _received,
                loss,
                min,
                avg,
                max,
                null, // P95
                stdDev, // StdDev
                jitter,
                null, // P95 Jitter
                null  // Max Jitter
            );
        }
    }

    private double? CalculateStdDev(List<double> rtts, double? avg)
    {
        if (rtts.Count < 2 || avg == null) return null;
        double sumSqDiff = rtts.Sum(r => Math.Pow(r - avg.Value, 2));
        return Math.Sqrt(sumSqDiff / rtts.Count);
    }

    private double? CalculateJitter(List<double> rtts)
    {
        if (rtts.Count < 2) return null;
        double sumDiff = 0;
        for (int i = 1; i < rtts.Count; i++)
        {
            sumDiff += Math.Abs(rtts[i] - rtts[i - 1]);
        }
        return sumDiff / (rtts.Count - 1);
    }
}
