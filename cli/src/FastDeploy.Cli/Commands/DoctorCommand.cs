using System.CommandLine;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using FastDeploy.Cli.Models;
using FastDeploy.Cli.Services;

namespace FastDeploy.Cli.Commands;

public static class DoctorCommand
{
    public static Command Build(Option<bool> jsonOption, Option<string?> adbPathOption)
    {
        var command = new Command("doctor", "Verify local environment, ADB availability, bundled Companion APK, and visible devices.");

        command.SetAction(async (parseResult, ct) =>
        {
            var json = parseResult.GetValue(jsonOption);
            var adbPath = parseResult.GetValue(adbPathOption);
            var output = new OutputWriter(json);
            var adb = new AdbRunner(adbPath);
            var registry = new JsonDeviceRegistry();

            var cliVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? "0.0.1";
            var adbVersion = await adb.GetVersionAsync(ct);
            var adbOk = adbVersion is not null;
            var companionApk = RegisterCommand.ResolveCompanionApkPath(null);
            var registeredDevices = await registry.ListAsync(ct);
            var onlineDevices = adbOk ? await adb.ListDevicesAsync(ct) : [];
            var mdnsServices = adbOk ? await adb.ListMdnsServicesAsync(ct) : [];

            var exitCode = adbOk ? ExitCodes.Success : ExitCodes.AdbError;

            var sb = new StringBuilder();
            sb.AppendLine($"FastDeploy CLI:      {cliVersion}");
            sb.AppendLine($".NET Runtime:        {RuntimeInformation.FrameworkDescription}");
            sb.AppendLine($"ADB Executable:      {adb.AdbExecutable} ({(adbOk ? adbVersion : "NOT FOUND")})");
            sb.AppendLine($"Companion Package:   {CompanionConstants.PackageId}");
            sb.AppendLine($"Bundled Companion:   {companionApk ?? "not found"}");
            sb.AppendLine($"Registry Path:       {registry.RegistryPath} ({registeredDevices.Count} registered)");
            sb.AppendLine($"Connected ADB:       {onlineDevices.Count}");
            sb.AppendLine($"mDNS ADB Services:   {mdnsServices.Count}");

            output.WriteResult(
                new
                {
                    status = adbOk ? "healthy" : "adb_missing",
                    exitCode,
                    cliVersion,
                    dotnetRuntime = RuntimeInformation.FrameworkDescription,
                    adb = new { executable = adb.AdbExecutable, available = adbOk, version = adbVersion },
                    companionPackageId = CompanionConstants.PackageId,
                    bundledCompanionApk = companionApk,
                    registryPath = registry.RegistryPath,
                    registeredDeviceCount = registeredDevices.Count,
                    connectedAdbDevices = onlineDevices,
                    mdnsServices
                },
                sb.ToString().TrimEnd(),
                isError: !adbOk);

            return exitCode;
        });

        return command;
    }
}
