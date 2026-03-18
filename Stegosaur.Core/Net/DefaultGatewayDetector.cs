using System;
using System.Net;
using System.Runtime.InteropServices;

namespace Stegosaur.Core.Net;

public static class DefaultGatewayDetector
{
    /// <summary>
    /// Best-effort detection of the effective IPv4 default gateway Windows would use to reach the given destination.
    /// Returns null if no next-hop is selected.
    /// </summary>
    public static IPAddress? TryGetEffectiveDefaultGatewayIPv4(IPAddress destinationIPv4)
    {
        if (destinationIPv4.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Destination must be IPv4.", nameof(destinationIPv4));
        }

        // GetBestRoute takes the destination as a 32-bit IPv4 address in network byte order.
        var destBytes = destinationIPv4.GetAddressBytes();
        if (destBytes.Length != 4)
        {
            return null;
        }

        uint dest = ((uint)destBytes[0] << 24) | ((uint)destBytes[1] << 16) | ((uint)destBytes[2] << 8) | destBytes[3];

        var route = default(MIB_IPFORWARDROW);
        var result = GetBestRoute(dest, 0, ref route);
        if (result != 0)
        {
            return null;
        }

        if (route.dwForwardNextHop == 0)
        {
            return null;
        }

        // dwForwardNextHop is in IPv4 network byte order (big-endian)
        // but stored as uint in host order on Windows (little-endian).
        // IPAddress expects bytes in network order (first byte = first octet).
        var gwBytes = new byte[]
        {
            (byte)(route.dwForwardNextHop & 0xFF),
            (byte)((route.dwForwardNextHop >> 8) & 0xFF),
            (byte)((route.dwForwardNextHop >> 16) & 0xFF),
            (byte)((route.dwForwardNextHop >> 24) & 0xFF),
        };

        return new IPAddress(gwBytes);
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetBestRoute(uint dwDestAddr, uint dwSourceAddr, ref MIB_IPFORWARDROW pBestRoute);

    // Minimal subset of MIB_IPFORWARDROW needed for GetBestRoute.
    // Layout must match Windows SDK.
    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_IPFORWARDROW
    {
        public uint dwForwardDest;
        public uint dwForwardMask;
        public uint dwForwardPolicy;
        public uint dwForwardNextHop;
        public int dwForwardIfIndex;
        public uint dwForwardType;
        public uint dwForwardProto;
        public uint dwForwardAge;
        public uint dwForwardNextHopAS;
        public uint dwForwardMetric1;
        public uint dwForwardMetric2;
        public uint dwForwardMetric3;
        public uint dwForwardMetric4;
        public uint dwForwardMetric5;
    }
}
