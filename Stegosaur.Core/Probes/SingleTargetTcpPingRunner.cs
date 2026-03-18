using System.Net;
using System.Net.Sockets;
using Stegosaur.Core.Metrics;

namespace Stegosaur.Core.Probes;

public class SingleTargetTcpPingRunner : IPingRunner
{
    private readonly IPAddress _target;
    private readonly int _port;
    private readonly int _intervalMs;
    private readonly int _timeoutMs;
    private readonly int? _maxPings;
    private readonly List<double> _rtts = new();
    private int _sent;
    private int _received;

    public PingMetrics Metrics { get; private set; } = new(0, 0, 0, null, null, null, null, null, null, null, null);
    public double? LastRttMs { get; private set; }

    public SingleTargetTcpPingRunner(IPAddress target, int port, int intervalMs, int timeoutMs, int? maxPings = null)
    {
        _target = target;
        _port = port;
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
        while (!ct.IsCancellationRequested)
        {
            if (_maxPings.HasValue && _sent >= _maxPings.Value)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            _sent++;
            bool success = false;

            try
            {
                using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(_timeoutMs);

                await socket.ConnectAsync(_target, _port, timeoutCts.Token);
                sw.Stop();
                success = true;
            }
            catch
            {
                sw.Stop();
                success = false;
            }

            if (success)
            {
                _received++;
                double rtt = sw.Elapsed.TotalMilliseconds;
                LastRttMs = rtt;
                lock (_rtts)
                {
                    _rtts.Add(rtt);
                }
            }
            else
            {
                LastRttMs = null;
            }

            UpdateMetrics();

            try
            {
                var elapsed = sw.Elapsed;
                var delay = TimeSpan.FromMilliseconds(_intervalMs) - elapsed;
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, ct);
                }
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
