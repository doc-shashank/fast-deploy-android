using System.CommandLine;
using System.Text;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Devices;

public sealed class ListDevicesCliCommand : Command
{
    public ListDevicesCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("list", "List registered devices and their live Wireless ADB reachability.")
    {
        SetAction(async (parseResult, cancellationToken) =>
        {
            await using var scope = services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<Handler>();
            return await handler.InvokeAsync(
                json: parseResult.GetValue(globalOptions.Json),
                silent: parseResult.GetValue(globalOptions.Silent),
                cancellationToken);
        });
    }

    public sealed class Handler(
        ListDevicesHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(bool json, bool silent, CancellationToken cancellationToken)
        {
            var result = await useCaseHandler.HandleAsync(new ListDevicesQuery(), cancellationToken);
            if (!result.IsSuccess)
                return renderer.WriteFailure(result, json, silent);

            var rows = result.Value.Devices;
            var sb = new StringBuilder();
            if (rows.Count == 0)
            {
                sb.Append("No devices registered. Use 'fastdeploy device register <device-id> ...' to add one.");
            }
            else
            {
                sb.AppendLine("DEVICE_ID\tSTATUS\tMODEL\tENDPOINT");
                foreach (var r in rows)
                {
                    sb.AppendLine($"{r.DeviceId}\t{r.Status}\t{r.Model ?? "-"}\t{r.Endpoint ?? "-"}");
                }
            }

            renderer.WriteSuccess(
                new { status = "ok", exitCode = ExitCodes.Success, count = rows.Count, devices = rows },
                sb.ToString().TrimEnd(),
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
