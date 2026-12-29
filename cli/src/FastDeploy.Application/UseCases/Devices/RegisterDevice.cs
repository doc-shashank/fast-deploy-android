using System.Security.Cryptography;
using FastDeploy.Application.Ports;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Devices;

public sealed record RegisterDeviceCommand(
    string DeviceId,
    string? Host = null,
    string? PairEndpoint = null,
    string? PairingCode = null,
    bool SkipCompanionInstall = false,
    string? ExplicitCompanionApkPath = null,
    bool ForceOverwrite = false,
    bool UseQrPairing = false,
    int QrTimeoutSeconds = 120,
    Action<Uri, string>? OnQrSessionStarted = null,
    bool UseTcpIp = false,
    int TcpIpPort = 5555
);

public sealed record DeviceDto(
    string DeviceId,
    string? Serial,
    string? MdnsServiceName,
    string? LastEndpoint,
    string? Model,
    DateTimeOffset RegisteredAtUtc,
    DateTimeOffset LastSeenAtUtc
);

public sealed record RegisterDeviceResponse(
    DeviceDto Device,
    string CompanionStatus
);

public sealed class RegisterDeviceHandler(
    IDeviceRepository repository,
    IAdbGateway adb,
    ICompanionApkLocator companionLocator,
    TimeProvider timeProvider,
    IQrPairingServer? qrPairingServer = null)
{
    private const string PairingPasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public async Task<Result<RegisterDeviceResponse>> HandleAsync(
        RegisterDeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Device.IsValidDeviceId(command.DeviceId))
            return DeviceErrors.InvalidId(command.DeviceId);

        if (command.UseQrPairing)
        {
            if (command.UseTcpIp ||
                !string.IsNullOrWhiteSpace(command.Host) ||
                !string.IsNullOrWhiteSpace(command.PairEndpoint) ||
                !string.IsNullOrWhiteSpace(command.PairingCode))
            {
                return DeviceErrors.QrConflictingOptions();
            }

            if (command.QrTimeoutSeconds is < 15 or > 600)
                return DeviceErrors.InvalidQrTimeout(command.QrTimeoutSeconds);

            if (qrPairingServer is null)
                return DeviceErrors.QrPairingUnavailable();
        }
        else if (command.UseTcpIp)
        {
            if (!string.IsNullOrWhiteSpace(command.PairEndpoint) ||
                !string.IsNullOrWhiteSpace(command.PairingCode))
            {
                return DeviceErrors.TcpIpConflictingOptions();
            }

            var effectivePort = command.TcpIpPort;
            if (!string.IsNullOrWhiteSpace(command.Host))
            {
                var (_, hostPort) = AdbDiscoveryHelpers.ParseHostAndOptionalPort(command.Host);
                if (hostPort.HasValue)
                    effectivePort = hostPort.Value;
            }

            if (effectivePort is < 1024 or > 65535)
                return DeviceErrors.InvalidTcpIpPort(effectivePort);
        }
        else if (!string.IsNullOrWhiteSpace(command.PairEndpoint) && string.IsNullOrWhiteSpace(command.PairingCode))
        {
            return DeviceErrors.PairingCodeRequired();
        }

        var existing = await repository.GetByIdAsync(command.DeviceId, cancellationToken);
        if (existing is not null && !command.ForceOverwrite)
            return DeviceErrors.AlreadyRegistered(command.DeviceId);

        if (await adb.GetVersionAsync(cancellationToken) is null)
            return DeployErrors.AdbUnavailable(adb.ExecutablePath);

        IQrPairingSession? qrSession = null;
        var effectivePairEndpoint = command.PairEndpoint;

        try
        {
            if (command.UseQrPairing)
            {
                var serviceName = $"fastdeploy-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}";
                var password = GeneratePairingPassword(12);
                var payload = QrPairingPayload.Create(serviceName, password);

                qrSession = await qrPairingServer!.StartAsync(
                    command.DeviceId,
                    payload,
                    TimeSpan.FromSeconds(command.QrTimeoutSeconds),
                    openBrowser: true,
                    cancellationToken);

                command.OnQrSessionStarted?.Invoke(qrSession.LocalUrl, qrSession.TerminalQr);

                var deadline = timeProvider.GetUtcNow().AddSeconds(command.QrTimeoutSeconds);
                MdnsServiceSnapshot? pairingService = null;

                while (true)
                {
                    var mdnsServices = await adb.ListMdnsServicesAsync(cancellationToken);
                    pairingService = mdnsServices.FirstOrDefault(s =>
                        s.ServiceType.Contains("_adb-tls-pairing", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));

                    if (pairingService is not null)
                        break;

                    var remaining = deadline - timeProvider.GetUtcNow();
                    if (remaining <= TimeSpan.Zero)
                    {
                        var timeoutError = DeviceErrors.QrPairingTimeout(command.QrTimeoutSeconds);
                        qrSession.UpdateStatus(QrPairingStage.Failed, timeoutError.Description);
                        return timeoutError;
                    }

                    var delay = remaining < TimeSpan.FromMilliseconds(500)
                        ? remaining
                        : TimeSpan.FromMilliseconds(500);
                    await Task.Delay(delay, timeProvider, cancellationToken);
                }

                qrSession.UpdateStatus(QrPairingStage.Pairing, $"Pairing with {pairingService.Endpoint}...");
                var pairRes = await adb.PairAsync(pairingService.Endpoint, payload.Password, cancellationToken);
                if (!pairRes.IsSuccess || pairRes.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase))
                {
                    var pairError = DeployErrors.AdbCommandFailed("pair", pairRes.CombinedOutput);
                    qrSession.UpdateStatus(QrPairingStage.Failed, pairError.Description);
                    return pairError;
                }

                effectivePairEndpoint = pairingService.Endpoint;
                qrSession.UpdateStatus(QrPairingStage.Connecting, "Paired! Connecting to Wireless ADB...");
            }
            else if (!string.IsNullOrWhiteSpace(command.PairEndpoint))
            {
                var pairRes = await adb.PairAsync(command.PairEndpoint, command.PairingCode!, cancellationToken);
                if (!pairRes.IsSuccess || pairRes.CombinedOutput.Contains("failed", StringComparison.OrdinalIgnoreCase))
                    return DeployErrors.AdbCommandFailed("pair", pairRes.CombinedOutput);
            }

            string? target = null;
            string? mdnsServiceName = null;
            string? resolvedEndpoint = command.Host;

            if (command.UseTcpIp)
            {
                IReadOnlyList<AdbDeviceSnapshot> allDevices;
                try
                {
                    allDevices = await adb.ListDevicesAsync(cancellationToken);
                }
                catch (InvalidOperationException ex)
                {
                    return DeployErrors.AdbCommandFailed("devices", ex.Message);
                }

                var usbDevices = allDevices
                    .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase) &&
                                AdbDiscoveryHelpers.IsUsbTransport(d.TransportId))
                    .ToList();

                if (usbDevices.Count == 0)
                    return DeviceErrors.UsbDeviceRequired();

                if (usbDevices.Count > 1)
                    return DeviceErrors.MultipleUsbDevices();

                var usbSerial = usbDevices[0].TransportId;
                var effectivePort = command.TcpIpPort;
                List<string> candidateEndpoints;

                if (!string.IsNullOrWhiteSpace(command.Host))
                {
                    var (explicitHost, explicitPort) = AdbDiscoveryHelpers.ParseHostAndOptionalPort(command.Host);
                    if (explicitPort.HasValue)
                        effectivePort = explicitPort.Value;
                    candidateEndpoints = [$"{explicitHost}:{effectivePort}"];
                }
                else
                {
                    var detectedIps = await adb.GetDeviceIpAddressesAsync(usbSerial, cancellationToken);
                    if (detectedIps.Count == 0)
                        return DeviceErrors.TcpIpAddressNotFound();

                    candidateEndpoints = detectedIps.Select(ip => $"{ip}:{effectivePort}").ToList();
                }

                var tcpIpRes = await adb.EnableTcpIpAsync(usbSerial, effectivePort, cancellationToken);
                if (!tcpIpRes.IsSuccess)
                    return DeployErrors.AdbCommandFailed("tcpip", tcpIpRes.CombinedOutput);

                // Give adbd a moment to restart in TCP/IP mode before attempting to connect.
                await Task.Delay(TimeSpan.FromMilliseconds(1000), timeProvider, cancellationToken);

                const int maxConnectAttempts = 3;
                for (var attempt = 0; attempt < maxConnectAttempts && target is null; attempt++)
                {
                    foreach (var endpoint in candidateEndpoints)
                    {
                        var connectRes = await adb.ConnectAsync(endpoint, cancellationToken);
                        if (AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
                        {
                            target = endpoint;
                            resolvedEndpoint = endpoint;
                            break;
                        }
                    }

                    if (target is null && attempt + 1 < maxConnectAttempts)
                        await Task.Delay(TimeSpan.FromMilliseconds(1000), timeProvider, cancellationToken);
                }

                if (target is null)
                    return DeviceErrors.Offline(command.DeviceId);
            }
            else if (!string.IsNullOrWhiteSpace(command.Host))
            {
                var connectRes = await adb.ConnectAsync(command.Host, cancellationToken);
                if (!AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
                {
                    return DeviceErrors.Offline(command.DeviceId);
                }
                target = command.Host;
            }
            else
            {
                var pairHost = AdbDiscoveryHelpers.ExtractHost(effectivePairEndpoint);
                var maxAttempts = pairHost is not null ? (command.UseQrPairing ? 10 : 5) : 1;
                MdnsServiceSnapshot? tlsService = null;

                for (var attempt = 0; attempt < maxAttempts; attempt++)
                {
                    var mdnsServices = await adb.ListMdnsServicesAsync(cancellationToken);
                    tlsService = mdnsServices.FirstOrDefault(s =>
                        s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                        (pairHost is null || AdbDiscoveryHelpers.EndpointMatchesHost(s.Endpoint, pairHost)));

                    if (tlsService is not null)
                        break;

                    if (attempt + 1 < maxAttempts)
                        await Task.Delay(TimeSpan.FromMilliseconds(500), timeProvider, cancellationToken);
                }

                if (tlsService is not null)
                {
                    mdnsServiceName = tlsService.ServiceName;
                    resolvedEndpoint = tlsService.Endpoint;
                    var connectRes = await adb.ConnectAsync(tlsService.Endpoint, cancellationToken);
                    if (AdbDiscoveryHelpers.IsConnectSuccessful(connectRes))
                    {
                        target = tlsService.Endpoint;
                    }
                }

                if (target is null)
                {
                    if (!string.IsNullOrWhiteSpace(effectivePairEndpoint))
                    {
                        var offlineError = DeviceErrors.Offline(command.DeviceId);
                        qrSession?.UpdateStatus(QrPairingStage.Failed, offlineError.Description);
                        return offlineError;
                    }

                    IReadOnlyList<AdbDeviceSnapshot> allDevices;
                    try
                    {
                        allDevices = await adb.ListDevicesAsync(cancellationToken);
                    }
                    catch (InvalidOperationException ex)
                    {
                        return DeployErrors.AdbCommandFailed("devices", ex.Message);
                    }

                    var online = allDevices
                        .Where(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (online.Count == 1)
                    {
                        target = online[0].TransportId;
                        resolvedEndpoint ??= target.Contains(':') ? target : null;
                    }
                    else
                    {
                        return DeviceErrors.AmbiguousDiscovery();
                    }
                }
            }

            var serial = await adb.GetPropAsync(target, "ro.serialno", cancellationToken);
            var model = await adb.GetPropAsync(target, "ro.product.model", cancellationToken);

            if (mdnsServiceName is null)
            {
                var mdnsServices = await adb.ListMdnsServicesAsync(cancellationToken);
                var matched = mdnsServices.FirstOrDefault(s =>
                    s.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                    ((resolvedEndpoint is not null && string.Equals(s.Endpoint, resolvedEndpoint, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrWhiteSpace(serial) && s.ServiceName.Contains(serial, StringComparison.OrdinalIgnoreCase))));
                mdnsServiceName = matched?.ServiceName;
            }

            var companionStatus = "skipped";
            if (!command.SkipCompanionInstall)
            {
                var apkPath = companionLocator.ResolveApkPath(command.ExplicitCompanionApkPath);
                if (apkPath is not null)
                {
                    var installRes = await adb.InstallApkAsync(target, apkPath, allowDowngrade: false, grantPermissions: true, cancellationToken);
                    if (!installRes.IsSuccess)
                    {
                        var installError = DeployErrors.AdbCommandFailed("install companion", installRes.CombinedOutput);
                        qrSession?.UpdateStatus(QrPairingStage.Failed, installError.Description);
                        return installError;
                    }
                    companionStatus = "installed";
                }
                else
                {
                    var alreadyInstalled = await adb.IsPackageInstalledAsync(target, CompanionConstants.PackageId, cancellationToken);
                    companionStatus = alreadyInstalled ? "already_installed" : "apk_not_found";
                }
            }

            var now = timeProvider.GetUtcNow();
            Device device;
            if (existing is not null)
            {
                existing.UpdateRegistration(serial, mdnsServiceName, resolvedEndpoint, model, now);
                device = existing;
            }
            else
            {
                var created = Device.Register(command.DeviceId, serial, mdnsServiceName, resolvedEndpoint, model, now);
                if (!created.IsSuccess)
                {
                    qrSession?.UpdateStatus(QrPairingStage.Failed, created.Error!.Description);
                    return created.Error!;
                }
                device = created.Value;
            }

            await repository.SaveAsync(device, cancellationToken);

            qrSession?.UpdateStatus(QrPairingStage.Completed, $"Registered '{command.DeviceId}'!");

            return new RegisterDeviceResponse(
                new DeviceDto(
                    device.DeviceId,
                    device.Serial,
                    device.MdnsServiceName,
                    device.LastEndpoint,
                    device.Model,
                    device.RegisteredAtUtc,
                    device.LastSeenAtUtc),
                companionStatus);
        }
        finally
        {
            if (qrSession is not null)
            {
                await qrSession.DisposeAsync();
            }
        }
    }

    private static string GeneratePairingPassword(int length)
    {
        Span<char> chars = stackalloc char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = PairingPasswordAlphabet[RandomNumberGenerator.GetInt32(PairingPasswordAlphabet.Length)];
        }
        return new string(chars);
    }
}
