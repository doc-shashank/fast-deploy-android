namespace FastDeploy.Cli;

/// <summary>
/// Standard POSIX exit codes mapped strictly from Domain.ErrorType.
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int GeneralError = 1;
    public const int ValidationError = 2;
    public const int NotFound = 3;
    public const int Conflict = 4;
    public const int Unauthorized = 5;
}
