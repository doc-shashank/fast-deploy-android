using System.CommandLine;
using FastDeploy.Application.UseCases.Deployments;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Deployments;

public sealed class DeployCliCommand : Command
{
    public Option<string> DeviceOption { get; }
    public Option<string> AppOption { get; }
    public Option<int> TimeoutOption { get; }
    public Option<bool> AllowDowngradeOption { get; }
    public Option<bool> GrantPermissionsOption { get; }
    public Option<bool> LaunchOption { get; }

    public DeployCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("deploy", "Deploy an Android APK wirelessly to a registered device with phone confirmation.")
    {
        DeviceOption = new Option<string>("--device", "-d")
        {
            Description = "Registered Device ID to deploy to.",
            Required = true
        };
        AppOption = new Option<string>("--app", "-a")
        {
            Description = "Path to the .apk file to deploy.",
            Required = true
        };
        TimeoutOption = new Option<int>("--timeout")
        {
            Description = "Seconds to wait for human confirmation on the Android device (5-600).",
            DefaultValueFactory = _ => 60
        };
        AllowDowngradeOption = new Option<bool>("--allow-downgrade")
        {
            Description = "Pass -d to adb install to allow version downgrade."
        };
        GrantPermissionsOption = new Option<bool>("--grant-permissions")
        {
            Description = "Pass -g to adb install to grant all runtime permissions."
        };
        LaunchOption = new Option<bool>("--launch")
        {
            Description = "Launch the application after installation succeeds."
        };

        Options.Add(DeviceOption);
        Options.Add(AppOption);
        Options.Add(TimeoutOption);
        Options.Add(AllowDowngradeOption);
        Options.Add(GrantPermissionsOption);
        Options.Add(LaunchOption);

        SetAction(async (parseResult, cancellationToken) =>
        {
            await using var scope = services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<Handler>();
            return await handler.InvokeAsync(
                new DeployAppCommand(
                    DeviceId: parseResult.GetValue(DeviceOption) ?? string.Empty,
                    ApkPath: parseResult.GetValue(AppOption) ?? string.Empty,
                    TimeoutSeconds: parseResult.GetValue(TimeoutOption),
                    AllowDowngrade: parseResult.GetValue(AllowDowngradeOption),
                    GrantPermissions: parseResult.GetValue(GrantPermissionsOption),
                    LaunchAfterInstall: parseResult.GetValue(LaunchOption)),
                json: parseResult.GetValue(globalOptions.Json),
                silent: parseResult.GetValue(globalOptions.Silent),
                cancellationToken);
        });
    }

    public sealed class Handler(
        DeployAppHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(
            DeployAppCommand command,
            bool json,
            bool silent,
            CancellationToken cancellationToken)
        {
            var result = await useCaseHandler.HandleAsync(command, cancellationToken);
            if (!result.IsSuccess)
                return renderer.WriteFailure(result, json, silent);

            var data = result.Value;
            var plainText = $"Installed {data.Apk.PackageName} ({data.Apk.VersionName}) on '{data.DeviceId}'.";
            if (data.LaunchSucceeded == false)
            {
                var detail = string.IsNullOrWhiteSpace(data.LaunchOutput) ? "unknown error" : data.LaunchOutput;
                plainText += $"{Environment.NewLine}Warning: Failed to launch app: {detail}";
            }

            renderer.WriteSuccess(
                new
                {
                    status = "installed",
                    exitCode = ExitCodes.Success,
                    deviceId = data.DeviceId,
                    resolvedTarget = data.ResolvedTarget,
                    apk = data.Apk,
                    adbOutput = data.AdbOutput,
                    launchSucceeded = data.LaunchSucceeded,
                    launchOutput = data.LaunchOutput
                },
                plainText,
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
