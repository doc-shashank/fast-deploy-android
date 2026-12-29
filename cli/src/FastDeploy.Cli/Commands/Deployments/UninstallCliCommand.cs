using System.CommandLine;
using FastDeploy.Application.UseCases.Deployments;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Deployments;

public sealed class UninstallCliCommand : Command
{
    public Option<string> DeviceOption { get; }
    public Option<string> PackageOption { get; }
    public Option<bool> KeepDataOption { get; }
    public Option<int> TimeoutOption { get; }

    public UninstallCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("uninstall", "Uninstall an Android package from a registered device (approval configurable in Companion App settings).")
    {
        DeviceOption = new Option<string>("--device", "-d")
        {
            Description = "Registered Device ID to uninstall from.",
            Required = true
        };
        PackageOption = new Option<string>("--package", "-p")
        {
            Description = "Android package name (applicationId) to uninstall.",
            Required = true
        };
        KeepDataOption = new Option<bool>("--keep-data", "-k")
        {
            Description = "Keep application data and cache directories (passes -k to adb uninstall)."
        };
        TimeoutOption = new Option<int>("--timeout")
        {
            Description = "Seconds to wait for human confirmation on the Android device (5-600).",
            DefaultValueFactory = _ => 60
        };

        Options.Add(DeviceOption);
        Options.Add(PackageOption);
        Options.Add(KeepDataOption);
        Options.Add(TimeoutOption);

        SetAction(async (parseResult, cancellationToken) =>
        {
            await using var scope = services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<Handler>();
            return await handler.InvokeAsync(
                new UninstallAppCommand(
                    DeviceId: parseResult.GetValue(DeviceOption) ?? string.Empty,
                    PackageName: parseResult.GetValue(PackageOption) ?? string.Empty,
                    KeepData: parseResult.GetValue(KeepDataOption),
                    TimeoutSeconds: parseResult.GetValue(TimeoutOption)),
                json: parseResult.GetValue(globalOptions.Json),
                silent: parseResult.GetValue(globalOptions.Silent),
                cancellationToken);
        });
    }

    public sealed class Handler(
        UninstallAppHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(
            UninstallAppCommand command,
            bool json,
            bool silent,
            CancellationToken cancellationToken)
        {
            var result = await useCaseHandler.HandleAsync(command, cancellationToken);
            if (!result.IsSuccess)
                return renderer.WriteFailure(result, json, silent);

            var data = result.Value;
            var keepSuffix = data.KeepData ? " (data kept)" : string.Empty;
            var plainText = $"Uninstalled {data.PackageName}{keepSuffix} from '{data.DeviceId}'.";

            renderer.WriteSuccess(
                new
                {
                    status = "uninstalled",
                    exitCode = ExitCodes.Success,
                    deviceId = data.DeviceId,
                    resolvedTarget = data.ResolvedTarget,
                    packageName = data.PackageName,
                    keepData = data.KeepData,
                    autoApproved = data.AutoApproved,
                    adbOutput = data.AdbOutput
                },
                plainText,
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
