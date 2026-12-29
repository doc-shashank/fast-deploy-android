using FastDeploy.Application.Ports;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Devices;

internal sealed record ResolvedDeviceTarget(string AdbTarget, string? Endpoint);

internal static class DeviceTargetResolver
{
    public static async Task<ResolvedDeviceTarget?> ResolveAndConnectAsync(
        Device device,
        IAdbGateway adb,
        CancellationToken cancellationToken)
    {
        var online = (await adb.ListDevicesAsync(cancellationToken))
            .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var candidate in online)
        {
            if (device.MatchesTransport(candidate.TransportId))
                return new ResolvedDeviceTarget(candidate.TransportId, candidate.TransportId.Contains(':') ? candidate.TransportId : null);
        }

        if (!string.IsNullOrWhiteSpace(device.Serial))
        {
            foreach (var candidate in online)
            {
                var serial = await adb.GetPropAsync(candidate.TransportId, "ro.serialno", cancellationToken);
                if (string.Equals(serial, device.Serial, StringComparison.OrdinalIgnoreCase))
                    return new ResolvedDeviceTarget(candidate.TransportId, candidate.TransportId.Contains(':') ? candidate.TransportId : null);
            }
        }

        var mdnsServices = await adb.ListMdnsServicesAsync(cancellationToken);
        var mdnsMatch = mdnsServices.FirstOrDefault(s =>
            s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
            device.MatchesMdnsService(s.ServiceName));

        if (mdnsMatch is not null)
        {
            var connectRes = await adb.ConnectAsync(mdnsMatch.Endpoint, cancellationToken);
            if (AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
                return new ResolvedDeviceTarget(mdnsMatch.Endpoint, mdnsMatch.Endpoint);
        }

        if (!string.IsNullOrWhiteSpace(device.LastEndpoint))
        {
            var connectRes = await adb.ConnectAsync(device.LastEndpoint, cancellationToken);
            if (AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
            {
                return new ResolvedDeviceTarget(device.LastEndpoint, device.LastEndpoint);
            }
        }

        return null;
    }
}
