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
}
