using System;
using System.Net;

namespace Stegosaur.Core.Probes;

public sealed record DnsProbeSample(
    DateTimeOffset Timestamp,
    string Host,
    bool Success,
    string Status,
    long DurationMs,
    int? AddressCount
);
