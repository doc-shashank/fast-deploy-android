using FastDeploy.Application.Ports;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;

namespace FastDeploy.Application.UseCases.Devices;

public sealed record ListDevicesQuery();

public sealed record DeviceStatusDto(
    string DeviceId,
    string? Model,
    string? Serial,
    string? Endpoint,
    string? MdnsServiceName,
    string Status,
    DateTimeOffset LastSeenAtUtc
);

public sealed record ListDevicesResponse(IReadOnlyList<DeviceStatusDto> Devices);

public sealed class ListDevicesHandler(
    IDeviceRepository repository,
    IAdbGateway adb)
{
    public async Task<Result<ListDevicesResponse>> HandleAsync(
        ListDevicesQuery query,
        CancellationToken cancellationToken = default)
    {
        var devices = await repository.ListAllAsync(cancellationToken);
        var adbAvailable = await adb.GetVersionAsync(cancellationToken) is not null;
        IReadOnlyList<AdbDeviceSnapshot> online;
        try
        {
            online = adbAvailable ? await adb.ListDevicesAsync(cancellationToken) : [];
        }
        catch (InvalidOperationException ex)
        {
            return DeployErrors.AdbCommandFailed("devices", ex.Message);
        }
        var mdnsServices = adbAvailable ? await adb.ListMdnsServicesAsync(cancellationToken) : [];

        var items = devices.Select(device =>
        {
            var isOnline = online.Any(t =>
                string.Equals(t.State, "device", StringComparison.OrdinalIgnoreCase) &&
                device.MatchesTransport(t.TransportId));

            var mdnsMatch = mdnsServices.FirstOrDefault(m =>
                m.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                device.MatchesMdnsService(m.ServiceName));

            var status = isOnline
                ? "online"
                : mdnsMatch is not null
                    ? "mdns_discovered"
                    : adbAvailable ? "offline" : "adb_unavailable";

            return new DeviceStatusDto(
                device.DeviceId,
                device.Model,
                device.Serial,
                mdnsMatch?.Endpoint ?? device.LastEndpoint,
                device.MdnsServiceName,
                status,
                device.LastSeenAtUtc);
        }).ToList();

        return new ListDevicesResponse(items);
    }
}
