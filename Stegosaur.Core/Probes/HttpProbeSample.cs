using System;

namespace Stegosaur.Core.Probes;

public sealed record HttpProbeSample(
    DateTimeOffset Timestamp,
    string Url,
    bool Success,
    string Status,
    int? StatusCode,
    long DurationMs
);
