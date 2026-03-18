using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Stegosaur.Core.Metrics;

namespace Stegosaur.Core.Analysis;

public enum IssueSeverity
{
    Good,
    Info,
    Warning,
    Critical
}

public sealed record NetworkIssue(
    IssueSeverity Severity,
    string Category,
    string Description,
    string? Recommendation
);

public sealed record NetworkAnalysisReport(
    IssueSeverity OverallSeverity,
    string OverallRating,
    List<NetworkIssue> Issues,
    string Summary
);

public static class NetworkAnalyzer
{
    public static NetworkAnalysisReport Analyze(
        IReadOnlyDictionary<IPAddress, PingMetrics> pingMetrics,
        TimingMetrics? dnsMetrics,
        TimingMetrics? tcpMetrics,
        TimingMetrics? httpMetrics)
    {
        var issues = new List<NetworkIssue>();

        // Analyze ping metrics per target
        foreach (var kvp in pingMetrics)
        {
            var target = kvp.Key.ToString();
            var m = kvp.Value;

            if (m.Sent == 0) continue;

            // Packet loss analysis
            if (m.LossPercent >= 50)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Critical,
                    "Connectivity",
                    $"Severe packet loss to {target}: {m.LossPercent:F1}%",
                    "Check physical connection, cables, or firewall rules blocking ICMP."));
            }
            else if (m.LossPercent >= 10)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Warning,
                    "Connectivity",
                    $"Significant packet loss to {target}: {m.LossPercent:F1}%",
                    "Intermittent connection issues. Check Wi-Fi signal strength or network congestion."));
            }
            else if (m.LossPercent >= 1)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Info,
                    "Connectivity",
                    $"Minor packet loss to {target}: {m.LossPercent:F1}%",
                    "Acceptable for most use cases, but monitor if it increases."));
            }

            // Latency analysis
            if (m.AvgRttMs.HasValue)
            {
                if (m.AvgRttMs.Value >= 300)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Warning,
                        "Latency",
                        $"High average latency to {target}: {m.AvgRttMs:F0} ms",
                        "May cause noticeable delays in real-time applications. Check for bandwidth saturation or routing issues."));
                }
                else if (m.AvgRttMs.Value >= 150)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Info,
                        "Latency",
                        $"Elevated latency to {target}: {m.AvgRttMs:F0} ms",
                        "Acceptable for most applications but may affect real-time services."));
                }
            }

            // Jitter analysis
            if (m.AvgJitterMs.HasValue)
            {
                if (m.AvgJitterMs.Value >= 50)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Warning,
                        "Jitter/Stability",
                        $"High jitter to {target}: avg {m.AvgJitterMs:F0} ms, p95 {m.P95JitterMs:F0} ms, max {m.MaxJitterMs:F0} ms",
                        "Network instability detected. May affect VoIP, video conferencing, or gaming. Check for interference or congestion."));
                }
                else if (m.AvgJitterMs.Value >= 20)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Info,
                        "Jitter/Stability",
                        $"Moderate jitter to {target}: avg {m.AvgJitterMs:F0} ms, p95 {m.P95JitterMs:F0} ms, max {m.MaxJitterMs:F0} ms",
                        "Some variation in latency. Monitor for real-time application issues."));
                }
                else if (m.AvgJitterMs.Value < 10)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Good,
                        "Jitter/Stability",
                        $"Excellent jitter to {target}: avg {m.AvgJitterMs:F0} ms, p95 {m.P95JitterMs:F0} ms, max {m.MaxJitterMs:F0} ms",
                        "Very stable connection, ideal for real-time applications."));
                }
            }
        }

        // DNS analysis
        if (dnsMetrics != null && dnsMetrics.Count > 0)
        {
            // Only flag if we have enough samples (at least 3) to avoid false positives
            if (dnsMetrics.Count >= 3)
            {
                if (dnsMetrics.SuccessPercent < 50)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Critical,
                        "DNS",
                        $"DNS resolution failing frequently: {dnsMetrics.SuccessPercent:F1}% success ({dnsMetrics.SuccessCount}/{dnsMetrics.Count} successful)",
                        "Check DNS server settings, timeout values, or try alternate DNS servers (e.g., 1.1.1.1, 8.8.8.8)."));
                }
                else if (dnsMetrics.SuccessPercent < 85)
                {
                    issues.Add(new NetworkIssue(
                        IssueSeverity.Warning,
                        "DNS",
                        $"DNS resolution issues: {dnsMetrics.SuccessPercent:F1}% success ({dnsMetrics.SuccessCount}/{dnsMetrics.Count} successful)",
                        "Intermittent DNS failures detected. This could be due to network latency, DNS server load, or timeout settings. Verify DNS server connectivity and consider increasing timeout."));
                }
            }

            if (dnsMetrics.AvgMs.HasValue && dnsMetrics.AvgMs.Value >= 2000)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Warning,
                    "DNS",
                    $"Slow DNS resolution: {dnsMetrics.AvgMs:F0} ms average",
                    "DNS queries are taking too long. Consider using faster DNS servers or increasing cache TTL."));
            }
            else if (dnsMetrics.AvgMs.HasValue && dnsMetrics.AvgMs.Value >= 1000)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Info,
                    "DNS",
                    $"Elevated DNS resolution time: {dnsMetrics.AvgMs:F0} ms average",
                    "DNS queries are slower than optimal. Monitor if this persists."));
            }
        }

        // TCP analysis
        if (tcpMetrics != null && tcpMetrics.Count > 0)
        {
            if (tcpMetrics.SuccessPercent < 50)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Critical,
                    "TCP",
                    $"TCP connections failing: {tcpMetrics.SuccessPercent:F1}% success rate",
                    "Check firewall rules or network routing. Port may be blocked."));
            }
            else if (tcpMetrics.SuccessPercent < 90)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Warning,
                    "TCP",
                    $"Intermittent TCP connection failures: {tcpMetrics.SuccessPercent:F1}% success rate",
                    "Connection instability detected. Check network reliability."));
            }
        }

        // HTTP analysis
        if (httpMetrics != null && httpMetrics.Count > 0)
        {
            if (httpMetrics.SuccessPercent < 50)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Critical,
                    "HTTP",
                    $"HTTP requests failing: {httpMetrics.SuccessPercent:F1}% success rate",
                    "Check proxy settings, TLS/SSL configuration, or firewall rules."));
            }
            else if (httpMetrics.SuccessPercent < 90)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Warning,
                    "HTTP",
                    $"Intermittent HTTP failures: {httpMetrics.SuccessPercent:F1}% success rate",
                    "Some HTTP requests are failing. Check proxy or network stability."));
            }

            if (httpMetrics.AvgMs.HasValue && httpMetrics.AvgMs.Value >= 3000)
            {
                issues.Add(new NetworkIssue(
                    IssueSeverity.Warning,
                    "HTTP",
                    $"Slow HTTP response times: {httpMetrics.AvgMs:F0} ms average",
                    "Web requests are slow. May indicate bandwidth saturation or server issues."));
            }
        }

        // Determine overall severity
        var maxSeverity = issues.Any() ? issues.Max(i => i.Severity) : IssueSeverity.Good;
        
        var rating = maxSeverity switch
        {
            IssueSeverity.Critical => "Critical Issues Detected",
            IssueSeverity.Warning => "Network Issues Detected",
            IssueSeverity.Info => "Minor Issues Noted",
            _ => "Network Health Good"
        };

        var summary = maxSeverity switch
        {
            IssueSeverity.Critical => "Your network has critical issues that require immediate attention.",
            IssueSeverity.Warning => "Your network has issues that should be investigated and resolved.",
            IssueSeverity.Info => "Your network is functioning but has minor issues to monitor.",
            _ => "Your network appears to be functioning normally with no significant issues detected."
        };

        if (!issues.Any())
        {
            issues.Add(new NetworkIssue(
                IssueSeverity.Good,
                "Overall",
                "All network tests passed successfully",
                "Continue monitoring for any changes in network performance."));
        }

        return new NetworkAnalysisReport(maxSeverity, rating, issues, summary);
    }
}
