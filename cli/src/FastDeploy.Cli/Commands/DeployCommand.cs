using System.CommandLine;
using FastDeploy.Cli.Services;

namespace FastDeploy.Cli.Commands;

public static class DeployCommand
{
    public static Command Build(Option<bool> jsonOption, Option<string?> adbPathOption)
    {
        var command = new Command("deploy", "Deploy an Android APK wirelessly to a registered device with phone confirmation.");

        var deviceOption = new Option<string>("--device", "-d")
        {
            Description = "Registered Device ID to deploy to.",
            Required = true
        };
        var appOption = new Option<string>("--app", "-a")
        {
            Description = "Path to the .apk file to deploy.",
            Required = true
        };
        var timeoutOption = new Option<int>("--timeout")
        {
            Description = "Seconds to wait for human confirmation on the Android device (5-600).",
            DefaultValueFactory = _ => 60
        };
        var allowDowngradeOption = new Option<bool>("--allow-downgrade")
        {
            Description = "Pass -d to adb install to allow version downgrade."
        };
        var grantPermissionsOption = new Option<bool>("--grant-permissions")
        {
            Description = "Pass -g to adb install to grant all runtime permissions."
        };
        var launchOption = new Option<bool>("--launch")
        {
            Description = "Launch the application after installation succeeds."
        };

        command.Options.Add(deviceOption);
        command.Options.Add(appOption);
        command.Options.Add(timeoutOption);
        command.Options.Add(allowDowngradeOption);
        command.Options.Add(grantPermissionsOption);
        command.Options.Add(launchOption);

        command.SetAction(async (parseResult, ct) =>
        {
            var json = parseResult.GetValue(jsonOption);
            var adbPath = parseResult.GetValue(adbPathOption);
            var deviceId = parseResult.GetValue(deviceOption)!;
            var appPath = parseResult.GetValue(appOption)!;
            var timeout = parseResult.GetValue(timeoutOption);
            var allowDowngrade = parseResult.GetValue(allowDowngradeOption);
            var grantPermissions = parseResult.GetValue(grantPermissionsOption);
            var launch = parseResult.GetValue(launchOption);

            var output = new OutputWriter(json);
            var registry = new JsonDeviceRegistry();
            var adb = new AdbRunner(adbPath);
            var inspector = new ApkInspector();
            var bridge = new CompanionBridge(adb);
            var orchestrator = new DeployOrchestrator(registry, adb, inspector, bridge);

            output.WriteInfo($"Starting deployment of '{Path.GetFileName(appPath)}' to '{deviceId}'...");

            var result = await orchestrator.DeployAsync(
                new DeployOptions(
                    DeviceId: deviceId,
                    ApkPath: appPath,
                    TimeoutSeconds: timeout,
                    AllowDowngrade: allowDowngrade,
                    GrantPermissions: grantPermissions,
                    LaunchAfterInstall: launch),
                ct);

            output.WriteResult(
                new
                {
                    status = result.Status,
                    exitCode = result.ExitCode,
                    message = result.Message,
                    deviceId = result.DeviceId,
                    resolvedTarget = result.ResolvedTarget,
                    apk = result.Apk,
                    adbOutput = result.AdbOutput
                },
                result.Message,
                isError: result.ExitCode != ExitCodes.Success);

            return result.ExitCode;
        });

        return command;
    }
}
