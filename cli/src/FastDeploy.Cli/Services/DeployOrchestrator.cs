using FastDeploy.Cli.Models;

namespace FastDeploy.Cli.Services;

public sealed record DeployOptions(
    string DeviceId,
    string ApkPath,
    int TimeoutSeconds = 60,
    bool AllowDowngrade = false,
    bool GrantPermissions = false,
    bool LaunchAfterInstall = false
);

public sealed record DeployResult(
    int ExitCode,
    string Status,
    string Message,
    string? DeviceId = null,
    string? ResolvedTarget = null,
    ApkMetadata? Apk = null,
    string? AdbOutput = null
);

public sealed class DeployOrchestrator
{
    private readonly IDeviceRegistry _registry;
    private readonly IAdbRunner _adb;
    private readonly IApkInspector _inspector;
    private readonly ICompanionBridge _bridge;

    public DeployOrchestrator(
        IDeviceRegistry registry,
        IAdbRunner adb,
        IApkInspector inspector,
        ICompanionBridge bridge)
    {
        _registry = registry;
        _adb = adb;
        _inspector = inspector;
        _bridge = bridge;
    }

    public async Task<DeployResult> DeployAsync(DeployOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(options.DeviceId) || string.IsNullOrWhiteSpace(options.ApkPath))
        {
            return new DeployResult(ExitCodes.InvalidInput, "invalid_input", "Both --device and --app are required.");
        }

        if (options.TimeoutSeconds < 5 || options.TimeoutSeconds > 600)
        {
            return new DeployResult(ExitCodes.InvalidInput, "invalid_input", "--timeout must be between 5 and 600 seconds.");
        }

        ApkMetadata apk;
        try
        {
            apk = await _inspector.InspectAsync(options.ApkPath, ct);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
        {
            return new DeployResult(ExitCodes.InvalidInput, "invalid_apk", ex.Message, DeviceId: options.DeviceId);
        }

        var record = await _registry.GetAsync(options.DeviceId, ct);
        if (record is null)
        {
            return new DeployResult(
                ExitCodes.DeviceUnavailable,
                "device_not_registered",
                $"Device '{options.DeviceId}' is not registered. Run 'fastdeploy register {options.DeviceId} ...' first.",
                DeviceId: options.DeviceId,
                Apk: apk);
        }

        var adbVersion = await _adb.GetVersionAsync(ct);
        if (adbVersion is null)
        {
            return new DeployResult(
                ExitCodes.AdbError,
                "adb_not_found",
                $"ADB executable '{_adb.AdbExecutable}' was not found or failed to run.",
                DeviceId: options.DeviceId,
                Apk: apk);
        }

        var resolved = await ResolveAndConnectAsync(record, ct);
        if (resolved is null)
        {
            return new DeployResult(
                ExitCodes.DeviceUnavailable,
                "device_offline",
                $"Device '{options.DeviceId}' could not be reached via Wireless ADB or mDNS.",
                DeviceId: options.DeviceId,
                Apk: apk);
        }

        // Update registry with latest endpoint & timestamp if changed
        var updatedRecord = record with
        {
            LastEndpoint = resolved.Endpoint ?? record.LastEndpoint,
            LastSeenAtUtc = DateTimeOffset.UtcNow
        };
        await _registry.UpsertAsync(updatedRecord, ct);

        var hasCompanion = await _adb.IsPackageInstalledAsync(resolved.AdbTarget, CompanionConstants.PackageId, ct);
        if (!hasCompanion)
        {
            return new DeployResult(
                ExitCodes.CompanionMissing,
                "companion_not_installed",
                $"FastDeploy Companion App ({CompanionConstants.PackageId}) is not installed on '{options.DeviceId}'. Re-run 'fastdeploy register {options.DeviceId} --force' to install it.",
                DeviceId: options.DeviceId,
                ResolvedTarget: resolved.AdbTarget,
                Apk: apk);
        }

        ICompanionBridgeSession session;
        try
        {
            session = await _bridge.OpenSessionAsync(resolved.AdbTarget, ct);
        }
        catch (Exception ex)
        {
            return new DeployResult(
                ExitCodes.AdbError,
                "bridge_error",
                $"Failed to connect to Companion App on '{options.DeviceId}': {ex.Message}",
                DeviceId: options.DeviceId,
                ResolvedTarget: resolved.AdbTarget,
                Apk: apk);
        }

        await using (session)
        {
            var requestDto = new IncomingInstallRequestDto(
                RequestId: session.RequestId,
                PackageName: apk.PackageName,
                AppLabel: apk.AppLabel,
                VersionName: apk.VersionName,
                VersionCode: apk.VersionCode,
                FileSizeBytes: apk.FileSizeBytes,
                Sha256: apk.Sha256,
                HostName: Environment.MachineName,
                TimeoutSeconds: options.TimeoutSeconds,
                RequestedAtUtc: DateTimeOffset.UtcNow.ToString("O")
            );

            var approval = await session.RequestAndAwaitApprovalAsync(
                requestDto,
                TimeSpan.FromSeconds(options.TimeoutSeconds),
                ct);

            if (approval.Outcome == ApprovalOutcome.Denied)
            {
                return new DeployResult(
                    ExitCodes.RejectedByUser,
                    "rejected",
                    $"Installation of {apk.PackageName} was denied on '{options.DeviceId}'.",
                    DeviceId: options.DeviceId,
                    ResolvedTarget: resolved.AdbTarget,
                    Apk: apk);
            }

            if (approval.Outcome == ApprovalOutcome.TimedOut)
            {
                return new DeployResult(
                    ExitCodes.ApprovalTimeout,
                    "timeout",
                    $"Approval timed out after {options.TimeoutSeconds}s on '{options.DeviceId}'.",
                    DeviceId: options.DeviceId,
                    ResolvedTarget: resolved.AdbTarget,
                    Apk: apk);
            }

            if (approval.Outcome != ApprovalOutcome.Approved)
            {
                return new DeployResult(
                    ExitCodes.AdbError,
                    "bridge_error",
                    approval.ErrorMessage ?? "Companion App bridge reported an error.",
                    DeviceId: options.DeviceId,
                    ResolvedTarget: resolved.AdbTarget,
                    Apk: apk);
            }

            var installResult = await _adb.InstallApkAsync(
                resolved.AdbTarget,
                apk.FilePath,
                options.AllowDowngrade,
                options.GrantPermissions,
                ct);

            await session.ReportCompletionAsync(
                new CompleteInstallRequestDto(
                    Success: installResult.IsSuccess,
                    AdbOutput: installResult.CombinedOutput,
                    InstalledAtUtc: DateTimeOffset.UtcNow.ToString("O")),
                ct);

            if (!installResult.IsSuccess)
            {
                return new DeployResult(
                    ExitCodes.AdbError,
                    "install_failed",
                    $"ADB install failed on '{options.DeviceId}': {installResult.CombinedOutput}",
                    DeviceId: options.DeviceId,
                    ResolvedTarget: resolved.AdbTarget,
                    Apk: apk,
                    AdbOutput: installResult.CombinedOutput);
            }

            if (options.LaunchAfterInstall)
            {
                await _adb.LaunchAppAsync(resolved.AdbTarget, apk.PackageName, ct);
            }

            return new DeployResult(
                ExitCodes.Success,
                "installed",
                $"Installed {apk.PackageName} ({apk.VersionName}) on '{options.DeviceId}'.",
                DeviceId: options.DeviceId,
                ResolvedTarget: resolved.AdbTarget,
                Apk: apk,
                AdbOutput: installResult.CombinedOutput);
        }
    }

    public async Task<ResolvedTargetInfo?> ResolveAndConnectAsync(DeviceRecord record, CancellationToken ct = default)
    {
        var onlineDevices = (await _adb.ListDevicesAsync(ct))
            .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 1. Direct match on already-connected transport ID (endpoint or mDNS transport)
        foreach (var d in onlineDevices)
        {
            if (IsTransportMatch(d.TransportId, record))
            {
                return new ResolvedTargetInfo(d.TransportId, ExtractEndpoint(d.TransportId));
            }
        }

        // 2. Match by hardware serial on already-connected devices
        if (!string.IsNullOrWhiteSpace(record.Serial))
        {
            foreach (var d in onlineDevices)
            {
                var serial = await _adb.GetPropAsync(d.TransportId, "ro.serialno", ct);
                if (string.Equals(serial, record.Serial, StringComparison.OrdinalIgnoreCase))
                {
                    return new ResolvedTargetInfo(d.TransportId, ExtractEndpoint(d.TransportId));
                }
            }
        }

        // 3. Auto-discover latest Wireless Debugging port via mDNS
        var mdnsServices = await _adb.ListMdnsServicesAsync(ct);
        var tlsConnectServices = mdnsServices
            .Where(s => s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var candidateMdns = tlsConnectServices.FirstOrDefault(s =>
            (!string.IsNullOrWhiteSpace(record.MdnsServiceName) &&
             string.Equals(s.ServiceName, record.MdnsServiceName, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(record.Serial) &&
             s.ServiceName.Contains(record.Serial, StringComparison.OrdinalIgnoreCase)));

        if (candidateMdns is not null)
        {
            var connectRes = await _adb.ConnectAsync(candidateMdns.Endpoint, ct);
            if (connectRes.IsSuccess && !connectRes.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase))
            {
                return new ResolvedTargetInfo(candidateMdns.Endpoint, candidateMdns.Endpoint);
            }
        }

        // 4. Fallback to last-known static IP:port endpoint
        if (!string.IsNullOrWhiteSpace(record.LastEndpoint))
        {
            var connectRes = await _adb.ConnectAsync(record.LastEndpoint, ct);
            if (connectRes.IsSuccess &&
                !connectRes.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase) &&
                !connectRes.CombinedOutput.Contains("cannot connect", StringComparison.OrdinalIgnoreCase))
            {
                return new ResolvedTargetInfo(record.LastEndpoint, record.LastEndpoint);
            }
        }

        return null;
    }

    private static bool IsTransportMatch(string transportId, DeviceRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.LastEndpoint) &&
            string.Equals(transportId, record.LastEndpoint, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(record.MdnsServiceName) &&
            transportId.StartsWith(record.MdnsServiceName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(record.Serial) &&
            string.Equals(transportId, record.Serial, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string? ExtractEndpoint(string transportId)
    {
        return transportId.Contains(':') ? transportId : null;
    }

    public sealed record ResolvedTargetInfo(string AdbTarget, string? Endpoint);
}
