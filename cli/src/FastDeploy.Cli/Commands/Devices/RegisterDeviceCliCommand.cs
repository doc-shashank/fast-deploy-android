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
    public Option<bool> QrOption { get; }
    public Option<int> TimeoutOption { get; }
    public Option<bool> TcpIpOption { get; }
    public Option<int> PortOption { get; }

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
        QrOption = new Option<bool>("--qr")
        {
            Description = "Pair and register an Android 11+ device via Wireless Debugging QR code (opens local QR page + terminal QR)."
        };
        TimeoutOption = new Option<int>("--timeout")
        {
            Description = "Seconds to wait for QR pairing scan when using --qr (15-600).",
            DefaultValueFactory = _ => 120
        };
        TcpIpOption = new Option<bool>("--tcpip")
        {
            Description = "Initialize ADB over TCP/IP from a USB-connected device (works over Wi-Fi and Android Mobile Hotspot)."
        };
        PortOption = new Option<int>("--port")
        {
            Description = "TCP/IP port to enable when using --tcpip (1024-65535).",
            DefaultValueFactory = _ => 5555
        };

        Arguments.Add(DeviceIdArgument);
        Options.Add(HostOption);
        Options.Add(PairOption);
        Options.Add(CodeOption);
        Options.Add(NoCompanionOption);
        Options.Add(CompanionApkOption);
        Options.Add(ForceOption);
        Options.Add(QrOption);
        Options.Add(TimeoutOption);
        Options.Add(TcpIpOption);
        Options.Add(PortOption);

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
                    ForceOverwrite: parseResult.GetValue(ForceOption),
                    UseQrPairing: parseResult.GetValue(QrOption),
                    QrTimeoutSeconds: parseResult.GetValue(TimeoutOption),
                    UseTcpIp: parseResult.GetValue(TcpIpOption),
                    TcpIpPort: parseResult.GetValue(PortOption)),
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
            var effectiveCommand = command.UseQrPairing && !json && !silent
                ? command with
                {
                    OnQrSessionStarted = (localUrl, terminalQr) =>
                    {
                        renderer.Console.Out.WriteLine();
                        renderer.Console.Out.WriteLine(terminalQr);
                        renderer.Console.Out.WriteLine();
                        renderer.Console.Out.WriteLine($"QR pairing page: {localUrl}");
                        renderer.Console.Out.WriteLine("Scan on Android: Settings -> Developer Options -> Wireless Debugging -> Pair device with QR code");
                        renderer.Console.Out.WriteLine($"Waiting up to {command.QrTimeoutSeconds}s for scan...");
                    }
                }
                : command;

            var result = await useCaseHandler.HandleAsync(effectiveCommand, cancellationToken);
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
