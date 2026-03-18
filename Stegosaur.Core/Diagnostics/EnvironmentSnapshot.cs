using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Stegosaur.Core.Diagnostics;

public sealed record NetworkAdapterInfo(
    string Name,
    string Id,
    string Type,
    string Status,
    long Speed,
    string PhysicalAddress,
    List<string> IpAddresses,
    List<string> Gateways,
    List<string> DnsServers
);

public sealed record EnvironmentSnapshot(
    DateTimeOffset CapturedAt,
    string MachineName,
    string OsDescription,
    string OsVersion,
    string RuntimeVersion,
    string AppVersion,
    string? DetectedDefaultGatewayIPv4,
    List<NetworkAdapterInfo> NetworkAdapters
);

public static class EnvironmentSnapshotCollector
{
    public static EnvironmentSnapshot Capture(IPAddress? detectedGateway)
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(nic =>
            {
                var props = nic.GetIPProperties();
                
                var ipAddresses = props.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork || u.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    .Select(u => $"{u.Address}/{u.PrefixLength}")
                    .ToList();

                var gateways = props.GatewayAddresses
                    .Select(g => g.Address.ToString())
                    .ToList();

                var dnsServers = props.DnsAddresses
                    .Select(d => d.ToString())
                    .ToList();

                return new NetworkAdapterInfo(
                    Name: nic.Name,
                    Id: nic.Id,
                    Type: nic.NetworkInterfaceType.ToString(),
                    Status: nic.OperationalStatus.ToString(),
                    Speed: nic.Speed,
                    PhysicalAddress: nic.GetPhysicalAddress().ToString(),
                    IpAddresses: ipAddresses,
                    Gateways: gateways,
                    DnsServers: dnsServers
                );
            })
            .ToList();

        return new EnvironmentSnapshot(
            CapturedAt: DateTimeOffset.UtcNow,
            MachineName: Environment.MachineName,
            OsDescription: RuntimeInformation.OSDescription,
            OsVersion: Environment.OSVersion.ToString(),
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            AppVersion: typeof(EnvironmentSnapshotCollector).Assembly.GetName().Version?.ToString() ?? "unknown",
            DetectedDefaultGatewayIPv4: detectedGateway?.ToString(),
            NetworkAdapters: adapters
        );
    }
}
