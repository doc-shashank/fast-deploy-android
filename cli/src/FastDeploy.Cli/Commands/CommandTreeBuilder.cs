using System.CommandLine;
using FastDeploy.Application.Ports;
using FastDeploy.Cli.Abstractions;
using FastDeploy.Cli.Commands.Deployments;
using FastDeploy.Cli.Commands.Devices;
using FastDeploy.Cli.Commands.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands;

public static class CommandTreeBuilder
{
    public static RootCommand Build(IServiceProvider services)
    {
        var globalOptions = new GlobalCliOptions();
        var version = services.GetService<IHostEnvironmentInfo>()?.CliVersion ?? "0.0.4";
        var root = new RootCommand(
            $"FastDeploy CLI (v{version}) — Agent-friendly wireless Android APK deployment with on-device approval.");

        root.Options.Add(globalOptions.Json);
        root.Options.Add(globalOptions.Silent);
        root.Options.Add(globalOptions.AdbPath);

        root.Subcommands.Add(new DeviceCliCommand(globalOptions, services));
        root.Subcommands.Add(new DeployCliCommand(globalOptions, services));
        root.Subcommands.Add(new UninstallCliCommand(globalOptions, services));
        root.Subcommands.Add(new LogcatCliCommand(globalOptions, services));
        root.Subcommands.Add(new DoctorCliCommand(globalOptions, services));

        // Help-by-default when invoked with no subcommand
        root.SetAction(async (_, cancellationToken) =>
        {
            var console = services.GetRequiredService<ICliConsole>();
            var cfg = new InvocationConfiguration { Output = console.Out, Error = console.Error };
            return await root.Parse(["-h"]).InvokeAsync(cfg, cancellationToken);
        });

        return root;
    }
}
