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

public sealed record LogcatAdbFilter(
    int? Pid = null,
    IReadOnlyList<string>? Tags = null,
    string? MinLevel = null
);

public interface IAdbGateway
{
    string ExecutablePath { get; }
    Task<string?> GetVersionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default);
    Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> EnableTcpIpAsync(string target, int port, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AdbOperationResult(-1, string.Empty, "EnableTcpIpAsync not implemented."));
    Task<IReadOnlyList<string>> GetDeviceIpAddressesAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
    Task<string?> GetPropAsync(string target, string propertyName, CancellationToken cancellationToken = default);
    Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> UninstallPackageAsync(string target, string packageName, bool keepData, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AdbOperationResult(-1, string.Empty, "UninstallPackageAsync not implemented."));
    Task<int?> GetProcessIdAsync(string target, string packageName, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(null);
    Task<AdbOperationResult> ClearLogcatAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AdbOperationResult(0, string.Empty, string.Empty));
    Task<AdbOperationResult> GetLogcatSnapshotAsync(string target, LogcatAdbFilter filter, int maxLines, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AdbOperationResult(-1, string.Empty, "GetLogcatSnapshotAsync not implemented."));
    Task<int> StreamLogcatAsync(string target, LogcatAdbFilter filter, Action<string> onLine, CancellationToken cancellationToken = default) =>
        Task.FromResult(-1);
    Task<IReadOnlyList<AdbForwardSnapshot>> ListForwardsAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdbForwardSnapshot>>([]);
    Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken cancellationToken = default);
    Task RemoveForwardAsync(string target, int localPort, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken cancellationToken = default);
    Task<AdbOperationResult> LaunchAppAsync(string target, string packageName, CancellationToken cancellationToken = default);
}
