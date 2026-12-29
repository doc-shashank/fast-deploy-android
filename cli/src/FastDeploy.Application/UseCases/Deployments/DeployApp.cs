using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Deployments;

public sealed record DeployAppCommand(
    string DeviceId,
    string ApkPath,
    int TimeoutSeconds = 60,
    bool AllowDowngrade = false,
    bool GrantPermissions = false,
    bool LaunchAfterInstall = false
);

public sealed record ApkSummaryDto(
    string FilePath,
    string PackageName,
    string AppLabel,
    string VersionName,
    long VersionCode,
    long FileSizeBytes,
    string Sha256
);

public sealed record DeployAppResponse(
    string DeviceId,
    string ResolvedTarget,
    ApkSummaryDto Apk,
    string AdbOutput,
    bool? LaunchSucceeded = null,
    string? LaunchOutput = null
);

public sealed class DeployAppHandler(
    IDeviceRepository repository,
    IAdbGateway adb,
    IApkInspector inspector,
    ICompanionBridge bridge,
    IHostEnvironmentInfo hostEnv,
    TimeProvider timeProvider)
{
    public async Task<Result<DeployAppResponse>> HandleAsync(
        DeployAppCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Device.IsValidDeviceId(command.DeviceId))
            return DeviceErrors.InvalidId(command.DeviceId);

        if (command.TimeoutSeconds is < 5 or > 600)
            return DeployErrors.InvalidTimeout(command.TimeoutSeconds);

        var apkResult = await inspector.InspectAsync(command.ApkPath, cancellationToken);
        if (!apkResult.IsSuccess)
            return apkResult.Error!;
        var apk = apkResult.Value;

        var device = await repository.GetByIdAsync(command.DeviceId, cancellationToken);
        if (device is null)
            return DeviceErrors.NotFound(command.DeviceId);

        if (await adb.GetVersionAsync(cancellationToken) is null)
            return DeployErrors.AdbUnavailable(adb.ExecutablePath);

        ResolvedTarget? resolved;
        try
        {
            resolved = await ResolveAndConnectAsync(device, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return DeployErrors.AdbCommandFailed("devices", ex.Message);
        }
        if (resolved is null)
            return DeviceErrors.Offline(command.DeviceId);

        device.RecordSeen(resolved.Endpoint, timeProvider.GetUtcNow());
        await repository.SaveAsync(device, cancellationToken);

        var hasCompanion = await adb.IsPackageInstalledAsync(resolved.AdbTarget, CompanionConstants.PackageId, cancellationToken);
        if (!hasCompanion)
            return DeployErrors.CompanionNotInstalled(command.DeviceId);

        ICompanionBridgeSession session;
        try
        {
            session = await bridge.OpenSessionAsync(resolved.AdbTarget, cancellationToken);
        }
        catch (Exception ex)
        {
            return DeployErrors.BridgeError($"Failed to connect to Companion App on '{command.DeviceId}': {ex.Message}");
        }

        await using (session)
        {
            var approvalReq = new InstallApprovalRequest(
                RequestId: session.RequestId,
                PackageName: apk.PackageName,
                AppLabel: apk.AppLabel,
                VersionName: apk.VersionName,
                VersionCode: apk.VersionCode,
                FileSizeBytes: apk.FileSizeBytes,
                Sha256: apk.Sha256,
                HostName: hostEnv.MachineName,
                TimeoutSeconds: command.TimeoutSeconds,
                RequestedAtUtc: timeProvider.GetUtcNow());

            var approval = await session.RequestAndAwaitApprovalAsync(
                approvalReq,
                TimeSpan.FromSeconds(command.TimeoutSeconds),
                cancellationToken);

            switch (approval.Outcome)
            {
                case ApprovalOutcome.Denied:
                    return DeployErrors.RejectedByUser(apk.PackageName, command.DeviceId);
                case ApprovalOutcome.TimedOut:
                    return DeployErrors.ApprovalTimeout(command.TimeoutSeconds, command.DeviceId);
                case ApprovalOutcome.BridgeError:
                    return DeployErrors.BridgeError(approval.ErrorMessage ?? "Companion App bridge error.");
            }

            var installRes = await adb.InstallApkAsync(
                resolved.AdbTarget,
                apk.FilePath,
                command.AllowDowngrade,
                command.GrantPermissions,
                cancellationToken);

            await session.ReportCompletionAsync(
                new InstallCompletionNotification(
                    installRes.IsSuccess,
                    installRes.CombinedOutput,
                    timeProvider.GetUtcNow()),
                cancellationToken);

            if (!installRes.IsSuccess)
                return DeployErrors.AdbCommandFailed("install", installRes.CombinedOutput);

            bool? launchSucceeded = null;
            string? launchOutput = null;
            if (command.LaunchAfterInstall)
            {
                var launchRes = await adb.LaunchAppAsync(resolved.AdbTarget, apk.PackageName, cancellationToken);
                launchSucceeded = launchRes.IsSuccess;
                launchOutput = launchRes.CombinedOutput;
            }

            return new DeployAppResponse(
                command.DeviceId,
                resolved.AdbTarget,
                new ApkSummaryDto(
                    apk.FilePath,
                    apk.PackageName,
                    apk.AppLabel,
                    apk.VersionName,
                    apk.VersionCode,
                    apk.FileSizeBytes,
                    apk.Sha256),
                installRes.CombinedOutput,
                launchSucceeded,
                launchOutput);
        }
    }

    private async Task<ResolvedTarget?> ResolveAndConnectAsync(Device device, CancellationToken cancellationToken)
    {
        var online = (await adb.ListDevicesAsync(cancellationToken))
            .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var candidate in online)
        {
            if (device.MatchesTransport(candidate.TransportId))
                return new ResolvedTarget(candidate.TransportId, candidate.TransportId.Contains(':') ? candidate.TransportId : null);
        }

        if (!string.IsNullOrWhiteSpace(device.Serial))
        {
            foreach (var candidate in online)
            {
                var serial = await adb.GetPropAsync(candidate.TransportId, "ro.serialno", cancellationToken);
                if (string.Equals(serial, device.Serial, StringComparison.OrdinalIgnoreCase))
                    return new ResolvedTarget(candidate.TransportId, candidate.TransportId.Contains(':') ? candidate.TransportId : null);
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
                return new ResolvedTarget(mdnsMatch.Endpoint, mdnsMatch.Endpoint);
        }

        if (!string.IsNullOrWhiteSpace(device.LastEndpoint))
        {
            var connectRes = await adb.ConnectAsync(device.LastEndpoint, cancellationToken);
            if (AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
            {
                return new ResolvedTarget(device.LastEndpoint, device.LastEndpoint);
            }
        }

        return null;
    }

    private sealed record ResolvedTarget(string AdbTarget, string? Endpoint);
}
