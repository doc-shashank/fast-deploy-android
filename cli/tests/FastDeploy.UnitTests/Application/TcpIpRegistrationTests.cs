using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Domain;
using FastDeploy.Domain.Devices;
using Xunit;

namespace FastDeploy.UnitTests.Application;

public sealed class TcpIpRegistrationTests
{
    [Fact]
    public async Task Register_TcpIpMode_AutoDetectsHotspotIpEnablesTcpIpAndConnects()
    {
        var repo = new InMemoryDeviceRepo();
        var adb = new TcpIpAdbGateway(
            usbDevices: [new AdbDeviceSnapshot("R58M123456", "device", "Pixel_7", "panther")],
            detectedIps: ["192.168.1.42", "192.168.43.1"],
            reachableEndpoints: ["192.168.43.1:5555"]);
        var handler = new RegisterDeviceHandler(
            repo,
            adb,
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseTcpIp: true));

        Assert.True(result.IsSuccess);
        Assert.Equal("R58M123456", adb.EnabledTcpIpTarget);
        Assert.Equal(5555, adb.EnabledTcpIpPort);
        Assert.Equal("192.168.43.1:5555", result.Value.Device.LastEndpoint);
        Assert.Equal("R58M123456", result.Value.Device.Serial);

        var saved = await repo.GetByIdAsync("pixel7");
        Assert.NotNull(saved);
        Assert.Equal("192.168.43.1:5555", saved!.LastEndpoint);
    }

    [Fact]
    public async Task Register_TcpIpMode_WithExplicitHostAndCustomPort_UsesProvidedEndpoint()
    {
        var repo = new InMemoryDeviceRepo();
        var adb = new TcpIpAdbGateway(
            usbDevices: [new AdbDeviceSnapshot("R58M123456", "device", "Pixel_7", "panther")],
            detectedIps: [],
            reachableEndpoints: ["192.168.43.1:5566"]);
        var handler = new RegisterDeviceHandler(
            repo,
            adb,
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            Host: "192.168.43.1",
            UseTcpIp: true,
            TcpIpPort: 5566));

        Assert.True(result.IsSuccess);
        Assert.Equal(5566, adb.EnabledTcpIpPort);
        Assert.Equal("192.168.43.1:5566", result.Value.Device.LastEndpoint);
    }

    [Fact]
    public async Task Register_TcpIpMode_WithHostContainingPort_UsesHostPortForTcpIp()
    {
        var repo = new InMemoryDeviceRepo();
        var adb = new TcpIpAdbGateway(
            usbDevices: [new AdbDeviceSnapshot("R58M123456", "device", "Pixel_7", "panther")],
            detectedIps: [],
            reachableEndpoints: ["192.168.43.1:5577"]);
        var handler = new RegisterDeviceHandler(
            repo,
            adb,
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            Host: "192.168.43.1:5577",
            UseTcpIp: true));

        Assert.True(result.IsSuccess);
        Assert.Equal(5577, adb.EnabledTcpIpPort);
        Assert.Equal("192.168.43.1:5577", result.Value.Device.LastEndpoint);
    }

    [Fact]
    public async Task Register_TcpIpMode_WithoutUsbDevice_ReturnsUsbDeviceRequired()
    {
        var adb = new TcpIpAdbGateway(
            usbDevices: [new AdbDeviceSnapshot("192.168.1.50:5555", "device", "Pixel_7", "panther")],
            detectedIps: ["192.168.1.50"],
            reachableEndpoints: ["192.168.1.50:5555"]);
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            adb,
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseTcpIp: true));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.UsbDeviceRequired", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public async Task Register_TcpIpMode_WithMultipleUsbDevices_ReturnsMultipleUsbDevices()
    {
        var adb = new TcpIpAdbGateway(
            usbDevices:
            [
                new AdbDeviceSnapshot("SER001", "device", "Pixel_7", "panther"),
                new AdbDeviceSnapshot("SER002", "device", "Pixel_8", "shiba")
            ],
            detectedIps: ["192.168.43.1"],
            reachableEndpoints: ["192.168.43.1:5555"]);
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            adb,
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseTcpIp: true));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.MultipleUsbDevices", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Theory]
    [InlineData(true, null, null)]
    [InlineData(false, "192.168.1.10:41234", "123456")]
    [InlineData(false, null, "123456")]
    public async Task Register_TcpIpMode_ConflictingOptions_ReturnsValidationError(
        bool useQr, string? pair, string? code)
    {
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            new TcpIpAdbGateway([], [], []),
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            PairEndpoint: pair,
            PairingCode: code,
            UseQrPairing: useQr,
            UseTcpIp: true));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.ConflictingOptions", result.Error!.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(70000)]
    public async Task Register_TcpIpMode_InvalidPort_ReturnsValidationError(int port)
    {
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            new TcpIpAdbGateway([], [], []),
            new NullCompanionApkLocator(),
            new InstantDelayTimeProvider());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseTcpIp: true,
            TcpIpPort: port));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.InvalidTcpIpPort", result.Error!.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    private sealed class TcpIpAdbGateway(
        IReadOnlyList<AdbDeviceSnapshot> usbDevices,
        IReadOnlyList<string> detectedIps,
        IReadOnlyList<string> reachableEndpoints) : IAdbGateway
    {
        private readonly HashSet<string> _reachable = new(reachableEndpoints, StringComparer.OrdinalIgnoreCase);

        public string ExecutablePath => "adb";
        public string? EnabledTcpIpTarget { get; private set; }
        public int? EnabledTcpIpPort { get; private set; }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("Android Debug Bridge version 1.0.41");

        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(usbDevices);

        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>([]);

        public Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Successfully paired", string.Empty));

        public Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default)
        {
            if (_reachable.Contains(endpoint))
                return Task.FromResult(new AdbOperationResult(0, $"connected to {endpoint}", string.Empty));
            return Task.FromResult(new AdbOperationResult(0, $"cannot connect to {endpoint}:10060", string.Empty));
        }

        public Task<AdbOperationResult> EnableTcpIpAsync(string target, int port, CancellationToken cancellationToken = default)
        {
            EnabledTcpIpTarget = target;
            EnabledTcpIpPort = port;
            return Task.FromResult(new AdbOperationResult(0, $"restarting in TCP mode port: {port}", string.Empty));
        }

        public Task<IReadOnlyList<string>> GetDeviceIpAddressesAsync(string target, CancellationToken cancellationToken = default) =>
            Task.FromResult(detectedIps);

        public Task<string?> GetPropAsync(string target, string propertyName, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(propertyName switch
            {
                "ro.serialno" => "R58M123456",
                "ro.product.model" => "Pixel 7",
                _ => null
            });

        public Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<AdbOperationResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Success", string.Empty));

        public Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken cancellationToken = default) =>
            Task.FromResult(55123);

        public Task RemoveForwardAsync(string target, int localPort, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Starting", string.Empty));

        public Task<AdbOperationResult> LaunchAppAsync(string target, string packageName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Events injected: 1", string.Empty));
    }

    private sealed class InMemoryDeviceRepo : IDeviceRepository
    {
        private readonly Dictionary<string, Device> _store = new(StringComparer.OrdinalIgnoreCase);

        public string StorageLocation => "memory";

        public Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Device>>(_store.Values.ToList());

        public Task<Device?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.TryGetValue(deviceId, out var d) ? d : null);

        public Task SaveAsync(Device device, CancellationToken cancellationToken = default)
        {
            _store[device.DeviceId] = device;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.Remove(deviceId));
    }

    private sealed class NullCompanionApkLocator : ICompanionApkLocator
    {
        public string? ResolveApkPath(string? explicitPath = null) => null;
    }

    private sealed class InstantDelayTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callback(state);
            return new NoOpTimer();
        }

        private sealed class NoOpTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
