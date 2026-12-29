using System.Text.RegularExpressions;
using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Deployments;

public sealed record UninstallAppCommand(
    string DeviceId,
    string PackageName,
    bool KeepData = false,
    int TimeoutSeconds = 60
);

public sealed record UninstallAppResponse(
    string DeviceId,
    string ResolvedTarget,
    string PackageName,
    bool KeepData,
    bool AutoApproved,
    string AdbOutput
);

public sealed partial class UninstallAppHandler(
    IDeviceRepository repository,
    IAdbGateway adb,
    ICompanionBridge bridge,
    IHostEnvironmentInfo hostEnv,
    TimeProvider timeProvider)
{
    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z][a-zA-Z0-9_]*)+$")]
    private static partial Regex PackageNameRegex();

    public async Task<Result<UninstallAppResponse>> HandleAsync(
        UninstallAppCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Device.IsValidDeviceId(command.DeviceId))
            return DeviceErrors.InvalidId(command.DeviceId);

        if (string.IsNullOrWhiteSpace(command.PackageName) || !PackageNameRegex().IsMatch(command.PackageName))
            return DeployErrors.InvalidPackageName(command.PackageName);

        if (string.Equals(command.PackageName, CompanionConstants.PackageId, StringComparison.OrdinalIgnoreCase))
            return DeployErrors.SelfUninstallForbidden();

        if (command.TimeoutSeconds is < 5 or > 600)
            return DeployErrors.InvalidTimeout(command.TimeoutSeconds);

        var device = await repository.GetByIdAsync(command.DeviceId, cancellationToken);
        if (device is null)
            return DeviceErrors.NotFound(command.DeviceId);

        if (await adb.GetVersionAsync(cancellationToken) is null)
            return DeployErrors.AdbUnavailable(adb.ExecutablePath);

        ResolvedDeviceTarget? resolved;
        try
        {
            resolved = await DeviceTargetResolver.ResolveAndConnectAsync(device, adb, cancellationToken);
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

        var isTargetInstalled = await adb.IsPackageInstalledAsync(resolved.AdbTarget, command.PackageName, cancellationToken);
        if (!isTargetInstalled)
            return DeployErrors.PackageNotInstalled(command.PackageName, command.DeviceId);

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
            var approvalReq = new UninstallApprovalRequest(
                RequestId: session.RequestId,
                PackageName: command.PackageName,
                KeepData: command.KeepData,
                HostName: hostEnv.MachineName,
                TimeoutSeconds: command.TimeoutSeconds,
                RequestedAtUtc: timeProvider.GetUtcNow());

            var approval = await session.RequestAndAwaitUninstallApprovalAsync(
                approvalReq,
                TimeSpan.FromSeconds(command.TimeoutSeconds),
                cancellationToken);

            switch (approval.Outcome)
            {
                case ApprovalOutcome.Denied:
                    return DeployErrors.UninstallRejectedByUser(command.PackageName, command.DeviceId);
                case ApprovalOutcome.TimedOut:
                    return DeployErrors.ApprovalTimeout(command.TimeoutSeconds, command.DeviceId);
                case ApprovalOutcome.BridgeError:
                    return DeployErrors.BridgeError(approval.ErrorMessage ?? "Companion App bridge error.");
            }

            var uninstallRes = await adb.UninstallPackageAsync(
                resolved.AdbTarget,
                command.PackageName,
                command.KeepData,
                cancellationToken);

            await session.ReportCompletionAsync(
                new InstallCompletionNotification(
                    uninstallRes.IsSuccess,
                    uninstallRes.CombinedOutput,
                    timeProvider.GetUtcNow()),
                cancellationToken);

            if (!uninstallRes.IsSuccess)
                return DeployErrors.AdbCommandFailed("uninstall", uninstallRes.CombinedOutput);

            return new UninstallAppResponse(
                command.DeviceId,
                resolved.AdbTarget,
                command.PackageName,
                command.KeepData,
                approval.AutoApproved,
                uninstallRes.CombinedOutput);
        }
    }
}
