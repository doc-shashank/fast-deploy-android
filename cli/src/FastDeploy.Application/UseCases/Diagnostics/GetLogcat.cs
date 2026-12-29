using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Diagnostics;

public sealed record GetLogcatCommand(
    string DeviceId,
    string? PackageName = null,
    IReadOnlyList<string>? Tags = null,
    string? MinLevel = null,
    bool ClearFirst = false,
    int? Lines = null,
    bool Follow = false,
    int TimeoutSeconds = 60
);

public sealed record LogcatSnapshotResponse(
    string DeviceId,
    string ResolvedTarget,
    string? PackageName,
    int? Pid,
    string FilterSummary,
    bool AutoApproved,
    IReadOnlyList<string> Lines
);

public sealed record LogcatStreamResponse(
    string DeviceId,
    string ResolvedTarget,
    string? PackageName,
    int? Pid,
    string FilterSummary,
    bool AutoApproved,
    int ExitCode
);

public sealed class GetLogcatHandler(
    IDeviceRepository repository,
    IAdbGateway adb,
    ICompanionBridge bridge,
    IHostEnvironmentInfo hostEnv,
    TimeProvider timeProvider)
{
    private static readonly HashSet<string> ValidLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "V", "D", "I", "W", "E", "F", "S"
    };

    public async Task<Result<LogcatSnapshotResponse>> GetSnapshotAsync(
        GetLogcatCommand command,
        CancellationToken cancellationToken = default)
    {
        var prep = await PrepareAsync(command, isFollow: false, cancellationToken);
        if (!prep.IsSuccess)
            return prep.Error!;

        var ctx = prep.Value;
        var maxLines = command.Lines ?? 100;
        var res = await adb.GetLogcatSnapshotAsync(ctx.ResolvedTarget, ctx.Filter, maxLines, cancellationToken);
        if (!res.IsSuccess)
            return DeployErrors.AdbCommandFailed("logcat", res.CombinedOutput);

        var lines = res.StdOut
            .Split(["\r\n", "\n"], StringSplitOptions.None)
            .Where(l => !string.IsNullOrEmpty(l))
            .ToList();

        return new LogcatSnapshotResponse(
            command.DeviceId,
            ctx.ResolvedTarget,
            command.PackageName,
            ctx.Pid,
            ctx.FilterSummary,
            ctx.AutoApproved,
            lines);
    }

    public async Task<Result<LogcatStreamResponse>> StreamAsync(
        GetLogcatCommand command,
        Action<string> onLine,
        CancellationToken cancellationToken = default)
    {
        var prep = await PrepareAsync(command, isFollow: true, cancellationToken);
        if (!prep.IsSuccess)
            return prep.Error!;

        var ctx = prep.Value;
        var exitCode = await adb.StreamLogcatAsync(ctx.ResolvedTarget, ctx.Filter, onLine, cancellationToken);
        return new LogcatStreamResponse(
            command.DeviceId,
            ctx.ResolvedTarget,
            command.PackageName,
            ctx.Pid,
            ctx.FilterSummary,
            ctx.AutoApproved,
            exitCode);
    }

    private async Task<Result<PreparedLogcat>> PrepareAsync(
        GetLogcatCommand command,
        bool isFollow,
        CancellationToken cancellationToken)
    {
        if (!Device.IsValidDeviceId(command.DeviceId))
            return DeviceErrors.InvalidId(command.DeviceId);

        if (command.TimeoutSeconds is < 5 or > 600)
            return DeployErrors.InvalidTimeout(command.TimeoutSeconds);

        string? normalizedLevel = null;
        if (!string.IsNullOrWhiteSpace(command.MinLevel))
        {
            var trimmed = command.MinLevel.Trim().ToUpperInvariant();
            if (!ValidLevels.Contains(trimmed))
                return DeployErrors.InvalidLogLevel(command.MinLevel);
            normalizedLevel = trimmed;
        }

        if (command.Lines.HasValue && command.Lines.Value is < 1 or > 50000)
            return DeployErrors.InvalidLineCount(command.Lines.Value);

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

        var tags = (command.Tags ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var filterSummary = BuildFilterSummary(command.PackageName, tags, normalizedLevel, isFollow, command.Lines);

        bool autoApproved;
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
            var approvalReq = new LogcatApprovalRequest(
                RequestId: session.RequestId,
                PackageName: command.PackageName,
                FilterSummary: filterSummary,
                Follow: isFollow,
                HostName: hostEnv.MachineName,
                TimeoutSeconds: command.TimeoutSeconds,
                RequestedAtUtc: timeProvider.GetUtcNow());

            var approval = await session.RequestAndAwaitLogcatApprovalAsync(
                approvalReq,
                TimeSpan.FromSeconds(command.TimeoutSeconds),
                cancellationToken);

            switch (approval.Outcome)
            {
                case ApprovalOutcome.Denied:
                    return DeployErrors.LogcatRejectedByUser(command.DeviceId);
                case ApprovalOutcome.TimedOut:
                    return DeployErrors.ApprovalTimeout(command.TimeoutSeconds, command.DeviceId);
                case ApprovalOutcome.BridgeError:
                    return DeployErrors.BridgeError(approval.ErrorMessage ?? "Companion App bridge error.");
            }

            autoApproved = approval.AutoApproved;
        }

        if (command.ClearFirst)
        {
            var clearRes = await adb.ClearLogcatAsync(resolved.AdbTarget, cancellationToken);
            if (!clearRes.IsSuccess)
                return DeployErrors.AdbCommandFailed("logcat -c", clearRes.CombinedOutput);
        }

        int? pid = null;
        if (!string.IsNullOrWhiteSpace(command.PackageName))
        {
            pid = await adb.GetProcessIdAsync(resolved.AdbTarget, command.PackageName, cancellationToken);
        }

        return new PreparedLogcat(
            ResolvedTarget: resolved.AdbTarget,
            Pid: pid,
            Filter: new LogcatAdbFilter(pid, tags, normalizedLevel),
            FilterSummary: filterSummary,
            AutoApproved: autoApproved);
    }

    private static string BuildFilterSummary(
        string? packageName,
        IReadOnlyList<string> tags,
        string? minLevel,
        bool isFollow,
        int? lines)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(packageName)) parts.Add($"package:{packageName}");
        if (tags.Count > 0) parts.Add($"tags:{string.Join(',', tags)}");
        if (!string.IsNullOrWhiteSpace(minLevel)) parts.Add($"level:{minLevel}+");
        parts.Add(isFollow ? "mode:follow" : $"mode:snapshot({lines ?? 100})");
        return string.Join(" | ", parts);
    }

    private sealed record PreparedLogcat(
        string ResolvedTarget,
        int? Pid,
        LogcatAdbFilter Filter,
        string FilterSummary,
        bool AutoApproved);
}
