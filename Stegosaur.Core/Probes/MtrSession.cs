using System.Net;
using System.Net.NetworkInformation;
using System.Diagnostics;
using Stegosaur.Core.Metrics;

namespace Stegosaur.Core.Probes;

public class MtrHopStatus
{
    public int HopNumber { get; set; }
    public IPAddress Address { get; set; } = IPAddress.None;
    public string Hostname { get; set; } = string.Empty;
    public PingMetrics Metrics { get; set; } = new(0, 0, 0, null, null, null, null, null, null, null, null);
    public double? LastRttMs { get; set; }
    public bool IsDestination { get; set; }
    public bool HasAnyReply { get; set; }
    public bool HasAddressVariance { get; set; }
}

public class MtrSession
{
    private static readonly byte[] Payload = new byte[32];

    private readonly Dictionary<int, MtrHopAccumulator> _hops = new();
    private readonly Dictionary<IPAddress, string?> _hostnameCache = new();
    private readonly object _lock = new();
    public bool IsDiscoveryComplete { get; private set; }
    public bool IsComplete { get; private set; }

    public IReadOnlyList<MtrHopStatus> Hops
    {
        get
        {
            lock (_lock)
            {
                return _hops
                    .OrderBy(kvp => kvp.Key)
                    .Select(kvp => kvp.Value.ToStatus())
                    .ToList();
            }
        }
    }

    public MtrSession()
    {
    }

    public async Task DiscoverAndStartProbingAsync(string target, int pingIntervalMs, int pingTimeoutMs, int maxPings, CancellationToken ct)
    {
        lock (_lock)
        {
            _hops.Clear();
            _hostnameCache.Clear();
        }
        IsDiscoveryComplete = false;
        IsComplete = false;

        IPAddress targetIp;
        try
        {
            targetIp = IPAddress.Parse(target);
        }
        catch
        {
            // If parsing fails, try to resolve (simple fallback, though original code didn't have it)
            try 
            {
                var entry = await Dns.GetHostEntryAsync(target);
                targetIp = entry.AddressList.FirstOrDefault()
                    ?? throw new InvalidOperationException($"DNS resolution returned no IP addresses for '{target}'.");
            }
            catch
            {
                return; // Can't start without IP
            }
        }

        try
        {
            using var ping = new Ping();
            int? destinationHop = null;
            int highestResponsiveHop = 0;

            for (int sampleIndex = 0; sampleIndex < maxPings; sampleIndex++)
            {
                ct.ThrowIfCancellationRequested();

                int dynamicLimit = destinationHop ?? Math.Max(highestResponsiveHop + 2, 4);
                dynamicLimit = Math.Clamp(dynamicLimit, 4, 30);
                int consecutiveTimeouts = 0;
                bool destinationReachedThisCycle = false;

                for (int ttl = 1; ttl <= dynamicLimit; ttl++)
                {
                    ct.ThrowIfCancellationRequested();

                    var probe = await ProbeHopAsync(ping, targetIp, ttl, pingTimeoutMs, ct);

                    if (probe.Address != null)
                    {
                        highestResponsiveHop = Math.Max(highestResponsiveHop, ttl);
                        consecutiveTimeouts = 0;
                    }
                    else
                    {
                        consecutiveTimeouts++;
                    }

                    string? hostname = null;
                    if (probe.Address != null)
                    {
                        hostname = await ResolveHostnameAsync(probe.Address, ct);
                    }

                    UpdateHop(ttl, probe.Address, hostname, probe.RoundTripTimeMs, probe.ReachedDestination);

                    if (probe.ReachedDestination)
                    {
                        destinationHop = ttl;
                        highestResponsiveHop = Math.Max(highestResponsiveHop, ttl);
                        destinationReachedThisCycle = true;
                        break;
                    }

                    bool shouldExtendSearch = ttl == dynamicLimit
                        && !destinationReachedThisCycle
                        && dynamicLimit < 30
                        && (destinationHop.HasValue || consecutiveTimeouts < 3);
                    if (shouldExtendSearch)
                    {
                        dynamicLimit = Math.Min(30, dynamicLimit + 3);
                    }

                    if (!destinationHop.HasValue && consecutiveTimeouts >= 3 && ttl >= highestResponsiveHop + 2)
                    {
                        break;
                    }

                    if (destinationHop.HasValue && ttl >= destinationHop.Value + 2 && consecutiveTimeouts >= 2)
                    {
                        destinationHop = null;
                    }
                }

                IsDiscoveryComplete = true;

                if (sampleIndex == maxPings - 1)
                {
                    break;
                }

                try
                {
                    await Task.Delay(pingIntervalMs, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        catch
        {
            // MTR is supplementary to the core probes; keep the session alive if it fails.
        }

        lock (_lock)
        {
            if (!_hops.ContainsKey(1) && !_hops.Values.Any(h => h.IsDestination))
            {
                _hops[1] = new MtrHopAccumulator(1)
                {
                    Address = targetIp,
                    Hostname = target,
                    IsDestination = true
                };
            }
        }

        IsDiscoveryComplete = true;
        IsComplete = true;
    }

    private async Task<MtrProbeResult> ProbeHopAsync(Ping ping, IPAddress destination, int ttl, int timeoutMs, CancellationToken ct)
    {
        var options = new PingOptions(ttl, dontFragment: true);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var reply = await ping.SendPingAsync(destination, timeoutMs, Payload, options);
            stopwatch.Stop();
            bool hasReply = reply.Address != null && reply.Status != IPStatus.TimedOut;
            bool reachedDestination = reply.Status == IPStatus.Success && reply.Address != null;
            long? measuredRttMs = hasReply ? Math.Max(1L, (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds)) : null;

            return new MtrProbeResult(
                Address: hasReply ? reply.Address : null,
                RoundTripTimeMs: measuredRttMs,
                ReachedDestination: reachedDestination);
        }
        catch (PingException)
        {
            stopwatch.Stop();
            return new MtrProbeResult(Address: null, RoundTripTimeMs: null, ReachedDestination: false);
        }
    }

    private async Task<string?> ResolveHostnameAsync(IPAddress address, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_hostnameCache.TryGetValue(address, out var cachedHostname))
            {
                return cachedHostname;
            }
        }

        string? hostname = null;
        try
        {
            var hostEntry = await Dns.GetHostEntryAsync(address).WaitAsync(TimeSpan.FromMilliseconds(300), ct);
            hostname = hostEntry.HostName;
        }
        catch
        {
            hostname = null;
        }

        lock (_lock)
        {
            _hostnameCache[address] = hostname;
        }

        return hostname;
    }

    private void UpdateHop(int ttl, IPAddress? address, string? hostname, long? rttMs, bool isDestination)
    {
        lock (_lock)
        {
            if (!_hops.TryGetValue(ttl, out var hop))
            {
                hop = new MtrHopAccumulator(ttl);
                _hops[ttl] = hop;
            }

            hop.ApplySample(address, hostname, rttMs, isDestination);
        }
    }

    private sealed record MtrProbeResult(IPAddress? Address, long? RoundTripTimeMs, bool ReachedDestination);

    private sealed class MtrHopAccumulator
    {
        private readonly List<long?> _roundTrips = new();

        public MtrHopAccumulator(int hopNumber)
        {
            HopNumber = hopNumber;
        }

        public int HopNumber { get; }
        public IPAddress Address { get; set; } = IPAddress.None;
        public string Hostname { get; set; } = string.Empty;
        public double? LastRttMs { get; private set; }
        public bool IsDestination { get; set; }
        public bool HasAnyReply { get; private set; }
        public bool HasAddressVariance { get; private set; }

        public void ApplySample(IPAddress? address, string? hostname, long? rttMs, bool isDestination)
        {
            _roundTrips.Add(rttMs);
            LastRttMs = rttMs;

            if (address != null)
            {
                if (HasAnyReply && !Address.Equals(IPAddress.None) && !Address.Equals(address))
                {
                    HasAddressVariance = true;
                }

                Address = address;
                Hostname = string.IsNullOrWhiteSpace(hostname) ? string.Empty : hostname;
                HasAnyReply = true;
            }

            IsDestination |= isDestination;
        }

        public MtrHopStatus ToStatus()
        {
            return new MtrHopStatus
            {
                HopNumber = HopNumber,
                Address = Address,
                Hostname = Hostname,
                Metrics = PingMetricsCalculator.Calculate(_roundTrips),
                LastRttMs = LastRttMs,
                IsDestination = IsDestination,
                HasAnyReply = HasAnyReply,
                HasAddressVariance = HasAddressVariance
            };
        }
    }
}
