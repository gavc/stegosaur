using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Stegosaur.Core.Analysis;
using Stegosaur.Core.Diagnostics;
using Stegosaur.Core.Metrics;
using Stegosaur.Core.Probes;

namespace Stegosaur.Core.Reporting;

public static class EvidenceExporter
{
    public static string Export(
        string outputDirectory,
        DateTimeOffset sessionStartedUtc,
        EnvironmentSnapshot? environment,
        IReadOnlyList<PingProbeSample> pingSamples,
        IReadOnlyList<DnsProbeSample> dnsSamples,
        IReadOnlyList<TcpConnectProbeSample> tcpSamples,
        IReadOnlyList<HttpProbeSample> httpSamples,
        IReadOnlyList<MtrHopStatus> mtrResults)
    {
        Directory.CreateDirectory(outputDirectory);

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var sessionDir = Path.Combine(outputDirectory, $"evidence_{stamp}");
        Directory.CreateDirectory(sessionDir);

        WritePingCsv(Path.Combine(sessionDir, "ping_samples.csv"), pingSamples);
        WritePingJson(Path.Combine(sessionDir, "ping_samples.json"), pingSamples);

        WriteDnsCsv(Path.Combine(sessionDir, "dns_samples.csv"), dnsSamples);
        WriteJson(Path.Combine(sessionDir, "dns_samples.json"), dnsSamples);

        WriteTcpCsv(Path.Combine(sessionDir, "tcp_connect_samples.csv"), tcpSamples);
        WriteJson(Path.Combine(sessionDir, "tcp_connect_samples.json"), tcpSamples);

        WriteHttpCsv(Path.Combine(sessionDir, "http_samples.csv"), httpSamples);
        WriteJson(Path.Combine(sessionDir, "http_samples.json"), httpSamples);

        if (mtrResults.Any())
        {
            WriteMtrCsv(Path.Combine(sessionDir, "mtr_path_analysis.csv"), mtrResults);
        }

        if (environment != null)
        {
            WriteJson(Path.Combine(sessionDir, "environment.json"), environment);
            WriteEnvironmentText(Path.Combine(sessionDir, "environment.txt"), environment);
        }

        WriteStatusBreakdowns(Path.Combine(sessionDir, "status_breakdowns.txt"), pingSamples, dnsSamples, tcpSamples, httpSamples);
        WriteJson(Path.Combine(sessionDir, "status_breakdowns.json"), new
        {
            ping = ProbeStatusAnalyzer.AnalyzePingStatuses(pingSamples.Select(s => (s.Success, s.Status))),
            dns = ProbeStatusAnalyzer.AnalyzeGenericStatuses(dnsSamples.Select(s => (s.Success, s.Status))),
            tcp = ProbeStatusAnalyzer.AnalyzeGenericStatuses(tcpSamples.Select(s => (s.Success, s.Status))),
            http = ProbeStatusAnalyzer.AnalyzeHttpStatuses(httpSamples.Select(s => (s.Success, s.Status, s.StatusCode)))
        });

        WriteSummaryJson(Path.Combine(sessionDir, "summary.json"), sessionStartedUtc, environment, pingSamples, dnsSamples, tcpSamples, httpSamples, mtrResults);
        WriteSummaryText(Path.Combine(sessionDir, "summary.txt"), sessionStartedUtc, environment, pingSamples, dnsSamples, tcpSamples, httpSamples, mtrResults);

        return sessionDir;
    }

    private static void WritePingCsv(string path, IReadOnlyList<PingProbeSample> samples)
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestamp_utc,target,success,status,rtt_ms");

        foreach (var s in samples)
        {
            sb.Append(s.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsv(s.Target.ToString()));
            sb.Append(',');
            sb.Append(s.Success ? "true" : "false");
            sb.Append(',');
            sb.Append(EscapeCsv(s.Status));
            sb.Append(',');
            sb.Append(s.RoundTripTimeMs?.ToString(CultureInfo.InvariantCulture) ?? "");
            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static void WritePingJson(string path, IReadOnlyList<PingProbeSample> samples)
    {
        // Convert IPAddress to string for JSON serialization
        var serializable = samples.Select(s => new
        {
            timestamp = s.Timestamp,
            target = s.Target.ToString(),
            success = s.Success,
            status = s.Status,
            roundTripTimeMs = s.RoundTripTimeMs
        }).ToList();

        WriteJson(path, serializable);
    }

    private static void WriteMtrCsv(string path, IReadOnlyList<MtrHopStatus> mtrResults)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Hop,IP,Hostname,Sent,Received,Loss%,Last,Best,Avg,Wrst,StDev,JitterAvg,Destination,PathVaried");
        foreach (var hop in mtrResults)
        {
            var m = hop.Metrics;
            sb.Append(hop.HopNumber.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsv(hop.Address.ToString()));
            sb.Append(',');
            sb.Append(EscapeCsv(hop.Hostname));
            sb.Append(',');
            sb.Append(m.Sent.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(m.Received.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(m.LossPercent.ToString("F1", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(hop.LastRttMs?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            sb.Append(m.MinRttMs?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            sb.Append(m.AvgRttMs?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            sb.Append(m.MaxRttMs?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            sb.Append(m.StdDevRttMs?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            sb.Append(m.AvgJitterMs?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            sb.Append(hop.IsDestination ? "true" : "false");
            sb.Append(',');
            sb.Append(hop.HasAddressVariance ? "true" : "false");
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static void WriteDnsCsv(string path, IReadOnlyList<DnsProbeSample> samples)
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestamp_utc,host,success,status,duration_ms,address_count");

        foreach (var s in samples)
        {
            sb.Append(s.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsv(s.Host));
            sb.Append(',');
            sb.Append(s.Success ? "true" : "false");
            sb.Append(',');
            sb.Append(EscapeCsv(s.Status));
            sb.Append(',');
            sb.Append(s.DurationMs.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(s.AddressCount?.ToString(CultureInfo.InvariantCulture) ?? "");
            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static void WriteTcpCsv(string path, IReadOnlyList<TcpConnectProbeSample> samples)
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestamp_utc,host,port,success,status,duration_ms");

        foreach (var s in samples)
        {
            sb.Append(s.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsv(s.Host));
            sb.Append(',');
            sb.Append(s.Port.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(s.Success ? "true" : "false");
            sb.Append(',');
            sb.Append(EscapeCsv(s.Status));
            sb.Append(',');
            sb.Append(s.DurationMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static void WriteHttpCsv(string path, IReadOnlyList<HttpProbeSample> samples)
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestamp_utc,url,success,status,status_code,duration_ms");

        foreach (var s in samples)
        {
            sb.Append(s.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsv(s.Url));
            sb.Append(',');
            sb.Append(s.Success ? "true" : "false");
            sb.Append(',');
            sb.Append(EscapeCsv(s.Status));
            sb.Append(',');
            sb.Append(s.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "");
            sb.Append(',');
            sb.Append(s.DurationMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        return value;
    }

    private static void WriteJson<T>(string path, T data)
    {
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true,
        });

        File.WriteAllText(path, json, Encoding.UTF8);
    }

    private static void WriteSummaryJson(
        string path,
        DateTimeOffset sessionStartedUtc,
        EnvironmentSnapshot? environment,
        IReadOnlyList<PingProbeSample> pingSamples,
        IReadOnlyList<DnsProbeSample> dnsSamples,
        IReadOnlyList<TcpConnectProbeSample> tcpSamples,
        IReadOnlyList<HttpProbeSample> httpSamples,
        IReadOnlyList<MtrHopStatus> mtrResults)
    {
        var summary = new Dictionary<string, object?>();
        summary["sessionStartedUtc"] = sessionStartedUtc;
        summary["exportedAtUtc"] = DateTimeOffset.UtcNow;
        summary["environment"] = environment;

        var pingTargets = new List<object>();
        foreach (var g in pingSamples.GroupBy(s => s.Target).OrderBy(g => g.Key.ToString()))
        {
            var metrics = PingMetricsCalculator.Calculate(g.Select(x => x.RoundTripTimeMs).ToList());
            pingTargets.Add(new
            {
                target = g.Key.ToString(),
                metrics,
            });
        }

        summary["ping"] = new
        {
            targets = pingTargets,
        };

        summary["dns"] = new
        {
            host = dnsSamples.FirstOrDefault()?.Host,
            measurement = "System DNS lookup via the OS resolver path; cache hits may reduce latency.",
            metrics = TimingMetricsCalculator.Calculate(
                dnsSamples.Select(s => s.DurationMs).ToList(),
                dnsSamples.Select(s => s.Success).ToList()),
        };

        summary["tcpConnect"] = new
        {
            host = tcpSamples.FirstOrDefault()?.Host,
            port = tcpSamples.FirstOrDefault()?.Port,
            metrics = TimingMetricsCalculator.Calculate(
                tcpSamples.Select(s => s.DurationMs).ToList(),
                tcpSamples.Select(s => s.Success).ToList()),
        };

        summary["http"] = new
        {
            url = httpSamples.FirstOrDefault()?.Url,
            measurement = "Fresh HTTP request to response headers per sample; persistent HTTP connection reuse is disabled.",
            metrics = TimingMetricsCalculator.Calculate(
                httpSamples.Select(s => s.DurationMs).ToList(),
                httpSamples.Select(s => s.Success).ToList()),
        };

        if (mtrResults.Count > 0)
        {
            var mtrReport = MtrAnalyzer.Analyze(mtrResults);
            summary["mtr"] = new
            {
                headline = mtrReport.Headline,
                summary = mtrReport.Summary,
                confidence = mtrReport.Confidence,
                findings = mtrReport.Findings.Select(f => new
                {
                    hop = f.HopNumber,
                    severity = f.Severity.ToString(),
                    message = f.Message
                }).ToList()
            };
        }

        WriteJson(path, summary);
    }

    private static void WriteSummaryText(
        string path,
        DateTimeOffset sessionStartedUtc,
        EnvironmentSnapshot? environment,
        IReadOnlyList<PingProbeSample> pingSamples,
        IReadOnlyList<DnsProbeSample> dnsSamples,
        IReadOnlyList<TcpConnectProbeSample> tcpSamples,
        IReadOnlyList<HttpProbeSample> httpSamples,
        IReadOnlyList<MtrHopStatus> mtrResults)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Stegosaur Network Evidence Summary");
        sb.AppendLine($"Session started (UTC): {sessionStartedUtc:O}");
        sb.AppendLine($"Exported (UTC): {DateTimeOffset.UtcNow:O}");
        
        if (environment != null)
        {
            sb.AppendLine($"Machine: {environment.MachineName}");
            sb.AppendLine($"OS: {environment.OsDescription}");
            if (environment.DetectedDefaultGatewayIPv4 != null)
            {
                sb.AppendLine($"Detected Default Gateway (IPv4): {environment.DetectedDefaultGatewayIPv4}");
            }
        }
        
        sb.AppendLine();

        sb.AppendLine("Ping");
        foreach (var g in pingSamples.GroupBy(s => s.Target).OrderBy(g => g.Key.ToString()))
        {
            var metrics = PingMetricsCalculator.Calculate(g.Select(x => x.RoundTripTimeMs).ToList());

            sb.AppendLine($"Target: {g.Key}");
            sb.AppendLine($"  Sent/Recv: {metrics.Sent}/{metrics.Received}  Loss: {metrics.LossPercent:F1}%");

            if (metrics.AvgRttMs.HasValue)
            {
                sb.AppendLine($"  RTT ms: min {metrics.MinRttMs:F0}  avg {metrics.AvgRttMs:F0}  p95 {metrics.P95RttMs:F0}  max {metrics.MaxRttMs:F0}  sd {metrics.StdDevRttMs:F1}");
            }
            else
            {
                sb.AppendLine("  RTT ms: (no successful samples)");
            }

            if (metrics.AvgJitterMs.HasValue)
            {
                sb.AppendLine($"  Jitter ms: avg {metrics.AvgJitterMs:F0}  p95 {metrics.P95JitterMs:F0}  max {metrics.MaxJitterMs:F0}");
            }
            else
            {
                sb.AppendLine("  Jitter ms: (insufficient successful samples)");
            }

            sb.AppendLine();
        }

        if (dnsSamples.Count > 0)
        {
            var m = TimingMetricsCalculator.Calculate(dnsSamples.Select(s => s.DurationMs).ToList(), dnsSamples.Select(s => s.Success).ToList());
            sb.AppendLine("DNS (system resolver lookup)");
            sb.AppendLine($"  Host: {dnsSamples[0].Host}");
            sb.AppendLine($"  Success: {m.SuccessCount}/{m.Count} ({m.SuccessPercent:F1}%)");
            if (m.AvgMs.HasValue)
            {
                sb.AppendLine($"  Lookup ms: min {m.MinMs:F0}  avg {m.AvgMs:F0}  p95 {m.P95Ms:F0}  max {m.MaxMs:F0}");
            }
            sb.AppendLine("  Note: this follows the OS resolver path and may include local cache hits.");
            sb.AppendLine();
        }

        if (tcpSamples.Count > 0)
        {
            var m = TimingMetricsCalculator.Calculate(tcpSamples.Select(s => s.DurationMs).ToList(), tcpSamples.Select(s => s.Success).ToList());
            sb.AppendLine("TCP connect");
            sb.AppendLine($"  Host: {tcpSamples[0].Host}:{tcpSamples[0].Port}");
            sb.AppendLine($"  Success: {m.SuccessCount}/{m.Count} ({m.SuccessPercent:F1}%)");
            if (m.AvgMs.HasValue)
            {
                sb.AppendLine($"  Connect ms: min {m.MinMs:F0}  avg {m.AvgMs:F0}  p95 {m.P95Ms:F0}  max {m.MaxMs:F0}");
            }
            sb.AppendLine();
        }

        if (httpSamples.Count > 0)
        {
            var m = TimingMetricsCalculator.Calculate(httpSamples.Select(s => s.DurationMs).ToList(), httpSamples.Select(s => s.Success).ToList());
            sb.AppendLine("HTTP (fresh request to headers)");
            sb.AppendLine($"  URL: {httpSamples[0].Url}");
            sb.AppendLine($"  Success: {m.SuccessCount}/{m.Count} ({m.SuccessPercent:F1}%)");
            if (m.AvgMs.HasValue)
            {
                sb.AppendLine($"  TTFB ms: min {m.MinMs:F0}  avg {m.AvgMs:F0}  p95 {m.P95Ms:F0}  max {m.MaxMs:F0}");
            }
            sb.AppendLine("  Note: each sample uses a fresh HTTP request path to response headers rather than reusing an existing connection.");
            sb.AppendLine();
        }

        if (mtrResults.Count > 0)
        {
            var mtrReport = MtrAnalyzer.Analyze(mtrResults);
            sb.AppendLine("MTR Path Interpretation");
            sb.AppendLine($"  Headline: {mtrReport.Headline}");
            sb.AppendLine($"  Summary: {mtrReport.Summary}");
            sb.AppendLine($"  Confidence: {mtrReport.Confidence}");
            foreach (var finding in mtrReport.Findings)
            {
                var hopLabel = finding.HopNumber.HasValue ? $"Hop {finding.HopNumber.Value}" : "Path";
                sb.AppendLine($"  {hopLabel} [{finding.Severity}]: {finding.Message}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("Notes:");
        sb.AppendLine("- Jitter = absolute difference between successive successful RTT samples.");
        sb.AppendLine("- ICMP may be blocked by firewalls; timeouts are recorded as loss.");
        sb.AppendLine("- DNS lookup timings use the OS resolver path and may be influenced by local caches.");
        sb.AppendLine("- HTTP timings measure a fresh request to response headers, but DNS cache and TLS session resumption can still affect the result.");
        sb.AppendLine("- TCP/HTTP behaviour can also be influenced by local proxies, firewalls, or middleboxes.");

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static void WriteEnvironmentText(string path, EnvironmentSnapshot environment)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Stegosaur Environment Snapshot");
        sb.AppendLine($"Captured (UTC): {environment.CapturedAt:O}");
        sb.AppendLine();
        
        sb.AppendLine("System");
        sb.AppendLine($"  Machine name: {environment.MachineName}");
        sb.AppendLine($"  OS: {environment.OsDescription}");
        sb.AppendLine($"  OS version: {environment.OsVersion}");
        sb.AppendLine($"  Runtime: {environment.RuntimeVersion}");
        sb.AppendLine($"  App version: {environment.AppVersion}");
        sb.AppendLine();

        if (environment.DetectedDefaultGatewayIPv4 != null)
        {
            sb.AppendLine("Routing");
            sb.AppendLine($"  Detected Default Gateway (IPv4): {environment.DetectedDefaultGatewayIPv4}");
            sb.AppendLine($"  Detection method: Windows GetBestRoute for destination 1.1.1.1");
            sb.AppendLine();
        }

        sb.AppendLine("Network Adapters");
        foreach (var nic in environment.NetworkAdapters.OrderBy(n => n.Name))
        {
            sb.AppendLine($"  Name: {nic.Name}");
            sb.AppendLine($"    ID: {nic.Id}");
            sb.AppendLine($"    Type: {nic.Type}");
            sb.AppendLine($"    Status: {nic.Status}");
            sb.AppendLine($"    Speed: {nic.Speed / 1_000_000} Mbps");
            sb.AppendLine($"    MAC: {nic.PhysicalAddress}");
            
            if (nic.IpAddresses.Count > 0)
            {
                sb.AppendLine($"    IP addresses: {string.Join(", ", nic.IpAddresses)}");
            }
            
            if (nic.Gateways.Count > 0)
            {
                sb.AppendLine($"    Gateways: {string.Join(", ", nic.Gateways)}");
            }
            
            if (nic.DnsServers.Count > 0)
            {
                sb.AppendLine($"    DNS servers: {string.Join(", ", nic.DnsServers)}");
            }
            
            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static void WriteStatusBreakdowns(
        string path,
        IReadOnlyList<PingProbeSample> pingSamples,
        IReadOnlyList<DnsProbeSample> dnsSamples,
        IReadOnlyList<TcpConnectProbeSample> tcpSamples,
        IReadOnlyList<HttpProbeSample> httpSamples)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Stegosaur Probe Status Breakdown");
        sb.AppendLine("This file shows counts by status/error type for each probe category.");
        sb.AppendLine();

        if (pingSamples.Count > 0)
        {
            var breakdown = ProbeStatusAnalyzer.AnalyzePingStatuses(pingSamples.Select(s => (s.Success, s.Status)));
            sb.AppendLine("Ping Status Counts");
            sb.AppendLine($"  Total: {breakdown.TotalCount}  Success: {breakdown.SuccessCount}  Failure: {breakdown.FailureCount}");
            foreach (var kvp in breakdown.StatusCounts.OrderByDescending(x => x.Value))
            {
                sb.AppendLine($"    {kvp.Key}: {kvp.Value}");
            }
            sb.AppendLine();
        }

        if (dnsSamples.Count > 0)
        {
            var breakdown = ProbeStatusAnalyzer.AnalyzeGenericStatuses(dnsSamples.Select(s => (s.Success, s.Status)));
            sb.AppendLine("DNS Status Counts");
            sb.AppendLine($"  Total: {breakdown.TotalCount}  Success: {breakdown.SuccessCount}  Failure: {breakdown.FailureCount}");
            foreach (var kvp in breakdown.StatusCounts.OrderByDescending(x => x.Value))
            {
                sb.AppendLine($"    {kvp.Key}: {kvp.Value}");
            }
            sb.AppendLine();
        }

        if (tcpSamples.Count > 0)
        {
            var breakdown = ProbeStatusAnalyzer.AnalyzeGenericStatuses(tcpSamples.Select(s => (s.Success, s.Status)));
            sb.AppendLine("TCP Connect Status Counts");
            sb.AppendLine($"  Total: {breakdown.TotalCount}  Success: {breakdown.SuccessCount}  Failure: {breakdown.FailureCount}");
            foreach (var kvp in breakdown.StatusCounts.OrderByDescending(x => x.Value))
            {
                sb.AppendLine($"    {kvp.Key}: {kvp.Value}");
            }
            sb.AppendLine();
        }

        if (httpSamples.Count > 0)
        {
            var breakdown = ProbeStatusAnalyzer.AnalyzeHttpStatuses(httpSamples.Select(s => (s.Success, s.Status, s.StatusCode)));
            sb.AppendLine("HTTP Status Counts");
            sb.AppendLine($"  Total: {breakdown.TotalCount}  Success: {breakdown.SuccessCount}  Failure: {breakdown.FailureCount}");
            foreach (var kvp in breakdown.StatusCounts.OrderByDescending(x => x.Value))
            {
                sb.AppendLine($"    {kvp.Key}: {kvp.Value}");
            }
            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }
}
