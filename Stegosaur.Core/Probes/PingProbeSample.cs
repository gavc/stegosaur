using System;
using System.Net;

namespace Stegosaur.Core.Probes;

public sealed record PingProbeSample(
    DateTimeOffset Timestamp,
    IPAddress Target,
    bool Success,
    string Status,
    long? RoundTripTimeMs
);
