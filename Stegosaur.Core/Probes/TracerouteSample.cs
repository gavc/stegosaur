using System.Net;

namespace Stegosaur.Core.Probes;

/// <summary>
/// Represents a single hop in a traceroute.
/// </summary>
public sealed record TracerouteHop(
    int Hop,
    IPAddress? Address,
    string? Hostname,
    long? RoundTripTimeMs,
    bool TimedOut);

/// <summary>
/// Represents the complete traceroute result to a destination.
/// </summary>
public sealed record TracerouteResult(
    DateTimeOffset Timestamp,
    IPAddress Destination,
    IReadOnlyList<TracerouteHop> Hops,
    bool ReachedDestination);
