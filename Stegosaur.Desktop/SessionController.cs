using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using Stegosaur.Core.Diagnostics;
using Stegosaur.Core.Metrics;
using Stegosaur.Core.Net;
using Stegosaur.Core.Net.Wifi;
using Stegosaur.Core.Probes;
using Stegosaur.Core.Reporting;
using Stegosaur.Core.Targets;

namespace Stegosaur.Desktop;

public sealed class SessionController
{
    private const int MaxPingSamplesPerTarget = 5000;

    private readonly ObservableCollection<PingProbeSample> _samples;
    private readonly ConcurrentDictionary<IPAddress, ConcurrentQueue<PingProbeSample>> _byTarget = new();

    private readonly List<DnsProbeSample> _dnsSamples = new();
    private readonly List<TcpConnectProbeSample> _tcpSamples = new();
    private readonly List<HttpProbeSample> _httpSamples = new();
    private readonly List<TracerouteResult> _tracerouteResults = new();
    private List<Task> _tracerouteTasks = new();
    private MtrSession? _mtrSession;

    private Task? _dnsProducer;
    private Task? _dnsConsumer;
    private Task? _tcpProducer;
    private Task? _tcpConsumer;
    private Task? _httpProducer;
    private Task? _httpConsumer;
    private Task? _ispDetectionTask;

    private CancellationTokenSource? _cts;
    private Task? _producer;
    private Task? _consumer;

    public SessionController(ObservableCollection<PingProbeSample> samples)
    {
        _samples = samples;
    }

    public bool IsRunning => _cts != null;

    public DateTimeOffset? SessionStartedUtc { get; private set; }
    public EnvironmentSnapshot? SessionEnvironment { get; private set; }
    public IspInfo? SessionIspInfo { get; private set; }
    public WifiInfo? SessionWifiStatus { get; private set; }
    public ObservableCollection<WifiEvent> WifiEvents { get; } = new();

    private WifiMonitor? _wifiMonitor;
    private Action<WifiEvent>? _wifiEventHandler;

    public string? DnsHost { get; private set; }
    public string? TcpHost { get; private set; }
    public int? TcpPort { get; private set; }
    public string? HttpUrl { get; private set; }

    public TimeSpan? ProbeInterval { get; private set; }
    public TimeSpan? ProbeTimeout { get; private set; }
    public List<IPAddress>? PingTargets { get; private set; }

    public IReadOnlyList<TracerouteResult> GetTracerouteResults()
    {
        lock (_tracerouteResults)
        {
            return _tracerouteResults.ToList();
        }
    }

    public bool IsMtrComplete(int maxPings)
    {
        if (_mtrSession == null) return true; // Not running
        return _mtrSession.IsComplete;
    }

    public IReadOnlyList<MtrHopStatus> GetMtrResults()
    {
        return _mtrSession?.Hops ?? new List<MtrHopStatus>();
    }

    public async Task WaitForTraceroutesAsync(int timeoutMs = 30000)
    {
        if (_tracerouteTasks.Count > 0)
        {
            var tasks = _tracerouteTasks.ToArray();
            var timeoutTask = Task.Delay(timeoutMs);
            var allTraceroutes = Task.WhenAll(tasks);
            var completed = await Task.WhenAny(allTraceroutes, timeoutTask);

            if (completed == allTraceroutes)
            {
                try
                {
                    await allTraceroutes;
                }
                catch
                {
                    // Traceroute is supplementary data; faults are already observed via continuations.
                }
            }
            else
            {
                // Timed out waiting. Observe any already-faulted tasks to avoid unobserved exceptions.
                foreach (var task in tasks)
                {
                    if (task.IsFaulted)
                    {
                        _ = task.Exception;
                    }
                }
            }
        }
    }

    private static void ObserveTaskFaults(Task task)
    {
        task.ContinueWith(
            t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public IReadOnlyDictionary<IPAddress, PingMetrics> GetMetricsSnapshot()
    {
        var dict = new Dictionary<IPAddress, PingMetrics>();
        foreach (var kvp in _byTarget)
        {
            var rtts = kvp.Value.Select(s => s.RoundTripTimeMs).ToList();
            dict[kvp.Key] = PingMetricsCalculator.Calculate(rtts);
        }
        return dict;
    }

    public TimingMetrics? GetDnsTimingMetricsSnapshot()
    {
        lock (_dnsSamples)
        {
            if (_dnsSamples.Count == 0) return null;
            return TimingMetricsCalculator.Calculate(
                _dnsSamples.Select(s => s.DurationMs).ToList(),
                _dnsSamples.Select(s => s.Success).ToList());
        }
    }

    public TimingMetrics? GetTcpTimingMetricsSnapshot()
    {
        lock (_tcpSamples)
        {
            if (_tcpSamples.Count == 0) return null;
            return TimingMetricsCalculator.Calculate(
                _tcpSamples.Select(s => s.DurationMs).ToList(),
                _tcpSamples.Select(s => s.Success).ToList());
        }
    }

    public TimingMetrics? GetHttpTimingMetricsSnapshot()
    {
        lock (_httpSamples)
        {
            if (_httpSamples.Count == 0) return null;
            return TimingMetricsCalculator.Calculate(
                _httpSamples.Select(s => s.DurationMs).ToList(),
                _httpSamples.Select(s => s.Success).ToList());
        }
    }

    public async Task StartAsync(
        bool includeGateway,
        IEnumerable<IPAddress>? customTargets,
        string? mtrTarget,
        TimeSpan interval,
        TimeSpan timeout,
        bool dnsEnabled,
        string dnsHost,
        bool tcpEnabled,
        string tcpHost,
        int tcpPort,
        bool httpEnabled,
        string httpUrl,
        int? maxPings = null)
    {
        if (IsRunning)
        {
            return;
        }

        var targets = new List<IPAddress>();

        if (includeGateway)
        {
            var gw = DefaultGatewayDetector.TryGetEffectiveDefaultGatewayIPv4(BuiltInTargets.DefaultGatewaySelectionDestinationV4);
            if (gw != null)
            {
                targets.Add(gw);
            }
            else
            {
                // Keep going; user may still run custom targets.
            }
        }

        // Add custom targets
        if (customTargets != null)
        {
            foreach (var ct in customTargets)
            {
                if (!targets.Contains(ct))
                {
                    targets.Add(ct);
                }
            }
        }

        targets = targets.Distinct().ToList();
        if (targets.Count == 0)
        {
            throw new InvalidOperationException("No targets selected (default gateway not detected and public targets disabled).");
        }

        _byTarget.Clear();
        _samples.Clear();
        lock (_dnsSamples) _dnsSamples.Clear();
        lock (_tcpSamples) _tcpSamples.Clear();
        lock (_httpSamples) _httpSamples.Clear();
        lock (_tracerouteResults)
        {
            _tracerouteResults.Clear();
        }
        _tracerouteTasks.Clear();
        _mtrSession = null;
        WifiEvents.Clear();
        SessionStartedUtc = DateTimeOffset.UtcNow;
        SessionIspInfo = null;

        DnsHost = dnsEnabled ? dnsHost : null;
        TcpHost = tcpEnabled ? tcpHost : null;
        TcpPort = tcpEnabled ? tcpPort : null;
        HttpUrl = httpEnabled ? httpUrl : null;
        ProbeInterval = interval;
        ProbeTimeout = timeout;
        PingTargets = targets.ToList();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        // Initialize Wi-Fi Monitor
        _wifiMonitor = new WifiMonitor();
        SessionWifiStatus = _wifiMonitor.GetStatus();
        _wifiEventHandler = (e) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(() => WifiEvents.Add(e));
        };
        _wifiMonitor.OnWifiEvent += _wifiEventHandler;
        _wifiMonitor.StartMonitoring();

        // Capture environment snapshot with detected gateway
        var detectedGw = targets.Count > 0 && includeGateway
            ? DefaultGatewayDetector.TryGetEffectiveDefaultGatewayIPv4(BuiltInTargets.DefaultGatewaySelectionDestinationV4)
            : null;
        SessionEnvironment = EnvironmentSnapshotCollector.Capture(detectedGw);

        // Detect ISP info in background and stop the lookup when the session is cancelled.
        _ispDetectionTask = DetectIspInfoAsync(token);
        ObserveTaskFaults(_ispDetectionTask);

        // Start MTR if Custom Target is enabled
        if (!string.IsNullOrWhiteSpace(mtrTarget))
        {
            _mtrSession = new MtrSession();
            // Run MTR discovery and probing in background
            var mtrMaxPings = maxPings ?? 10;
            var mtrTask = _mtrSession.DiscoverAndStartProbingAsync(mtrTarget, (int)interval.TotalMilliseconds, (int)timeout.TotalMilliseconds, mtrMaxPings, token);
            ObserveTaskFaults(mtrTask);
            _tracerouteTasks.Add(mtrTask);
        }

        // Run traceroute to public targets (skip gateway - it's just 1 hop)
        // These run in background but we track them
        foreach (var target in targets)
        {
            // Skip gateway for traceroute - it's a local hop
            if (target.Equals(detectedGw))
                continue;
            
            // Skip MTR target if we are already running MTR for it (assuming mtrTarget resolves to this IP)
            // For simplicity, we just run standard traceroute too as fallback/comparison
            
            var t = target; // Capture for closure
            var task = Task.Run(async () =>
            {
                try
                {
                    var result = await TracerouteRunner.RunAsync(t, maxHops: 30, timeoutMs: 3000, token);
                    lock (_tracerouteResults)
                    {
                        _tracerouteResults.Add(result);
                    }
                }
                catch
                {
                    // Ignore traceroute failures - it's supplementary data
                }
            });
            ObserveTaskFaults(task);
            _tracerouteTasks.Add(task);
        }

        var channel = Channel.CreateBounded<PingProbeSample>(new BoundedChannelOptions(10_000)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

        _producer = PingProbeRunner.RunAsync(targets, interval, timeout, channel.Writer, token, maxPings);
        _consumer = ConsumeAsync(channel.Reader, token);

        // Additional probes (kept intentionally lightweight): DNS + TCP connect + HTTP headers.
        // Run them on a slower cadence than ping to avoid noisy traffic.
        var slowInterval = interval < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : interval;
        var slowTimeout = timeout < TimeSpan.FromSeconds(3) ? TimeSpan.FromSeconds(3) : timeout;

        if (dnsEnabled)
        {
            var dnsChannel = Channel.CreateBounded<DnsProbeSample>(new BoundedChannelOptions(2000)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.DropOldest,
            });
            _dnsProducer = DnsProbeRunner.RunAsync(dnsHost, slowInterval, slowTimeout, dnsChannel.Writer, token);
            _dnsConsumer = ConsumeDnsAsync(dnsChannel.Reader, token);
        }

        if (tcpEnabled)
        {
            var tcpChannel = Channel.CreateBounded<TcpConnectProbeSample>(new BoundedChannelOptions(2000)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.DropOldest,
            });
            _tcpProducer = TcpConnectProbeRunner.RunAsync(tcpHost, tcpPort, slowInterval, slowTimeout, tcpChannel.Writer, token);
            _tcpConsumer = ConsumeTcpAsync(tcpChannel.Reader, token);
        }

        if (httpEnabled)
        {
            var httpChannel = Channel.CreateBounded<HttpProbeSample>(new BoundedChannelOptions(2000)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.DropOldest,
            });
            _httpProducer = HttpProbeRunner.RunAsync(httpUrl, slowInterval, slowTimeout, httpChannel.Writer, token);
            _httpConsumer = ConsumeHttpAsync(httpChannel.Reader, token);
        }

        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }

        _cts!.Cancel();

        try
        {
            if (_producer != null) await _producer;
        }
        catch
        {
            // ignore
        }

        try
        {
            if (_dnsProducer != null) await _dnsProducer;
        }
        catch { }

        try
        {
            if (_tcpProducer != null) await _tcpProducer;
        }
        catch { }

        try
        {
            if (_httpProducer != null) await _httpProducer;
        }
        catch { }

        try
        {
            if (_ispDetectionTask != null) await _ispDetectionTask;
        }
        catch
        {
            // ignore
        }

        try
        {
            if (_consumer != null) await _consumer;
        }
        catch
        {
            // ignore
        }

        try
        {
            if (_dnsConsumer != null) await _dnsConsumer;
        }
        catch { }

        try
        {
            if (_tcpConsumer != null) await _tcpConsumer;
        }
        catch { }

        try
        {
            if (_httpConsumer != null) await _httpConsumer;
        }
        catch { }

        if (_wifiMonitor != null && _wifiEventHandler != null)
        {
            _wifiMonitor.OnWifiEvent -= _wifiEventHandler;
            _wifiEventHandler = null;
        }

        _wifiMonitor?.Dispose();
        _wifiMonitor = null;

        _producer = null;
        _consumer = null;

        _dnsProducer = null;
        _dnsConsumer = null;
        _tcpProducer = null;
        _tcpConsumer = null;
        _httpProducer = null;
        _httpConsumer = null;
        _ispDetectionTask = null;

        _cts.Dispose();
        _cts = null;
    }

    public string ExportEvidence(string baseDirectory)
    {
        var started = SessionStartedUtc ?? DateTimeOffset.UtcNow;
        var all = _byTarget.Values.SelectMany(x => x).OrderBy(s => s.Timestamp).ToList();

        List<DnsProbeSample> dns;
        List<TcpConnectProbeSample> tcp;
        List<HttpProbeSample> http;

        lock (_dnsSamples) dns = _dnsSamples.OrderBy(s => s.Timestamp).ToList();
        lock (_tcpSamples) tcp = _tcpSamples.OrderBy(s => s.Timestamp).ToList();
        lock (_httpSamples) http = _httpSamples.OrderBy(s => s.Timestamp).ToList();

        return EvidenceExporter.Export(
            baseDirectory,
            started,
            SessionEnvironment,
            all,
            dns,
            tcp,
            http,
            GetMtrResults());
    }

    private async Task DetectIspInfoAsync(CancellationToken token)
    {
        try
        {
            var ispInfo = await IspDetector.DetectAsync(token);
            if (!token.IsCancellationRequested)
            {
                SessionIspInfo = ispInfo;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the session stops before the lookup completes.
        }
        catch
        {
            // Ignore ISP detection failures
        }
    }

    private async Task ConsumeAsync(ChannelReader<PingProbeSample> reader, CancellationToken token)
    {
        while (await reader.WaitToReadAsync(token))
        {
            while (reader.TryRead(out var sample))
            {
                _byTarget.AddOrUpdate(sample.Target,
                    _ =>
                    {
                        var queue = new ConcurrentQueue<PingProbeSample>();
                        queue.Enqueue(sample);
                        return queue;
                    },
                    (key, queue) =>
                    {
                        queue.Enqueue(sample);
                        while (queue.Count > MaxPingSamplesPerTarget && queue.TryDequeue(out _))
                        {
                        }
                        return queue;
                    });

                // Update UI collection on UI thread.
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _samples.Add(sample);
                    // Keep the UI responsive by bounding visible samples.
                    while (_samples.Count > 2000)
                    {
                        _samples.RemoveAt(0);
                    }
                });
            }
        }
    }

    private async Task ConsumeDnsAsync(ChannelReader<DnsProbeSample> reader, CancellationToken token)
    {
        while (await reader.WaitToReadAsync(token))
        {
            while (reader.TryRead(out var sample))
            {
                lock (_dnsSamples)
                {
                    _dnsSamples.Add(sample);
                    if (_dnsSamples.Count > 5000) _dnsSamples.RemoveRange(0, _dnsSamples.Count - 5000);
                }
            }
        }
    }

    private async Task ConsumeTcpAsync(ChannelReader<TcpConnectProbeSample> reader, CancellationToken token)
    {
        while (await reader.WaitToReadAsync(token))
        {
            while (reader.TryRead(out var sample))
            {
                lock (_tcpSamples)
                {
                    _tcpSamples.Add(sample);
                    if (_tcpSamples.Count > 5000) _tcpSamples.RemoveRange(0, _tcpSamples.Count - 5000);
                }
            }
        }
    }

    private async Task ConsumeHttpAsync(ChannelReader<HttpProbeSample> reader, CancellationToken token)
    {
        while (await reader.WaitToReadAsync(token))
        {
            while (reader.TryRead(out var sample))
            {
                lock (_httpSamples)
                {
                    _httpSamples.Add(sample);
                    if (_httpSamples.Count > 5000) _httpSamples.RemoveRange(0, _httpSamples.Count - 5000);
                }
            }
        }
    }
}
