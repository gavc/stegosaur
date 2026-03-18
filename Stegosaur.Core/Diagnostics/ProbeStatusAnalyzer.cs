using System;
using System.Collections.Generic;
using System.Linq;

namespace Stegosaur.Core.Diagnostics;

public sealed record ProbeStatusBreakdown(
    int TotalCount,
    int SuccessCount,
    int FailureCount,
    Dictionary<string, int> StatusCounts
);

public static class ProbeStatusAnalyzer
{
    public static ProbeStatusBreakdown AnalyzePingStatuses(IEnumerable<(bool Success, string Status)> samples)
    {
        var list = samples.ToList();
        var total = list.Count;
        var success = list.Count(x => x.Success);
        var failure = total - success;

        var statusCounts = list
            .GroupBy(x => x.Status)
            .OrderByDescending(g => g.Count())
            .ToDictionary(g => g.Key, g => g.Count());

        return new ProbeStatusBreakdown(total, success, failure, statusCounts);
    }

    public static ProbeStatusBreakdown AnalyzeGenericStatuses(IEnumerable<(bool Success, string Status)> samples)
    {
        return AnalyzePingStatuses(samples);
    }

    public static ProbeStatusBreakdown AnalyzeHttpStatuses(IEnumerable<(bool Success, string Status, int? StatusCode)> samples)
    {
        var list = samples.ToList();
        var total = list.Count;
        var success = list.Count(x => x.Success);
        var failure = total - success;

        var statusCounts = list
            .GroupBy(x => x.StatusCode.HasValue ? $"{x.StatusCode} ({x.Status})" : x.Status)
            .OrderByDescending(g => g.Count())
            .ToDictionary(g => g.Key, g => g.Count());

        return new ProbeStatusBreakdown(total, success, failure, statusCounts);
    }
}
