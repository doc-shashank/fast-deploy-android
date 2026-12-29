namespace FastDeploy.Cli;

/// <summary>
/// Semantic process exit codes designed for deterministic parsing by AI agents and scripts.
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int UnexpectedError = 1;
    public const int RejectedByUser = 2;
    public const int ApprovalTimeout = 3;
    public const int DeviceUnavailable = 4;
    public const int AdbError = 5;
    public const int InvalidInput = 6;
    public const int CompanionMissing = 7;
}
