using FastDeploy.Application.Ports;

namespace FastDeploy.Application.UseCases.Devices;

internal static class AdbDiscoveryHelpers
{
    public static bool IsConnectSuccessful(AdbOperationResult result)
    {
        if (!result.IsSuccess)
            return false;

        var output = result.CombinedOutput;
        return !output.Contains("failed", StringComparison.OrdinalIgnoreCase) &&
               !output.Contains("cannot connect", StringComparison.OrdinalIgnoreCase) &&
               !output.Contains("unable to connect", StringComparison.OrdinalIgnoreCase) &&
               !output.Contains("refused", StringComparison.OrdinalIgnoreCase) &&
               !output.Contains("no route", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ExtractHost(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return null;

        var trimmed = endpoint.Trim();
        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            return closeBracket > 0 ? trimmed[..(closeBracket + 1)] : trimmed;
        }

        var colon = trimmed.LastIndexOf(':');
        return colon > 0 ? trimmed[..colon] : trimmed;
    }

    public static bool EndpointMatchesHost(string endpoint, string host)
    {
        var extracted = ExtractHost(endpoint);
        return extracted is not null &&
               string.Equals(extracted, host, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUsbTransport(string transportId)
    {
        if (string.IsNullOrWhiteSpace(transportId))
            return false;

        return !transportId.Contains(':') &&
               !transportId.Contains("._adb-tls-", StringComparison.OrdinalIgnoreCase);
    }

    public static (string Host, int? Port) ParseHostAndOptionalPort(string endpoint)
    {
        var trimmed = endpoint.Trim();
        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            if (closeBracket > 0)
            {
                var hostPart = trimmed[..(closeBracket + 1)];
                if (closeBracket + 2 < trimmed.Length && trimmed[closeBracket + 1] == ':' &&
                    int.TryParse(trimmed[(closeBracket + 2)..], out var parsedPort))
                {
                    return (hostPart, parsedPort);
                }
                return (hostPart, null);
            }
        }

        var colon = trimmed.LastIndexOf(':');
        if (colon > 0 && colon + 1 < trimmed.Length && int.TryParse(trimmed[(colon + 1)..], out var port))
        {
            return (trimmed[..colon], port);
        }

        return (trimmed, null);
    }
}
