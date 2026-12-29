using System.CommandLine;
using FastDeploy.Cli.Models;
using FastDeploy.Cli.Services;

namespace FastDeploy.Cli.Commands;

public static class RegisterCommand
{
    public static Command Build(Option<bool> jsonOption, Option<string?> adbPathOption)
    {
        var command = new Command("register", "Register a new Android device for wireless deployment.");

        var deviceIdArg = new Argument<string>("device-id")
        {
            Description = "Friendly Device ID alias (e.g. pixel7, qa-tablet)."
        };
        var hostOption = new Option<string?>("--host")
        {
            Description = "Wireless ADB connect endpoint (<ip>:<port>)."
        };
        var pairOption = new Option<string?>("--pair")
        {
            Description = "Android 11+ Wireless Debugging pairing endpoint (<ip>:<pair-port>)."
        };
        var codeOption = new Option<string?>("--code")
        {
            Description = "6-digit Android 11+ Wireless Debugging pairing code (required with --pair)."
        };
        var noCompanionOption = new Option<bool>("--no-companion")
        {
            Description = "Skip automatic installation of the FastDeploy Companion App."
        };
        var companionApkOption = new Option<string?>("--companion-apk")
        {
            Description = "Explicit path to the FastDeploy Companion APK."
        };
        var forceOption = new Option<bool>("--force")
        {
            Description = "Overwrite an existing device registration with the same Device ID."
        };

        command.Arguments.Add(deviceIdArg);
        command.Options.Add(hostOption);
        command.Options.Add(pairOption);
        command.Options.Add(codeOption);
        command.Options.Add(noCompanionOption);
        command.Options.Add(companionApkOption);
        command.Options.Add(forceOption);

        command.SetAction(async (parseResult, ct) =>
        {
            var json = parseResult.GetValue(jsonOption);
            var adbPath = parseResult.GetValue(adbPathOption);
            var deviceId = parseResult.GetValue(deviceIdArg)!;
            var host = parseResult.GetValue(hostOption);
            var pair = parseResult.GetValue(pairOption);
            var code = parseResult.GetValue(codeOption);
            var noCompanion = parseResult.GetValue(noCompanionOption);
            var companionApk = parseResult.GetValue(companionApkOption);
            var force = parseResult.GetValue(forceOption);

            var output = new OutputWriter(json);
            var registry = new JsonDeviceRegistry();
            var adb = new AdbRunner(adbPath);

            if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Any(char.IsWhiteSpace))
            {
                output.WriteResult(
                    new { status = "invalid_input", exitCode = ExitCodes.InvalidInput, message = "Device ID must be a non-empty single token without whitespace." },
                    "Error: Device ID must be a non-empty single token without whitespace.",
                    isError: true);
                return ExitCodes.InvalidInput;
            }

            if (!string.IsNullOrWhiteSpace(pair) && string.IsNullOrWhiteSpace(code))
            {
                output.WriteResult(
                    new { status = "invalid_input", exitCode = ExitCodes.InvalidInput, message = "--code is required when using --pair." },
                    "Error: --code is required when using --pair.",
                    isError: true);
                return ExitCodes.InvalidInput;
            }

            var existing = await registry.GetAsync(deviceId, ct);
            if (existing is not null && !force)
            {
                output.WriteResult(
                    new { status = "already_registered", exitCode = ExitCodes.InvalidInput, deviceId, message = $"Device '{deviceId}' is already registered. Use --force to update it." },
                    $"Error: Device '{deviceId}' is already registered. Use --force to overwrite.",
                    isError: true);
                return ExitCodes.InvalidInput;
            }

            if (await adb.GetVersionAsync(ct) is null)
            {
                output.WriteResult(
                    new { status = "adb_not_found", exitCode = ExitCodes.AdbError, message = $"ADB executable '{adb.AdbExecutable}' not found." },
                    $"Error: ADB executable '{adb.AdbExecutable}' not found on PATH.",
                    isError: true);
                return ExitCodes.AdbError;
            }

            if (!string.IsNullOrWhiteSpace(pair))
            {
                output.WriteInfo($"Pairing with {pair}...");
                var pairResult = await adb.PairAsync(pair, code!, ct);
                if (!pairResult.IsSuccess || pairResult.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase))
                {
                    output.WriteResult(
                        new { status = "pair_failed", exitCode = ExitCodes.AdbError, endpoint = pair, adbOutput = pairResult.CombinedOutput },
                        $"Error: Pairing failed: {pairResult.CombinedOutput}",
                        isError: true);
                    return ExitCodes.AdbError;
                }
            }

            string? target = null;
            string? mdnsServiceName = null;
            string? resolvedEndpoint = host;

            if (!string.IsNullOrWhiteSpace(host))
            {
                output.WriteInfo($"Connecting to {host}...");
                var connectResult = await adb.ConnectAsync(host, ct);
                if (!connectResult.IsSuccess ||
                    connectResult.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                    connectResult.CombinedOutput.Contains("cannot connect", StringComparison.OrdinalIgnoreCase))
                {
                    output.WriteResult(
                        new { status = "connect_failed", exitCode = ExitCodes.DeviceUnavailable, endpoint = host, adbOutput = connectResult.CombinedOutput },
                        $"Error: Could not connect to {host}: {connectResult.CombinedOutput}",
                        isError: true);
                    return ExitCodes.DeviceUnavailable;
                }
                target = host;
            }
            else
            {
                // Auto-discover via mDNS TLS connect service (especially right after pairing)
                var mdnsServices = await adb.ListMdnsServicesAsync(ct);
                var pairIp = pair?.Split(':')[0];
                var tlsService = mdnsServices.FirstOrDefault(s =>
                    s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                    (pairIp is null || s.Endpoint.StartsWith(pairIp + ":", StringComparison.OrdinalIgnoreCase)));

                if (tlsService is not null)
                {
                    mdnsServiceName = tlsService.ServiceName;
                    resolvedEndpoint = tlsService.Endpoint;
                    output.WriteInfo($"Discovered Wireless ADB service {tlsService.ServiceName} at {tlsService.Endpoint}...");
                    var connectResult = await adb.ConnectAsync(tlsService.Endpoint, ct);
                    if (connectResult.IsSuccess && !connectResult.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase))
                    {
                        target = tlsService.Endpoint;
                    }
                }

                // Fallback: single currently-connected ADB device
                if (target is null)
                {
                    var online = (await adb.ListDevicesAsync(ct))
                        .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (online.Count == 1)
                    {
                        target = online[0].TransportId;
                        resolvedEndpoint ??= target.Contains(':') ? target : null;
                    }
                    else
                    {
                        output.WriteResult(
                            new
                            {
                                status = "device_unavailable",
                                exitCode = ExitCodes.DeviceUnavailable,
                                message = "No unique device found. Pass --host <ip:port> or ensure Wireless Debugging is active on the same network."
                            },
                            "Error: Could not determine target device. Specify --host <ip:port> or enable Wireless Debugging.",
                            isError: true);
                        return ExitCodes.DeviceUnavailable;
                    }
                }
            }

            var serial = await adb.GetPropAsync(target, "ro.serialno", ct);
            var model = await adb.GetPropAsync(target, "ro.product.model", ct);

            // Capture mDNS service name if available for future auto-discovery
            if (mdnsServiceName is null)
            {
                var mdnsServices = await adb.ListMdnsServicesAsync(ct);
                var matched = mdnsServices.FirstOrDefault(s =>
                    s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                    ((resolvedEndpoint is not null && string.Equals(s.Endpoint, resolvedEndpoint, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrWhiteSpace(serial) && s.ServiceName.Contains(serial, StringComparison.OrdinalIgnoreCase))));
                mdnsServiceName = matched?.ServiceName;
            }

            string companionStatus = "skipped";
            if (!noCompanion)
            {
                var resolvedCompanionApk = ResolveCompanionApkPath(companionApk);
                if (resolvedCompanionApk is not null)
                {
                    output.WriteInfo($"Installing FastDeploy Companion App ({CompanionConstants.PackageId})...");
                    var installRes = await adb.InstallApkAsync(target, resolvedCompanionApk, allowDowngrade: false, grantPermissions: true, ct);
                    if (!installRes.IsSuccess)
                    {
                        output.WriteResult(
                            new
                            {
                                status = "companion_install_failed",
                                exitCode = ExitCodes.AdbError,
                                deviceId,
                                adbOutput = installRes.CombinedOutput
                            },
                            $"Error: Failed to install Companion App: {installRes.CombinedOutput}",
                            isError: true);
                        return ExitCodes.AdbError;
                    }
                    companionStatus = "installed";
                }
                else
                {
                    var alreadyInstalled = await adb.IsPackageInstalledAsync(target, CompanionConstants.PackageId, ct);
                    companionStatus = alreadyInstalled ? "already_installed" : "apk_not_found";
                }
            }

            var now = DateTimeOffset.UtcNow;
            var record = new DeviceRecord(
                DeviceId: deviceId,
                Serial: serial,
                MdnsServiceName: mdnsServiceName,
                LastEndpoint: resolvedEndpoint,
                Model: model,
                RegisteredAtUtc: existing?.RegisteredAtUtc ?? now,
                LastSeenAtUtc: now
            );
            await registry.UpsertAsync(record, ct);

            output.WriteResult(
                new
                {
                    status = "registered",
                    exitCode = ExitCodes.Success,
                    device = record,
                    companionStatus
                },
                $"Registered device '{deviceId}' (model={model ?? "unknown"}, target={resolvedEndpoint ?? target}, companion={companionStatus}).");

            return ExitCodes.Success;
        });

        return command;
    }

    public static string? ResolveCompanionApkPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
        }

        var bundled = Path.Combine(AppContext.BaseDirectory, "companion", "fastdeploy-companion.apk");
        if (File.Exists(bundled))
        {
            return bundled;
        }

        return null;
    }
}
