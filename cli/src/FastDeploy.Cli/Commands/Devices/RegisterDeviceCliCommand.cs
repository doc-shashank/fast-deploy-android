using System.CommandLine;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Devices;

public sealed class RegisterDeviceCliCommand : Command
{
    public Argument<string> DeviceIdArgument { get; }
    public Option<string?> HostOption { get; }
    public Option<string?> PairOption { get; }
    public Option<string?> CodeOption { get; }
    public Option<bool> NoCompanionOption { get; }
    public Option<string?> CompanionApkOption { get; }
    public Option<bool> ForceOption { get; }

    public RegisterDeviceCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("register", "Register a new Android device for wireless deployment.")
    {
        DeviceIdArgument = new Argument<string>("device-id")
        {
            Description = "Friendly Device ID alias (e.g. pixel7, qa-tablet)."
        };
        HostOption = new Option<string?>("--host")
        {
            Description = "Wireless ADB connect endpoint (<ip>:<port>)."
        };
        PairOption = new Option<string?>("--pair")
        {
            Description = "Android 11+ Wireless Debugging pairing endpoint (<ip>:<pair-port>)."
        };
        CodeOption = new Option<string?>("--code")
        {
            Description = "6-digit Android 11+ Wireless Debugging pairing code (required with --pair)."
        };
        NoCompanionOption = new Option<bool>("--no-companion")
        {
            Description = "Skip automatic installation of the FastDeploy Companion App."
        };
        CompanionApkOption = new Option<string?>("--companion-apk")
        {
            Description = "Explicit path to the FastDeploy Companion APK."
        };
        ForceOption = new Option<bool>("--force")
        {
            Description = "Overwrite an existing device registration with the same Device ID."
        };

        Arguments.Add(DeviceIdArgument);
        Options.Add(HostOption);
        Options.Add(PairOption);
        Options.Add(CodeOption);
        Options.Add(NoCompanionOption);
        Options.Add(CompanionApkOption);
        Options.Add(ForceOption);

        SetAction(async (parseResult, cancellationToken) =>
        {
            await using var scope = services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<Handler>();
            return await handler.InvokeAsync(
                new RegisterDeviceCommand(
                    DeviceId: parseResult.GetValue(DeviceIdArgument) ?? string.Empty,
                    Host: parseResult.GetValue(HostOption),
                    PairEndpoint: parseResult.GetValue(PairOption),
                    PairingCode: parseResult.GetValue(CodeOption),
                    SkipCompanionInstall: parseResult.GetValue(NoCompanionOption),
                    ExplicitCompanionApkPath: parseResult.GetValue(CompanionApkOption),
                    ForceOverwrite: parseResult.GetValue(ForceOption)),
                json: parseResult.GetValue(globalOptions.Json),
                silent: parseResult.GetValue(globalOptions.Silent),
                cancellationToken);
        });
    }

    public sealed class Handler(
        RegisterDeviceHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(
            RegisterDeviceCommand command,
            bool json,
            bool silent,
            CancellationToken cancellationToken)
        {
            var result = await useCaseHandler.HandleAsync(command, cancellationToken);
            if (!result.IsSuccess)
                return renderer.WriteFailure(result, json, silent);

            var data = result.Value;
            renderer.WriteSuccess(
                new
                {
                    status = "registered",
                    exitCode = ExitCodes.Success,
                    device = data.Device,
                    companionStatus = data.CompanionStatus
                },
                $"Registered device '{data.Device.DeviceId}' (model={data.Device.Model ?? "unknown"}, target={data.Device.LastEndpoint ?? data.Device.Serial ?? "-"}, companion={data.CompanionStatus}).",
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
