using FastDeploy.Cli.Abstractions;
using FastDeploy.Cli.Commands.Deployments;
using FastDeploy.Cli.Commands.Devices;
using FastDeploy.Cli.Commands.Diagnostics;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FastDeploy.Cli;

public static class DependencyInjection
{
    public static IServiceCollection AddCli(this IServiceCollection services)
    {
        services.TryAddSingleton<ICliConsole, SystemCliConsole>();
        services.AddScoped<CliOutputRenderer>();
        services.AddScoped<RegisterDeviceCliCommand.Handler>();
        services.AddScoped<ListDevicesCliCommand.Handler>();
        services.AddScoped<RemoveDeviceCliCommand.Handler>();
        services.AddScoped<DeployCliCommand.Handler>();
        services.AddScoped<UninstallCliCommand.Handler>();
        services.AddScoped<DoctorCliCommand.Handler>();
        services.AddScoped<LogcatCliCommand.Handler>();
        return services;
    }
}
