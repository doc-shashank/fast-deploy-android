namespace FastDeploy.Application.Ports;

public sealed record AdbOperationResult(int ExitCode, string StdOut, string StdErr)
{
    public bool IsSuccess => ExitCode == 0;
    public string CombinedOutput => string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : $"{StdOut}\n{StdErr}".Trim();
}

public sealed record AdbDeviceSnapshot(
    string TransportId,
    string State,
    string? Model,
    string? DeviceName
);

public sealed record MdnsServiceSnapshot(
    string ServiceName,
    string ServiceType,
    string Endpoint
);

public sealed record AdbForwardSnapshot(
    string Target,
    string Local,
    string Remote
);

public interface IAdbGateway
{
    string ExecutablePath { get; }
    Task<string?> GetVersionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default);
    Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default);
    Task<string?> GetPropAsync(string target, string propertyName, CancellationToken cancellationToken = default);
    Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdbForwardSnapshot>> ListForwardsAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdbForwardSnapshot>>([]);
    Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken cancellationToken = default);
    Task RemoveForwardAsync(string target, int localPort, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> LaunchAppAsync(string target, string packageName, CancellationToken cancellationToken = default);
}
