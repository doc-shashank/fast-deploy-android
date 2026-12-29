using System.Text.Json.Serialization;

namespace FastDeploy.Cli.Models;

public static class CompanionConstants
{
    public const string PackageId = "com.quartztech.fastdeploy";
    public const string MainActivity = "com.quartztech.fastdeploy/.MainActivity";
    public const int DeviceBridgePort = 47832;
    public const string TokenHeaderName = "X-FastDeploy-Token";
    public const string ActionConfirmInstall = "CONFIRM_INSTALL";
}

public sealed record BridgeHealthResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("version")] string Version
);

public sealed record IncomingInstallRequestDto(
    [property: JsonPropertyName("requestId")] string RequestId,
    [property: JsonPropertyName("packageName")] string PackageName,
    [property: JsonPropertyName("appLabel")] string AppLabel,
    [property: JsonPropertyName("versionName")] string VersionName,
    [property: JsonPropertyName("versionCode")] long VersionCode,
    [property: JsonPropertyName("fileSizeBytes")] long FileSizeBytes,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("hostName")] string HostName,
    [property: JsonPropertyName("timeoutSeconds")] int TimeoutSeconds,
    [property: JsonPropertyName("requestedAtUtc")] string RequestedAtUtc
);

public sealed record RequestStatusResponseDto(
    [property: JsonPropertyName("requestId")] string RequestId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("message")] string? Message = null
);

public sealed record CompleteInstallRequestDto(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("adbOutput")] string AdbOutput,
    [property: JsonPropertyName("installedAtUtc")] string InstalledAtUtc
);
