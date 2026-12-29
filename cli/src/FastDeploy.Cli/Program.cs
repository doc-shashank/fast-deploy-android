using System.CommandLine;
using FastDeploy.Application;
using FastDeploy.Cli.Abstractions;
using FastDeploy.Cli.Commands;
using FastDeploy.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastDeploy.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var adbPath = ExtractOptionValue(args, "--adb-path");

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = "CLI",
            Args = []
        });

        // Keep stdout clean for agent/shell piping; diagnostics disabled by default
        builder.Logging.ClearProviders();

        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(new InfrastructureOptions(AdbPath: adbPath));
        builder.Services.AddCli();

        using var host = builder.Build();
        var console = host.Services.GetRequiredService<ICliConsole>();
        var root = CommandTreeBuilder.Build(host.Services);

        var config = new InvocationConfiguration
        {
            Output = console.Out,
            Error = console.Error
        };

        return await root.Parse(args).InvokeAsync(config);
    }

    private static string? ExtractOptionValue(string[] args, string optionName)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.Ordinal) && i + 1 < args.Length)
                return args[i + 1];

            if (args[i].StartsWith(optionName + "=", StringComparison.Ordinal))
                return args[i][(optionName.Length + 1)..];
        }
        return null;
    }
}
