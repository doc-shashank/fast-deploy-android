using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;

namespace FastDeploy.Application.Ports;

public interface IApkInspector
{
    Task<Result<ApkArtifact>> InspectAsync(string apkPath, CancellationToken cancellationToken = default);
}

public interface ICompanionApkLocator
{
    string? ResolveApkPath(string? explicitPath = null);
}

public interface IHostEnvironmentInfo
{
    string MachineName { get; }
    string RuntimeDescription { get; }
    string CliVersion { get; }
}
