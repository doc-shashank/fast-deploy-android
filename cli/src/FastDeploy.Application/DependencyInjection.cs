using FastDeploy.Application.UseCases.Deployments;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Application.UseCases.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FastDeploy.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<RegisterDeviceHandler>();
        services.AddScoped<ListDevicesHandler>();
        services.AddScoped<RemoveDeviceHandler>();
        services.AddScoped<DeployAppHandler>();
        services.AddScoped<UninstallAppHandler>();
        services.AddScoped<GetDoctorReportHandler>();
        services.AddScoped<GetLogcatHandler>();
        return services;
    }
}
