using System.CommandLine;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Devices;

public sealed class RemoveDeviceCliCommand : Command
{
    public Argument<string> DeviceIdArgument { get; }

    public RemoveDeviceCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("remove", "Remove a registered device by Device ID.")
    {
        DeviceIdArgument = new Argument<string>("device-id")
        {
            Description = "Registered Device ID to remove."
        };
        Arguments.Add(DeviceIdArgument);

        SetAction(async (parseResult, cancellationToken) =>
        {
            await using var scope = services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<Handler>();
            return await handler.InvokeAsync(
                new RemoveDeviceCommand(parseResult.GetValue(DeviceIdArgument) ?? string.Empty),
                json: parseResult.GetValue(globalOptions.Json),
                silent: parseResult.GetValue(globalOptions.Silent),
                cancellationToken);
        });
    }

    public sealed class Handler(
        RemoveDeviceHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(
            RemoveDeviceCommand command,
            bool json,
            bool silent,
            CancellationToken cancellationToken)
        {
            var result = await useCaseHandler.HandleAsync(command, cancellationToken);
            if (!result.IsSuccess)
                return renderer.WriteFailure(result, json, silent);

            renderer.WriteSuccess(
                new { status = "removed", exitCode = ExitCodes.Success, deviceId = result.Value.DeviceId },
                $"Removed device '{result.Value.DeviceId}'.",
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
