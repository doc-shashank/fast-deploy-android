using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastDeploy.Application.UseCases.Diagnostics;
using FastDeploy.Cli.Rendering;
using FastDeploy.Domain.Deployments;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Diagnostics;

public sealed class DoctorCliCommand : Command
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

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
            var adbStatus = r.AdbAvailable ? $"{r.AdbExecutable} ({r.AdbVersion})" : $"{r.AdbExecutable} (not found)";
            var sb = new StringBuilder();
            sb.AppendLine($"FastDeploy CLI:      {r.CliVersion}");
            sb.AppendLine($".NET Runtime:        {r.DotnetRuntime}");
            sb.AppendLine($"ADB Executable:      {adbStatus}");
            sb.AppendLine($"Companion Package:   {r.CompanionPackageId}");
            sb.AppendLine($"Bundled Companion:   {r.BundledCompanionApk ?? "not found"}");
            sb.AppendLine($"Registry Path:       {r.RegistryPath} ({r.RegisteredDeviceCount} registered)");
            sb.AppendLine($"Connected ADB:       {r.ConnectedAdbDevices.Count}");
            sb.AppendLine($"mDNS ADB Services:   {r.MdnsServices.Count}");

            if (r.AdbAvailable)
            {
                renderer.WriteSuccess(
                    new { status = "healthy", exitCode = ExitCodes.Success, report = r },
                    sb.ToString().TrimEnd(),
                    json,
                    silent);

                return ExitCodes.Success;
            }

            var err = DeployErrors.AdbUnavailable(r.AdbExecutable);
            if (json)
            {
                var payload = new
                {
                    status = "unhealthy",
                    exitCode = ExitCodes.GeneralError,
                    report = r,
                    error = new
                    {
                        code = err.Code,
                        description = err.Description,
                        type = err.Type.ToString()
                    }
                };
                renderer.Console.Error.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            }
            else if (!silent)
            {
                renderer.Console.Out.WriteLine(sb.ToString().TrimEnd());
                renderer.Console.Error.WriteLine($"Error [{err.Code}]: {err.Description}");
            }

            return ExitCodes.GeneralError;
        }
    }
}
