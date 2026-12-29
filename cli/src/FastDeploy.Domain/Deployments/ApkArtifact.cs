namespace FastDeploy.Domain.Deployments;

public sealed class ApkArtifact
{
    private ApkArtifact(
        string filePath,
        string packageName,
        string appLabel,
        string versionName,
        long versionCode,
        long fileSizeBytes,
        string sha256)
    {
        FilePath = filePath;
        PackageName = packageName;
        AppLabel = appLabel;
        VersionName = versionName;
        VersionCode = versionCode;
        FileSizeBytes = fileSizeBytes;
        Sha256 = sha256;
    }

    public string FilePath { get; private set; }
    public string PackageName { get; private set; }
    public string AppLabel { get; private set; }
    public string VersionName { get; private set; }
    public long VersionCode { get; private set; }
    public long FileSizeBytes { get; private set; }
    public string Sha256 { get; private set; }

    public static Result<ApkArtifact> Create(
        string filePath,
        string packageName,
        string? appLabel,
        string? versionName,
        long versionCode,
        long fileSizeBytes,
        string sha256)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return DeployErrors.InvalidApk("APK file path cannot be empty.");

        if (string.IsNullOrWhiteSpace(packageName))
            return DeployErrors.InvalidApk("APK package name could not be parsed from AndroidManifest.xml.");

        if (fileSizeBytes <= 0)
            return DeployErrors.InvalidApk("APK file cannot be empty.");

        if (string.IsNullOrWhiteSpace(sha256) || sha256.Length != 64)
            return DeployErrors.InvalidApk("APK SHA-256 hash must be 64 hexadecimal characters.");

        var resolvedLabel = string.IsNullOrWhiteSpace(appLabel) ? packageName : appLabel.Trim();
        var resolvedVersion = string.IsNullOrWhiteSpace(versionName) ? "unknown" : versionName.Trim();

        return new ApkArtifact(
            filePath.Trim(),
            packageName.Trim(),
            resolvedLabel,
            resolvedVersion,
            versionCode,
            fileSizeBytes,
            sha256.ToLowerInvariant());
    }
}
