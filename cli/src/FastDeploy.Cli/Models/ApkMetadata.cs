namespace FastDeploy.Cli.Models;

public sealed record ApkMetadata(
    string FilePath,
    string PackageName,
    string AppLabel,
    string VersionName,
    long VersionCode,
    long FileSizeBytes,
    string Sha256
);
