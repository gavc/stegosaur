using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Diagnostics;

namespace Stegosaur.Core.Probes;

/// <summary>
/// Performs traceroute (ICMP TTL-based path discovery) to a destination.
/// </summary>
public static class TracerouteRunner
{
    private static readonly byte[] Payload = new byte[32];

    /// <summary>
    /// Run a traceroute to the specified destination.
    /// </summary>
    /// <param name="destination">The target IP address.</param>
    /// <param name="maxHops">Maximum number of hops (TTL limit).</param>
    /// <param name="timeoutMs">Timeout per hop in milliseconds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="onHopDiscovered">Optional callback when a hop is discovered.</param>
    /// <returns>Traceroute result with all hops.</returns>
    public static async Task<TracerouteResult> RunAsync(
        IPAddress destination,
        int maxHops = 30,
        int timeoutMs = 3000,
        CancellationToken cancellationToken = default,
        Action<TracerouteHop>? onHopDiscovered = null)
    {
        var hops = new List<TracerouteHop>();
        var reachedDestination = false;

        using var ping = new Ping();

        for (int ttl = 1; ttl <= maxHops; ttl++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var options = new PingOptions(ttl, dontFragment: true);

            try
            {
                var stopwatch = Stopwatch.StartNew();
                var reply = await ping.SendPingAsync(destination, timeoutMs, Payload, options);
                stopwatch.Stop();
                TracerouteHop? hop = null;
                long? measuredRttMs = reply.Status == IPStatus.TimedOut
                    ? null
                    : Math.Max(1L, (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds));

                if (reply.Status == IPStatus.Success || reply.Status == IPStatus.TtlExpired)
                {
                    // Try to resolve hostname (non-blocking, with timeout)
                    string? hostname = null;
                    try
                    {
                        var hostEntry = await Dns.GetHostEntryAsync(reply.Address).WaitAsync(TimeSpan.FromMilliseconds(500), cancellationToken);
                        hostname = hostEntry.HostName;
                    }
                    catch
                    {
                        // Hostname resolution failed or timed out, continue without it
                    }

                    hop = new TracerouteHop(
                        Hop: ttl,
                        Address: reply.Address,
                        Hostname: hostname,
                        RoundTripTimeMs: measuredRttMs,
                        TimedOut: false);

                    if (reply.Status == IPStatus.Success)
                    {
                        reachedDestination = true;
                    }
                }
                else if (reply.Status == IPStatus.TimedOut)
                {
                    hop = new TracerouteHop(
                        Hop: ttl,
                        Address: null,
                        Hostname: null,
                        RoundTripTimeMs: null,
                        TimedOut: true);
                }
                else
                {
                    // Other status (destination unreachable, etc.)
                    hop = new TracerouteHop(
                        Hop: ttl,
                        Address: reply.Address,
                        Hostname: null,
                        RoundTripTimeMs: measuredRttMs,
                        TimedOut: false);
                }

                if (hop != null)
                {
                    hops.Add(hop);
                    onHopDiscovered?.Invoke(hop);
                }

                if (reachedDestination) break;
            }
            catch (PingException)
            {
                var hop = new TracerouteHop(
                    Hop: ttl,
                    Address: null,
                    Hostname: null,
                    RoundTripTimeMs: null,
                    TimedOut: true);
                
                hops.Add(hop);
                onHopDiscovered?.Invoke(hop);
            }
        }

        return new TracerouteResult(
            Timestamp: DateTimeOffset.UtcNow,
            Destination: destination,
            Hops: hops,
            ReachedDestination: reachedDestination);
    }
}
