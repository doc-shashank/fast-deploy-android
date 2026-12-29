using FastDeploy.Application.Ports;
using FastDeploy.Infrastructure.Adb;
using FastDeploy.Infrastructure.Apk;
using FastDeploy.Infrastructure.Bridge;
using FastDeploy.Infrastructure.Environment;
using FastDeploy.Infrastructure.Persistence;
using FastDeploy.Infrastructure.Qr;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Infrastructure;

public sealed record InfrastructureOptions(
    string? AdbPath = null,
    string? DeviceRegistryPath = null
);

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        InfrastructureOptions? options = null)
    {
        var opts = options ?? new InfrastructureOptions();
        services.AddSingleton<IDeviceRepository>(_ => new JsonDeviceRepository(opts.DeviceRegistryPath));
        services.AddSingleton<IAdbGateway>(_ => new AdbGateway(opts.AdbPath));
        services.AddSingleton<IApkInspector, ApkInspector>();
        services.AddSingleton<ICompanionBridge, CompanionBridge>();
        services.AddSingleton<ICompanionApkLocator, CompanionApkLocator>();
        services.AddSingleton<IHostEnvironmentInfo, SystemHostEnvironmentInfo>();
        services.AddSingleton<IQrPairingServer, LocalQrPairingServer>();
        return services;
    }
}
