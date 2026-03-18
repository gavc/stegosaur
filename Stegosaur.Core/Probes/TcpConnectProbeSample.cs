using System;

namespace Stegosaur.Core.Probes;

public sealed record TcpConnectProbeSample(
    DateTimeOffset Timestamp,
    string Host,
    int Port,
    bool Success,
    string Status,
    long DurationMs
);
