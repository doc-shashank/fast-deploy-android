using System.CommandLine;
using System.Text;
using FastDeploy.Application.UseCases.Diagnostics;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Diagnostics;

public sealed class DoctorCliCommand : Command
{
    public DoctorCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("doctor", "Verify local environment, ADB availability, bundled Companion APK, and visible devices.")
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
        GetDoctorReportHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(bool json, bool silent, CancellationToken cancellationToken)
        {
            var result = await useCaseHandler.HandleAsync(new GetDoctorReportQuery(), cancellationToken);
            if (!result.IsSuccess)
                return renderer.WriteFailure(result, json, silent);

            var r = result.Value;
            var sb = new StringBuilder();
            sb.AppendLine($"FastDeploy CLI:      {r.CliVersion}");
            sb.AppendLine($".NET Runtime:        {r.DotnetRuntime}");
            sb.AppendLine($"ADB Executable:      {r.AdbExecutable} ({r.AdbVersion})");
            sb.AppendLine($"Companion Package:   {r.CompanionPackageId}");
            sb.AppendLine($"Bundled Companion:   {r.BundledCompanionApk ?? "not found"}");
            sb.AppendLine($"Registry Path:       {r.RegistryPath} ({r.RegisteredDeviceCount} registered)");
            sb.AppendLine($"Connected ADB:       {r.ConnectedAdbDevices.Count}");
            sb.AppendLine($"mDNS ADB Services:   {r.MdnsServices.Count}");

            renderer.WriteSuccess(
                new { status = "healthy", exitCode = ExitCodes.Success, report = r },
                sb.ToString().TrimEnd(),
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
