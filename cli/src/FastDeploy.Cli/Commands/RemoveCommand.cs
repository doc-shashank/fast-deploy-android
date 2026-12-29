using System.CommandLine;
using FastDeploy.Cli.Services;

namespace FastDeploy.Cli.Commands;

public static class RemoveCommand
{
    public static Command Build(Option<bool> jsonOption)
    {
        var command = new Command("remove", "Remove a registered device by Device ID.");

        var deviceIdArg = new Argument<string>("device-id")
        {
            Description = "Registered Device ID to remove."
        };
        command.Arguments.Add(deviceIdArg);

        command.SetAction(async (parseResult, ct) =>
        {
            var json = parseResult.GetValue(jsonOption);
            var deviceId = parseResult.GetValue(deviceIdArg)!;
            var output = new OutputWriter(json);
            var registry = new JsonDeviceRegistry();

            var removed = await registry.RemoveAsync(deviceId, ct);
            if (!removed)
            {
                output.WriteResult(
                    new { status = "not_found", exitCode = ExitCodes.DeviceUnavailable, deviceId, message = $"Device '{deviceId}' was not found." },
                    $"Error: Device '{deviceId}' was not found.",
                    isError: true);
                return ExitCodes.DeviceUnavailable;
            }

            output.WriteResult(
                new { status = "removed", exitCode = ExitCodes.Success, deviceId },
                $"Removed device '{deviceId}'.");
            return ExitCodes.Success;
        });

        return command;
    }
}
