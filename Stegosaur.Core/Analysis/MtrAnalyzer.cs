using Stegosaur.Core.Probes;

namespace Stegosaur.Core.Analysis;

public sealed record MtrFinding(
    int? HopNumber,
    IssueSeverity Severity,
    string Message);

public sealed record MtrAnalysisReport(
    IssueSeverity OverallSeverity,
    string Headline,
    string Summary,
    string Confidence,
    List<MtrFinding> Findings);

public static class MtrAnalyzer
{
    public static MtrAnalysisReport Analyze(IReadOnlyList<MtrHopStatus> hops)
    {
        if (hops.Count == 0)
        {
            return new MtrAnalysisReport(
                IssueSeverity.Info,
                "No MTR path data",
                "No hop samples were recorded, so the path cannot be interpreted.",
                "Low confidence: no hop samples were collected.",
                []);
        }

        var orderedHops = hops.OrderBy(h => h.HopNumber).ToList();
        var destinationHop = orderedHops.LastOrDefault(h => h.IsDestination) ?? orderedHops.Last();
        var destinationMetrics = destinationHop.Metrics;
        var findings = new List<MtrFinding>();
        var destinationSent = destinationMetrics.Sent;
        var destinationLoss = destinationSent > 0 ? destinationMetrics.LossPercent : 100.0;
        var destinationHealthy = destinationHop.HasAnyReply && destinationSent >= 3 && destinationLoss <= 2.0;

        foreach (var hop in orderedHops.Where(h => h.HopNumber < destinationHop.HopNumber))
        {
            var metrics = hop.Metrics;
            if (metrics.Sent < 3)
            {
                continue;
            }

            if (!hop.HasAnyReply && destinationHealthy)
            {
                findings.Add(new MtrFinding(
                    hop.HopNumber,
                    IssueSeverity.Info,
                    $"Hop {hop.HopNumber} did not answer MTR probes, but later hops and the destination did. This usually means ICMP replies are filtered or rate limited on that router."));
                continue;
            }

            if (metrics.LossPercent < 5.0)
            {
                continue;
            }

            var laterResponsiveHops = orderedHops
                .Where(h => h.HopNumber > hop.HopNumber && h.Metrics.Sent >= 3 && h.HasAnyReply)
                .ToList();

            if (destinationHealthy && laterResponsiveHops.Count > 0 && laterResponsiveHops.All(h => h.Metrics.LossPercent <= 2.0))
            {
                findings.Add(new MtrFinding(
                    hop.HopNumber,
                    IssueSeverity.Info,
                    $"Hop {hop.HopNumber} shows {metrics.LossPercent:F1}% reply loss, but later hops including the destination do not. That pattern usually indicates control-plane policing rather than real transit loss."));
            }
        }

        if (destinationHop.HasAnyReply && destinationSent >= 3 && destinationLoss > 2.0)
        {
            var originHop = FindLossOriginHop(orderedHops, destinationHop, destinationLoss);
            if (originHop != null)
            {
                findings.Add(new MtrFinding(
                    originHop.HopNumber,
                    destinationLoss >= 10.0 ? IssueSeverity.Critical : IssueSeverity.Warning,
                    $"The destination is losing {destinationLoss:F1}% of probes, and that loss begins at or after hop {originHop.HopNumber}. This pattern is consistent with real downstream packet loss."));
            }
            else
            {
                findings.Add(new MtrFinding(
                    destinationHop.HopNumber,
                    destinationLoss >= 10.0 ? IssueSeverity.Critical : IssueSeverity.Warning,
                    $"The destination is losing {destinationLoss:F1}% of probes. This is real end-to-end loss, but the hop where it begins is not clear from the current sample set."));
            }
        }

        var latencyJump = FindPersistentLatencyJump(orderedHops, destinationHop);
        if (latencyJump != null)
        {
            findings.Add(new MtrFinding(
                latencyJump.Value.CurrentHop.HopNumber,
                latencyJump.Value.DeltaMs >= 50.0 ? IssueSeverity.Warning : IssueSeverity.Info,
                $"Latency steps up by about {latencyJump.Value.DeltaMs:F1} ms between hops {latencyJump.Value.PreviousHop.HopNumber} and {latencyJump.Value.CurrentHop.HopNumber}, and that increase persists to the destination."));
        }

        if (orderedHops.Any(h => h.HasAddressVariance))
        {
            var variedHops = orderedHops.Where(h => h.HasAddressVariance).Select(h => h.HopNumber.ToString()).ToList();
            findings.Add(new MtrFinding(
                null,
                IssueSeverity.Info,
                $"Some hops returned different router addresses across samples ({string.Join(", ", variedHops)}). That can be normal on load-balanced paths."));
        }

        var confidence = BuildConfidenceLabel(destinationHop, destinationSent, destinationHealthy);
        var overallSeverity = findings.Any() ? findings.Max(f => f.Severity) : IssueSeverity.Good;
        var hasControlPlaneOnlyFindings = findings.Any(f =>
            f.Message.Contains("control-plane policing", StringComparison.OrdinalIgnoreCase) ||
            f.Message.Contains("rate limited", StringComparison.OrdinalIgnoreCase));

        string headline;
        string summary;
        if (!destinationHop.HasAnyReply)
        {
            headline = "Destination did not answer MTR probes";
            summary = "The path was partially discovered, but the destination did not return enough replies for a reliable end-to-end interpretation.";
            overallSeverity = IssueSeverity.Warning;
        }
        else if (destinationLoss > 2.0)
        {
            headline = "End-to-end loss is present";
            summary = $"The destination returned {destinationMetrics.Received}/{destinationSent} replies, so packet loss is affecting delivered traffic rather than only intermediate ICMP responses.";
        }
        else if (overallSeverity >= IssueSeverity.Warning)
        {
            headline = "Path shows degradations to investigate";
            summary = "The destination is still reachable, but the current sample set shows a persistent path change that is strong enough to warrant investigation.";
        }
        else if (hasControlPlaneOnlyFindings)
        {
            headline = "Path looks healthy end-to-end";
            summary = "Intermediate hops show reply loss, but it does not continue to later hops or the destination. That is usually ICMP rate limiting on routers, not user-visible packet loss.";
            overallSeverity = IssueSeverity.Good;
        }
        else
        {
            headline = "Path looks healthy end-to-end";
            summary = "The destination replies are stable and there is no clear sign of end-to-end packet loss in the current sample set.";
            overallSeverity = IssueSeverity.Good;
        }

        return new MtrAnalysisReport(overallSeverity, headline, summary, confidence, findings);
    }

    private static MtrHopStatus? FindLossOriginHop(IReadOnlyList<MtrHopStatus> orderedHops, MtrHopStatus destinationHop, double destinationLoss)
    {
        var requiredLossFloor = Math.Max(2.0, destinationLoss - 2.0);
        var trailingLossFloor = Math.Max(1.0, destinationLoss - 3.0);

        foreach (var hop in orderedHops.Where(h => h.HopNumber <= destinationHop.HopNumber))
        {
            if (hop.Metrics.Sent < 3 || hop.Metrics.LossPercent < requiredLossFloor)
            {
                continue;
            }

            var downstream = orderedHops
                .Where(h => h.HopNumber >= hop.HopNumber && h.HopNumber <= destinationHop.HopNumber && h.Metrics.Sent >= 3 && h.HasAnyReply)
                .ToList();

            if (downstream.Count == 0)
            {
                continue;
            }

            if (downstream.All(h => h.Metrics.LossPercent >= trailingLossFloor))
            {
                return hop;
            }
        }

        return null;
    }

    private static (MtrHopStatus PreviousHop, MtrHopStatus CurrentHop, double DeltaMs)? FindPersistentLatencyJump(IReadOnlyList<MtrHopStatus> orderedHops, MtrHopStatus destinationHop)
    {
        if (!destinationHop.Metrics.AvgRttMs.HasValue)
        {
            return null;
        }

        var responsiveHops = orderedHops
            .Where(h => h.HasAnyReply && h.Metrics.AvgRttMs.HasValue)
            .OrderBy(h => h.HopNumber)
            .ToList();

        for (int i = 1; i < responsiveHops.Count; i++)
        {
            var previous = responsiveHops[i - 1];
            var current = responsiveHops[i];
            var delta = current.Metrics.AvgRttMs!.Value - previous.Metrics.AvgRttMs!.Value;

            if (delta < 20.0)
            {
                continue;
            }

            if (destinationHop.Metrics.AvgRttMs!.Value + 5.0 >= current.Metrics.AvgRttMs!.Value)
            {
                return (previous, current, delta);
            }
        }

        return null;
    }

    private static string BuildConfidenceLabel(MtrHopStatus destinationHop, int destinationSent, bool destinationHealthy)
    {
        if (!destinationHop.HasAnyReply || destinationSent < 3)
        {
            return "Low confidence: the destination did not return enough replies for a strong interpretation.";
        }

        if (destinationSent >= 10 && destinationHealthy)
        {
            return $"High confidence: the destination returned {destinationHop.Metrics.Received}/{destinationSent} replies.";
        }

        if (destinationSent >= 5)
        {
            return $"Medium confidence: the destination returned {destinationHop.Metrics.Received}/{destinationSent} replies.";
        }

        return $"Low confidence: only {destinationHop.Metrics.Received}/{destinationSent} destination replies were recorded.";
    }
}