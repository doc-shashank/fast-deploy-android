namespace FastDeploy.Application.Ports;

public enum ApprovalOutcome
{
    Approved,
    Denied,
    TimedOut,
    BridgeError
}

public sealed record InstallApprovalRequest(
    string RequestId,
    string PackageName,
    string AppLabel,
    string VersionName,
    long VersionCode,
    long FileSizeBytes,
    string Sha256,
    string HostName,
    int TimeoutSeconds,
    DateTimeOffset RequestedAtUtc
);

public sealed record InstallApprovalResult(
    ApprovalOutcome Outcome,
    string RequestId,
    string? ErrorMessage = null,
    bool AutoApproved = false
);

public sealed record UninstallApprovalRequest(
    string RequestId,
    string PackageName,
    bool KeepData,
    string HostName,
    int TimeoutSeconds,
    DateTimeOffset RequestedAtUtc
);

public sealed record LogcatApprovalRequest(
    string RequestId,
    string? PackageName,
    string FilterSummary,
    bool Follow,
    string HostName,
    int TimeoutSeconds,
    DateTimeOffset RequestedAtUtc
);

public sealed record InstallCompletionNotification(
    bool Success,
    string AdbOutput,
    DateTimeOffset InstalledAtUtc
);

public interface ICompanionBridgeSession : IAsyncDisposable
{
    string RequestId { get; }
    Task<InstallApprovalResult> RequestAndAwaitApprovalAsync(
        InstallApprovalRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
    Task<InstallApprovalResult> RequestAndAwaitUninstallApprovalAsync(
        UninstallApprovalRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new InstallApprovalResult(ApprovalOutcome.BridgeError, request.RequestId, "Uninstall approval not implemented."));
    Task<InstallApprovalResult> RequestAndAwaitLogcatApprovalAsync(
        LogcatApprovalRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new InstallApprovalResult(ApprovalOutcome.BridgeError, request.RequestId, "Logcat approval not implemented."));
    Task ReportCompletionAsync(
        InstallCompletionNotification notification,
        CancellationToken cancellationToken = default);
}

public interface ICompanionBridge
{
    Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken cancellationToken = default);
}
