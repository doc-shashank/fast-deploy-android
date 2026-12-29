using System.CommandLine;
using System.Text.Json;
using FastDeploy.Application;
using FastDeploy.Cli.Abstractions;
using FastDeploy.Cli.Commands;
using FastDeploy.Domain;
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

        using var shutdownCts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            if (!shutdownCts.IsCancellationRequested)
            {
                e.Cancel = true;
                shutdownCts.Cancel();
            }
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            return await root.Parse(args).InvokeAsync(config, shutdownCts.Token);
        }
        catch (OperationCanceledException) when (shutdownCts.IsCancellationRequested)
        {
            var json = args.Any(a => string.Equals(a, "--json", StringComparison.Ordinal));
            var silent = args.Any(a => string.Equals(a, "--silent", StringComparison.Ordinal));
            if (json)
            {
                var payload = new
                {
                    status = "error",
                    exitCode = ExitCodes.GeneralError,
                    error = new
                    {
                        code = "Cli.Cancelled",
                        description = "Operation cancelled by user.",
                        type = ErrorType.Failure.ToString()
                    }
                };
                console.Error.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                }));
            }
            else if (!silent)
            {
                console.Error.WriteLine("Error [Cli.Cancelled]: Operation cancelled by user.");
            }

            return ExitCodes.GeneralError;
        }
        catch (Exception ex)
        {
            var json = args.Any(a => string.Equals(a, "--json", StringComparison.Ordinal));
            var silent = args.Any(a => string.Equals(a, "--silent", StringComparison.Ordinal));
            if (json)
            {
                var payload = new
                {
                    status = "error",
                    exitCode = ExitCodes.GeneralError,
                    error = new
                    {
                        code = "Cli.UnhandledException",
                        description = ex.Message,
                        type = ErrorType.Failure.ToString()
                    }
                };
                console.Error.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                }));
            }
            else if (!silent)
            {
                console.Error.WriteLine($"Error [Cli.UnhandledException]: {ex.Message}");
            }

            return ExitCodes.GeneralError;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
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
