using System.Net;

namespace Stegosaur.Core.Targets;

public static class BuiltInTargets
{
    public static readonly IPAddress CloudflareDns = IPAddress.Parse("1.1.1.1");
    public static readonly IPAddress GoogleDns = IPAddress.Parse("8.8.8.8");

    // We use a stable public IPv4 destination to ask Windows which next-hop it would use.
    // This does not mean we are pinging this address; it is only used for routing selection.
    public static readonly IPAddress DefaultGatewaySelectionDestinationV4 = CloudflareDns;
}
