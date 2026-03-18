using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Stegosaur.Core.Diagnostics;

public sealed record IspInfo(
    string? PublicIp,
    string? Isp,
    string? Organization,
    string? Asn,
    string? City,
    string? Region,
    string? Country,
    string? Timezone,
    bool Success
);

public static class IspDetector
{
    private static readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    static IspDetector()
    {
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Stegosaur/1.0");
    }

    /// <summary>
    /// Detects ISP information using HTTPS-based public metadata services.
    /// </summary>
    public static async Task<IspInfo> DetectAsync(CancellationToken cancellationToken = default)
    {
        var fromIpInfo = await TryDetectFromIpInfoAsync(cancellationToken);
        if (fromIpInfo != null)
        {
            return fromIpInfo;
        }

        return new IspInfo(null, null, null, null, null, null, null, null, Success: false);
    }

    private static async Task<IspInfo?> TryDetectFromIpInfoAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.GetStringAsync("https://ipinfo.io/json", cancellationToken);
            using var doc = JsonDocument.Parse(response);
            var root = doc.RootElement;

            var publicIp = GetStringOrNull(root, "ip");
            var organization = GetStringOrNull(root, "org");
            var city = GetStringOrNull(root, "city");
            var region = GetStringOrNull(root, "region");
            var country = GetStringOrNull(root, "country");
            var timezone = GetStringOrNull(root, "timezone");

            if (string.IsNullOrWhiteSpace(publicIp) && string.IsNullOrWhiteSpace(organization))
            {
                return null;
            }

            // ipinfo "org" commonly looks like "AS13335 Cloudflare, Inc.".
            string? asn = null;
            string? isp = organization;
            if (!string.IsNullOrWhiteSpace(organization) && organization.StartsWith("AS", StringComparison.OrdinalIgnoreCase))
            {
                var firstSpace = organization.IndexOf(' ');
                if (firstSpace > 2)
                {
                    asn = organization[..firstSpace];
                    isp = organization[(firstSpace + 1)..].Trim();
                }
            }

            return new IspInfo(
                PublicIp: publicIp,
                Isp: isp,
                Organization: organization,
                Asn: asn,
                City: city,
                Region: region,
                Country: country,
                Timezone: timezone,
                Success: true
            );
        }
        catch
        {
            return null;
        }
    }

    private static string? GetStringOrNull(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var prop) ? prop.GetString() : null;
    }
}
