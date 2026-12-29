using FastDeploy.Application.Ports;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;

namespace FastDeploy.Application.UseCases.Diagnostics;

public sealed record GetDoctorReportQuery();

public sealed record DoctorReportResponse(
    string CliVersion,
    string DotnetRuntime,
    string AdbExecutable,
    bool AdbAvailable,
    string? AdbVersion,
    string CompanionPackageId,
    string? BundledCompanionApk,
    string RegistryPath,
    int RegisteredDeviceCount,
    IReadOnlyList<AdbDeviceSnapshot> ConnectedAdbDevices,
    IReadOnlyList<MdnsServiceSnapshot> MdnsServices
);

public sealed class GetDoctorReportHandler(
    IDeviceRepository repository,
    IAdbGateway adb,
    ICompanionApkLocator companionLocator,
    IHostEnvironmentInfo hostEnv)
{
    public async Task<Result<DoctorReportResponse>> HandleAsync(
        GetDoctorReportQuery query,
        CancellationToken cancellationToken = default)
    {
        var adbVersion = await adb.GetVersionAsync(cancellationToken);
        var adbAvailable = adbVersion is not null;
        var devices = await repository.ListAllAsync(cancellationToken);

        IReadOnlyList<AdbDeviceSnapshot> online = [];
        IReadOnlyList<MdnsServiceSnapshot> mdns = [];
        if (adbAvailable)
        {
            try { online = await adb.ListDevicesAsync(cancellationToken); } catch { online = []; }
            try { mdns = await adb.ListMdnsServicesAsync(cancellationToken); } catch { mdns = []; }
        }

        var report = new DoctorReportResponse(
            CliVersion: hostEnv.CliVersion,
            DotnetRuntime: hostEnv.RuntimeDescription,
            AdbExecutable: adb.ExecutablePath,
            AdbAvailable: adbAvailable,
            AdbVersion: adbVersion,
            CompanionPackageId: CompanionConstants.PackageId,
            BundledCompanionApk: companionLocator.ResolveApkPath(),
            RegistryPath: repository.StorageLocation,
            RegisteredDeviceCount: devices.Count,
            ConnectedAdbDevices: online,
            MdnsServices: mdns);

        return report;
    }
}
