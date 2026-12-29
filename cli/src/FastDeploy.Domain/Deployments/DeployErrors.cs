namespace FastDeploy.Domain.Deployments;

public static class CompanionConstants
{
    public const string PackageId = "com.quartztech.fastdeploy";
    public const string MainActivity = "com.quartztech.fastdeploy/.MainActivity";
    public const int DeviceBridgePort = 47832;
    public const string TokenHeaderName = "X-FastDeploy-Token";
    public const string ActionConfirmInstall = "CONFIRM_INSTALL";
    public const string ActionConfirmUninstall = "CONFIRM_UNINSTALL";
    public const string ActionConfirmLogcat = "CONFIRM_LOGCAT";
}

public static class DeployErrors
{
    public static Error InvalidTimeout(int timeoutSeconds) =>
        new("Deploy.InvalidTimeout", $"Timeout {timeoutSeconds}s must be between 5 and 600 seconds.", ErrorType.Validation);

    public static Error ApkNotFound(string apkPath) =>
        new("Apk.NotFound", $"APK file not found: {apkPath}", ErrorType.Validation);

    public static Error InvalidApk(string reason) =>
        new("Apk.InvalidManifest", reason, ErrorType.Validation);

    public static Error CompanionNotInstalled(string deviceId) =>
        new("Companion.NotInstalled", $"FastDeploy Companion App ({CompanionConstants.PackageId}) is not installed on '{deviceId}'. Run 'fastdeploy device register {deviceId} --force' to install it.", ErrorType.NotFound);

    public static Error RejectedByUser(string packageName, string deviceId) =>
        new("Deploy.RejectedByUser", $"Installation of {packageName} was denied on '{deviceId}'.", ErrorType.Forbidden);

    public static Error ApprovalTimeout(int timeoutSeconds, string deviceId) =>
        new("Deploy.ApprovalTimeout", $"Approval timed out after {timeoutSeconds}s on '{deviceId}'.", ErrorType.Conflict);

    public static Error AdbUnavailable(string executable) =>
        new("Adb.Unavailable", $"ADB executable '{executable}' was not found or failed to execute.", ErrorType.Failure);

    public static Error AdbCommandFailed(string operation, string output) =>
        new("Adb.CommandFailed", $"ADB {operation} failed: {output}", ErrorType.Failure);

    public static Error BridgeError(string details) =>
        new("Bridge.Error", details, ErrorType.Failure);

    public static Error InvalidPackageName(string packageName) =>
        new("Uninstall.InvalidPackageName", $"Invalid Android package name '{packageName}'.", ErrorType.Validation);

    public static Error SelfUninstallForbidden() =>
        new("Uninstall.SelfForbidden", $"Uninstalling FastDeploy Companion App ({CompanionConstants.PackageId}) via FastDeploy is not allowed.", ErrorType.Validation);

    public static Error PackageNotInstalled(string packageName, string deviceId) =>
        new("Uninstall.PackageNotInstalled", $"Package '{packageName}' is not installed on '{deviceId}'.", ErrorType.NotFound);

    public static Error UninstallRejectedByUser(string packageName, string deviceId) =>
        new("Uninstall.RejectedByUser", $"Uninstallation of {packageName} was denied on '{deviceId}'.", ErrorType.Forbidden);

    public static Error InvalidLogLevel(string level) =>
        new("Logcat.InvalidLevel", $"Invalid logcat level '{level}'. Expected one of: V, D, I, W, E, F, S.", ErrorType.Validation);

    public static Error InvalidLineCount(int lines) =>
        new("Logcat.InvalidLines", $"Line count {lines} must be between 1 and 50000.", ErrorType.Validation);

    public static Error LogcatRejectedByUser(string deviceId) =>
        new("Logcat.RejectedByUser", $"Logcat access was denied on '{deviceId}'.", ErrorType.Forbidden);
}
