using FastDeploy.Application.Ports;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Devices;

public sealed record RegisterDeviceCommand(
    string DeviceId,
    string? Host = null,
    string? PairEndpoint = null,
    string? PairingCode = null,
    bool SkipCompanionInstall = false,
    string? ExplicitCompanionApkPath = null,
    bool ForceOverwrite = false
);

public sealed record DeviceDto(
    string DeviceId,
    string? Serial,
    string? MdnsServiceName,
    string? LastEndpoint,
    string? Model,
    DateTimeOffset RegisteredAtUtc,
    DateTimeOffset LastSeenAtUtc
);

public sealed record RegisterDeviceResponse(
    DeviceDto Device,
    string CompanionStatus
);

public sealed class RegisterDeviceHandler(
    IDeviceRepository repository,
    IAdbGateway adb,
    ICompanionApkLocator companionLocator,
    TimeProvider timeProvider)
{
    public async Task<Result<RegisterDeviceResponse>> HandleAsync(
        RegisterDeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Device.IsValidDeviceId(command.DeviceId))
            return DeviceErrors.InvalidId(command.DeviceId);

        if (!string.IsNullOrWhiteSpace(command.PairEndpoint) && string.IsNullOrWhiteSpace(command.PairingCode))
            return DeviceErrors.PairingCodeRequired();

        var existing = await repository.GetByIdAsync(command.DeviceId, cancellationToken);
        if (existing is not null && !command.ForceOverwrite)
            return DeviceErrors.AlreadyRegistered(command.DeviceId);

        if (await adb.GetVersionAsync(cancellationToken) is null)
            return DeployErrors.AdbUnavailable(adb.ExecutablePath);

        if (!string.IsNullOrWhiteSpace(command.PairEndpoint))
        {
            var pairRes = await adb.PairAsync(command.PairEndpoint, command.PairingCode!, cancellationToken);
            if (!pairRes.IsSuccess || pairRes.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase))
                return DeployErrors.AdbCommandFailed("pair", pairRes.CombinedOutput);
        }

        string? target = null;
        string? mdnsServiceName = null;
        string? resolvedEndpoint = command.Host;

        if (!string.IsNullOrWhiteSpace(command.Host))
        {
            var connectRes = await adb.ConnectAsync(command.Host, cancellationToken);
            if (!AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
            {
                return DeviceErrors.Offline(command.DeviceId);
            }
            target = command.Host;
        }
        else
        {
            var pairHost = AdbDiscoveryHelpers.ExtractHost(command.PairEndpoint);
            var maxAttempts = pairHost is not null ? 5 : 1;
            MdnsServiceSnapshot? tlsService = null;

            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                var mdnsServices = await adb.ListMdnsServicesAsync(cancellationToken);
                tlsService = mdnsServices.FirstOrDefault(s =>
                    s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                    (pairHost is null || AdbDiscoveryHelpers.EndpointMatchesHost(s.Endpoint, pairHost)));

                if (tlsService is not null)
                    break;

                if (attempt + 1 < maxAttempts)
                    await Task.Delay(TimeSpan.FromMilliseconds(500), timeProvider, cancellationToken);
            }

            if (tlsService is not null)
            {
                mdnsServiceName = tlsService.ServiceName;
                resolvedEndpoint = tlsService.Endpoint;
                var connectRes = await adb.ConnectAsync(tlsService.Endpoint, cancellationToken);
                if (AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
                {
                    target = tlsService.Endpoint;
                }
            }

            if (target is null)
            {
                if (!string.IsNullOrWhiteSpace(command.PairEndpoint))
                {
                    return DeviceErrors.Offline(command.DeviceId);
                }

                IReadOnlyList<AdbDeviceSnapshot> allDevices;
                try
                {
                    allDevices = await adb.ListDevicesAsync(cancellationToken);
                }
                catch (InvalidOperationException ex)
                {
                    return DeployErrors.AdbCommandFailed("devices", ex.Message);
                }

                var online = allDevices
                    .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (online.Count == 1)
                {
                    target = online[0].TransportId;
                    resolvedEndpoint ??= target.Contains(':') ? target : null;
                }
                else
                {
                    return DeviceErrors.AmbiguousDiscovery();
                }
            }
        }

        var serial = await adb.GetPropAsync(target, "ro.serialno", cancellationToken);
        var model = await adb.GetPropAsync(target, "ro.product.model", cancellationToken);

        if (mdnsServiceName is null)
        {
            var mdnsServices = await adb.ListMdnsServicesAsync(cancellationToken);
            var matched = mdnsServices.FirstOrDefault(s =>
                s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                ((resolvedEndpoint is not null && string.Equals(s.Endpoint, resolvedEndpoint, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(serial) && s.ServiceName.Contains(serial, StringComparison.OrdinalIgnoreCase))));
            mdnsServiceName = matched?.ServiceName;
        }

        var companionStatus = "skipped";
        if (!command.SkipCompanionInstall)
        {
            var apkPath = companionLocator.ResolveApkPath(command.ExplicitCompanionApkPath);
            if (apkPath is not null)
            {
                var installRes = await adb.InstallApkAsync(target, apkPath, allowDowngrade: false, grantPermissions: true, cancellationToken);
                if (!installRes.IsSuccess)
                    return DeployErrors.AdbCommandFailed("install companion", installRes.CombinedOutput);
                companionStatus = "installed";
            }
            else
            {
                var alreadyInstalled = await adb.IsPackageInstalledAsync(target, CompanionConstants.PackageId, cancellationToken);
                companionStatus = alreadyInstalled ? "already_installed" : "apk_not_found";
            }
        }

        var now = timeProvider.GetUtcNow();
        Device device;
        if (existing is not null)
        {
            existing.UpdateRegistration(serial, mdnsServiceName, resolvedEndpoint, model, now);
            device = existing;
        }
        else
        {
            var created = Device.Register(command.DeviceId, serial, mdnsServiceName, resolvedEndpoint, model, now);
            if (!created.IsSuccess)
                return created.Error!;
            device = created.Value;
        }

        await repository.SaveAsync(device, cancellationToken);

        return new RegisterDeviceResponse(
            new DeviceDto(
                device.DeviceId,
                device.Serial,
                device.MdnsServiceName,
                device.LastEndpoint,
                device.Model,
                device.RegisteredAtUtc,
                device.LastSeenAtUtc),
            companionStatus);
    }
}
