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
    string? ErrorMessage = null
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
    Task ReportCompletionAsync(
        InstallCompletionNotification notification,
        CancellationToken cancellationToken = default);
}

public interface ICompanionBridge
{
    Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken cancellationToken = default);
}
