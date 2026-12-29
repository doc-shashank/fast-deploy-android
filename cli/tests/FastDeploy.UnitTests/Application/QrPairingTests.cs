using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Domain;
using FastDeploy.Domain.Devices;
using Xunit;

namespace FastDeploy.UnitTests.Application;

public sealed class QrPairingTests
{
    [Fact]
    public async Task Register_QrMode_GeneratesWifiAdbPayloadPairsAndConnects()
    {
        var repo = new InMemoryDeviceRepo();
        var qrServer = new FakeQrPairingServer();
        var adb = new QrFlowAdbGateway(() => qrServer.LastPayload?.ServiceName);
        var handler = new RegisterDeviceHandler(
            repo,
            adb,
            new NullCompanionApkLocator(),
            TimeProvider.System,
            qrServer);

        Uri? notifiedUrl = null;
        string? notifiedTerminalQr = null;

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseQrPairing: true,
            QrTimeoutSeconds: 30,
            OnQrSessionStarted: (url, qr) =>
            {
                notifiedUrl = url;
                notifiedTerminalQr = qr;
            }));

        Assert.True(result.IsSuccess);
        Assert.NotNull(qrServer.LastPayload);
        Assert.StartsWith("WIFI:T:ADB;S:fastdeploy-", qrServer.LastPayload!.QrText);
        Assert.EndsWith(";;", qrServer.LastPayload.QrText);
        Assert.Contains($";P:{qrServer.LastPayload.Password};;", qrServer.LastPayload.QrText);

        Assert.Equal("192.168.1.50:41234", adb.PairedEndpoint);
        Assert.Equal(qrServer.LastPayload.Password, adb.PairedCode);
        Assert.Equal("192.168.1.50:37890", adb.ConnectedEndpoint);

        Assert.NotNull(notifiedUrl);
        Assert.Equal("FAKE-TERMINAL-QR", notifiedTerminalQr);

        Assert.Contains(QrPairingStage.Pairing, qrServer.Session!.Stages);
        Assert.Contains(QrPairingStage.Connecting, qrServer.Session.Stages);
        Assert.Equal(QrPairingStage.Completed, qrServer.Session.Stages.Last());
        Assert.True(qrServer.Session.Disposed);

        var saved = await repo.GetByIdAsync("pixel7");
        Assert.NotNull(saved);
        Assert.Equal("192.168.1.50:37890", saved!.LastEndpoint);
        Assert.Equal("adb-SER777-connect", saved.MdnsServiceName);
    }

    [Theory]
    [InlineData("192.168.1.10:5555", null, null)]
    [InlineData(null, "192.168.1.10:41234", "123456")]
    [InlineData(null, null, "123456")]
    public async Task Register_QrMode_ConflictingWithHostOrPair_ReturnsValidationError(
        string? host, string? pair, string? code)
    {
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            new QrFlowAdbGateway(() => null),
            new NullCompanionApkLocator(),
            TimeProvider.System,
            new FakeQrPairingServer());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            Host: host,
            PairEndpoint: pair,
            PairingCode: code,
            UseQrPairing: true));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.ConflictingOptions", result.Error!.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(601)]
    public async Task Register_QrMode_InvalidTimeout_ReturnsValidationError(int timeoutSeconds)
    {
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            new QrFlowAdbGateway(() => null),
            new NullCompanionApkLocator(),
            TimeProvider.System,
            new FakeQrPairingServer());

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseQrPairing: true,
            QrTimeoutSeconds: timeoutSeconds));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.InvalidQrTimeout", result.Error!.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public async Task Register_QrMode_Timeout_ReturnsQrPairingTimeout()
    {
        var qrServer = new FakeQrPairingServer();
        var fakeTime = new AdvancingTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var handler = new RegisterDeviceHandler(
            new InMemoryDeviceRepo(),
            new QrFlowAdbGateway(() => null, onListMdns: () => fakeTime.Advance(TimeSpan.FromSeconds(10))),
            new NullCompanionApkLocator(),
            fakeTime,
            qrServer);

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            DeviceId: "pixel7",
            UseQrPairing: true,
            QrTimeoutSeconds: 15));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.QrPairingTimeout", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(QrPairingStage.Failed, qrServer.Session!.Stages.Last());
        Assert.True(qrServer.Session.Disposed);
    }

    private sealed class FakeQrPairingServer : IQrPairingServer
    {
        public QrPairingPayload? LastPayload { get; private set; }
        public FakeQrPairingSession? Session { get; private set; }

        public Task<IQrPairingSession> StartAsync(
            string deviceId,
            QrPairingPayload payload,
            TimeSpan timeout,
            bool openBrowser,
            CancellationToken cancellationToken = default)
        {
            LastPayload = payload;
            Session = new FakeQrPairingSession();
            return Task.FromResult<IQrPairingSession>(Session);
        }
    }

    private sealed class FakeQrPairingSession : IQrPairingSession
    {
        public Uri LocalUrl { get; } = new("http://127.0.0.1:54321/");
        public string TerminalQr => "FAKE-TERMINAL-QR";
        public List<QrPairingStage> Stages { get; } = [];
        public bool Disposed { get; private set; }

        public void UpdateStatus(QrPairingStage stage, string message) => Stages.Add(stage);

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class QrFlowAdbGateway(Func<string?> expectedServiceName, Action? onListMdns = null) : IAdbGateway
    {
        private bool _paired;
        public string ExecutablePath => "adb";
        public string? PairedEndpoint { get; private set; }
        public string? PairedCode { get; private set; }
        public string? ConnectedEndpoint { get; private set; }

        public Task<string?> GetVersionAsync(CancellationToken ct = default) => Task.FromResult<string?>("1.0.41");
        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AdbDeviceSnapshot>>([]);

        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken ct = default)
        {
            onListMdns?.Invoke();
            var svcName = expectedServiceName();
            if (svcName is null)
                return Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>([]);

            if (!_paired)
            {
                return Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>(
                [
                    new MdnsServiceSnapshot(svcName, "_adb-tls-pairing._tcp", "192.168.1.50:41234")
                ]);
            }

            return Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>(
            [
                new MdnsServiceSnapshot("adb-SER777-connect", "_adb-tls-connect._tcp", "192.168.1.50:37890")
            ]);
        }

        public Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken ct = default)
        {
            PairedEndpoint = endpoint;
            PairedCode = pairingCode;
            _paired = true;
            return Task.FromResult(new AdbOperationResult(0, "Successfully paired", ""));
        }

        public Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken ct = default)
        {
            ConnectedEndpoint = endpoint;
            return Task.FromResult(new AdbOperationResult(0, $"connected to {endpoint}", ""));
        }

        public Task<string?> GetPropAsync(string target, string prop, CancellationToken ct = default) =>
            Task.FromResult<string?>(prop == "ro.serialno" ? "SER777" : "Pixel 7");
        public Task<bool> IsPackageInstalledAsync(string target, string pkg, CancellationToken ct = default) =>
            Task.FromResult(true);
        public Task<AdbOperationResult> InstallApkAsync(string target, string apk, bool d, bool g, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "Success", ""));
        public Task<int> ForwardToDevicePortAsync(string target, int port, CancellationToken ct = default) => Task.FromResult(55000);
        public Task RemoveForwardAsync(string target, int port, CancellationToken ct = default) => Task.CompletedTask;
        public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string t, string a, string s, string r, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "ok", ""));
        public Task<AdbOperationResult> LaunchAppAsync(string t, string p, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "ok", ""));
    }

    private sealed class InMemoryDeviceRepo : IDeviceRepository
    {
        private readonly Dictionary<string, Device> _map = new(StringComparer.OrdinalIgnoreCase);
        public string StorageLocation => "memory://devices.json";
        public Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Device>>(_map.Values.ToList());
        public Task<Device?> GetByIdAsync(string id, CancellationToken ct = default) => Task.FromResult(_map.GetValueOrDefault(id));
        public Task SaveAsync(Device device, CancellationToken ct = default) { _map[device.DeviceId] = device; return Task.CompletedTask; }
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(_map.Remove(id));
    }

    private sealed class NullCompanionApkLocator : ICompanionApkLocator
    {
        public string? ResolveApkPath(string? explicitPath = null) => null;
    }

    private sealed class AdvancingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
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
