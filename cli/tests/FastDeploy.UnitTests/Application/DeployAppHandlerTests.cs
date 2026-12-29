using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Deployments;
using FastDeploy.Application.UseCases.Devices;
using FastDeploy.Application.UseCases.Diagnostics;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;
using Xunit;

namespace FastDeploy.UnitTests.Application;

public sealed class DeployAppHandlerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static ApkArtifact SampleApk() =>
        ApkArtifact.Create("C:\\tmp\\app.apk", "com.example.app", "Example", "1.0.0", 10, 4096, new string('a', 64)).Value;

    private static Device SampleDevice() =>
        Device.Register("pixel7", "SER123", "adb-SER123-xyz", "192.168.1.42:37000", "Pixel 7", FixedNow.AddDays(-1)).Value;

    [Fact]
    public async Task Deploy_Approved_InstallsAndReportsCompletion()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Approved);
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), bridge, new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk", LaunchAfterInstall: true));

        Assert.True(result.IsSuccess);
        Assert.Equal("com.example.app", result.Value.Apk.PackageName);
        Assert.True(adb.InstallCalled);
        Assert.True(adb.LaunchCalled);
        Assert.True(bridge.CompletionReported);
        Assert.Equal(1, repo.SaveCount);
    }

    [Fact]
    public async Task Deploy_Denied_ReturnsForbiddenAndDoesNotInstall()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Denied);
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), bridge, new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk"));

        Assert.False(result.IsSuccess);
        Assert.Equal("Deploy.RejectedByUser", result.Error!.Code);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.False(adb.InstallCalled);
    }

    [Fact]
    public async Task Deploy_TimedOut_ReturnsConflict()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.TimedOut);
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), bridge, new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk"));

        Assert.False(result.IsSuccess);
        Assert.Equal("Deploy.ApprovalTimeout", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public async Task Deploy_MissingCompanion_ReturnsNotFound()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = false
        };
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), new FakeCompanionBridge(ApprovalOutcome.Approved), new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk"));

        Assert.False(result.IsSuccess);
        Assert.Equal("Companion.NotInstalled", result.Error!.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
    }

    [Fact]
    public async Task Deploy_DiscoversNewPortViaMdnsAndUpdatesDevice()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [],
            MdnsServices = [new MdnsServiceSnapshot("adb-SER123-xyz", "_adb-tls-connect._tcp", "192.168.1.42:49999")],
            CompanionInstalled = true
        };
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), new FakeCompanionBridge(ApprovalOutcome.Approved), new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk"));

        Assert.True(result.IsSuccess);
        Assert.Equal("192.168.1.42:49999", result.Value.ResolvedTarget);
        var saved = await repo.GetByIdAsync("pixel7");
        Assert.Equal("192.168.1.42:49999", saved!.LastEndpoint);
        Assert.Equal(FixedNow, saved.LastSeenAtUtc);
    }

    [Fact]
    public async Task RegisterAndRemoveDevice_EnforcesDuplicateConflictAndRemoval()
    {
        var repo = new FakeDeviceRepository();
        var adb = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("192.168.1.50:5555", "device", "Pixel_8", "shiba")]
        };
        var register = new RegisterDeviceHandler(repo, adb, new FakeCompanionLocator(null), new FixedTimeProvider(FixedNow));

        var first = await register.HandleAsync(new RegisterDeviceCommand("pixel8", Host: "192.168.1.50:5555", SkipCompanionInstall: true));
        Assert.True(first.IsSuccess);

        var dup = await register.HandleAsync(new RegisterDeviceCommand("pixel8", Host: "192.168.1.50:5555", SkipCompanionInstall: true));
        Assert.False(dup.IsSuccess);
        Assert.Equal(ErrorType.Conflict, dup.Error!.Type);

        var remove = new RemoveDeviceHandler(repo);
        Assert.True((await remove.HandleAsync(new RemoveDeviceCommand("pixel8"))).IsSuccess);
        var missing = await remove.HandleAsync(new RemoveDeviceCommand("pixel8"));
        Assert.False(missing.IsSuccess);
        Assert.Equal(ErrorType.NotFound, missing.Error!.Type);
    }

    [Fact]
    public async Task Deploy_AdbConnectUnableToConnect_ReturnsDeviceOffline()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [],
            MdnsServices = [],
            ConnectResultFactory = endpoint => new AdbOperationResult(0, $"unable to connect to {endpoint}:10061", ""),
            CompanionInstalled = true
        };
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), new FakeCompanionBridge(ApprovalOutcome.Approved), new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk"));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.Offline", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public async Task Register_AdbConnectUnableToConnect_ReturnsDeviceOffline()
    {
        var repo = new FakeDeviceRepository();
        var adb = new FakeAdbGateway
        {
            ConnectResultFactory = endpoint => new AdbOperationResult(0, $"unable to connect to {endpoint}:10061", "")
        };
        var handler = new RegisterDeviceHandler(repo, adb, new FakeCompanionLocator(null), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new RegisterDeviceCommand("pixel9", Host: "192.168.1.42:37000", SkipCompanionInstall: true));

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.Offline", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public async Task Register_AfterPair_DoesNotSilentlyRegisterUnrelatedOnlineUsbDevice()
    {
        // Case 1: mDNS is initially empty and exposes the paired device on poll #2
        var pollCount = 0;
        var repo1 = new FakeDeviceRepository();
        var adb1 = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("USB-SERIAL-999", "device", "Pixel_USB", "oriole")],
            ListMdnsHandler = () =>
            {
                pollCount++;
                return pollCount >= 2
                    ? [new MdnsServiceSnapshot("adb-WIFI123-xyz", "_adb-tls-connect._tcp", "192.168.1.42:39000")]
                    : [];
            }
        };
        var handler1 = new RegisterDeviceHandler(repo1, adb1, new FakeCompanionLocator(null), new FixedTimeProvider(FixedNow));

        var res1 = await handler1.HandleAsync(new RegisterDeviceCommand(
            "pixel-wifi",
            PairEndpoint: "192.168.1.42:41987",
            PairingCode: "123456",
            SkipCompanionInstall: true));

        Assert.True(res1.IsSuccess);
        Assert.Equal("192.168.1.42:39000", res1.Value.Device.LastEndpoint);

        // Case 2: mDNS never appears after --pair -> must fail rather than silently registering unrelated USB device
        var repo2 = new FakeDeviceRepository();
        var adb2 = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("USB-SERIAL-999", "device", "Pixel_USB", "oriole")],
            MdnsServices = []
        };
        var handler2 = new RegisterDeviceHandler(repo2, adb2, new FakeCompanionLocator(null), new FixedTimeProvider(FixedNow));

        var res2 = await handler2.HandleAsync(new RegisterDeviceCommand(
            "pixel-wifi-missing",
            PairEndpoint: "192.168.1.42:41987",
            PairingCode: "123456",
            SkipCompanionInstall: true));

        Assert.False(res2.IsSuccess);
    }

    [Fact]
    public async Task Register_PairWithIpv6Endpoint_MatchesIpv6MdnsService()
    {
        var repo = new FakeDeviceRepository();
        var adb = new FakeAdbGateway
        {
            Devices = [],
            MdnsServices =
            [
                new MdnsServiceSnapshot("adb-OTHER-xyz", "_adb-tls-connect._tcp", "[fe80::2]:39999"),
                new MdnsServiceSnapshot("adb-IPV6-xyz", "_adb-tls-connect._tcp", "[fe80::1]:38888")
            ]
        };
        var handler = new RegisterDeviceHandler(repo, adb, new FakeCompanionLocator(null), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new RegisterDeviceCommand(
            "pixel-ipv6",
            PairEndpoint: "[fe80::1]:41987",
            PairingCode: "654321",
            SkipCompanionInstall: true));

        Assert.True(result.IsSuccess);
        Assert.Equal("[fe80::1]:38888", result.Value.Device.LastEndpoint);
        Assert.Contains("[fe80::1]:38888", adb.ConnectedEndpoints);
    }

    [Fact]
    public async Task ListDevices_WhenAdbListDevicesThrows_ReturnsFailureResult()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            ListDevicesHandler = () => throw new InvalidOperationException("adb daemon crashed")
        };
        var handler = new ListDevicesHandler(repo, adb);

        var result = await handler.HandleAsync(new ListDevicesQuery());

        Assert.False(result.IsSuccess);
        Assert.Equal("Adb.CommandFailed", result.Error!.Code);
    }

    [Fact]
    public async Task Doctor_WhenAdbUnavailable_StillReturnsReportWithEnvironmentDiagnostics()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway { AdbVersion = null };
        var handler = new GetDoctorReportHandler(repo, adb, new FakeCompanionLocator(null), new FakeHostEnv());

        var result = await handler.HandleAsync(new GetDoctorReportQuery());

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.AdbAvailable);
        Assert.Equal("0.0.1", result.Value.CliVersion);
        Assert.Equal(".NET 10.0", result.Value.DotnetRuntime);
        Assert.Equal("memory://devices.json", result.Value.RegistryPath);
        Assert.Equal(1, result.Value.RegisteredDeviceCount);
    }

    [Fact]
    public async Task Deploy_WhenLaunchAfterInstallFails_ReportsLaunchFailureInResponse()
    {
        var repo = new FakeDeviceRepository(SampleDevice());
        var adb = new FakeAdbGateway
        {
            Devices = [new AdbDeviceSnapshot("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true,
            LaunchAppResult = new AdbOperationResult(1, "", "No activities found to run")
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Approved);
        var handler = new DeployAppHandler(repo, adb, new FakeApkInspector(SampleApk()), bridge, new FakeHostEnv(), new FixedTimeProvider(FixedNow));

        var result = await handler.HandleAsync(new DeployAppCommand("pixel7", "C:\\tmp\\app.apk", LaunchAfterInstall: true));

        Assert.True(result.IsSuccess);
        Assert.True(adb.LaunchCalled);

        var launchSucceededProp = typeof(DeployAppResponse).GetProperty("LaunchSucceeded");
        Assert.NotNull(launchSucceededProp);
        Assert.Equal(false, launchSucceededProp!.GetValue(result.Value));

        var launchOutputProp = typeof(DeployAppResponse).GetProperty("LaunchOutput");
        Assert.NotNull(launchOutputProp);
        var launchOutput = launchOutputProp!.GetValue(result.Value) as string;
        Assert.Contains("No activities found to run", launchOutput ?? string.Empty);
    }

    internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal sealed class FakeHostEnv : IHostEnvironmentInfo
    {
        public string MachineName => "TEST-PC";
        public string RuntimeDescription => ".NET 10.0";
        public string CliVersion => "0.0.1";
    }

    internal sealed class FakeCompanionLocator(string? path) : ICompanionApkLocator
    {
        public string? ResolveApkPath(string? explicitPath = null) => explicitPath ?? path;
    }

    internal sealed class FakeDeviceRepository(params Device[] seed) : IDeviceRepository
    {
        private readonly Dictionary<string, Device> _items =
            seed.ToDictionary(d => d.DeviceId, StringComparer.OrdinalIgnoreCase);

        public int SaveCount { get; private set; }
        public string StorageLocation => "memory://devices.json";

        public Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Device>>(_items.Values.ToList());
        public Task<Device?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_items.GetValueOrDefault(deviceId));
        public Task SaveAsync(Device device, CancellationToken cancellationToken = default)
        {
            _items[device.DeviceId] = device;
            SaveCount++;
            return Task.CompletedTask;
        }
        public Task<bool> DeleteAsync(string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_items.Remove(deviceId));
    }

    internal sealed class FakeApkInspector(Result<ApkArtifact> result) : IApkInspector
    {
        public Task<Result<ApkArtifact>> InspectAsync(string apkPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    internal sealed class FakeCompanionBridge(ApprovalOutcome outcome) : ICompanionBridge
    {
        public bool CompletionReported { get; private set; }

        public Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken cancellationToken = default) =>
            Task.FromResult<ICompanionBridgeSession>(new FakeSession(this, outcome));

        private sealed class FakeSession(FakeCompanionBridge owner, ApprovalOutcome outcome) : ICompanionBridgeSession
        {
            public string RequestId => "req-1";
            public Task<InstallApprovalResult> RequestAndAwaitApprovalAsync(InstallApprovalRequest request, TimeSpan timeout, CancellationToken cancellationToken = default) =>
                Task.FromResult(new InstallApprovalResult(outcome, RequestId));
            public Task ReportCompletionAsync(InstallCompletionNotification notification, CancellationToken cancellationToken = default)
            {
                owner.CompletionReported = true;
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    internal sealed class FakeAdbGateway : IAdbGateway
    {
        public string ExecutablePath => "adb";
        public string? AdbVersion { get; set; } = "Android Debug Bridge version 1.0.41";
        public List<AdbDeviceSnapshot> Devices { get; set; } = [];
        public List<MdnsServiceSnapshot> MdnsServices { get; set; } = [];
        public Func<IReadOnlyList<AdbDeviceSnapshot>>? ListDevicesHandler { get; set; }
        public Func<IReadOnlyList<MdnsServiceSnapshot>>? ListMdnsHandler { get; set; }
        public Func<string, AdbOperationResult>? ConnectResultFactory { get; set; }
        public AdbOperationResult LaunchAppResult { get; set; } = new(0, "Events injected: 1", "");
        public List<string> ConnectedEndpoints { get; } = [];
        public bool CompanionInstalled { get; set; }
        public bool InstallCalled { get; private set; }
        public bool LaunchCalled { get; private set; }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AdbVersion);
        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ListDevicesHandler is not null ? ListDevicesHandler() : (IReadOnlyList<AdbDeviceSnapshot>)Devices);
        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ListMdnsHandler is not null ? ListMdnsHandler() : (IReadOnlyList<MdnsServiceSnapshot>)MdnsServices);
        public Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Successfully paired", ""));
        public Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default)
        {
            ConnectedEndpoints.Add(endpoint);
            return Task.FromResult(ConnectResultFactory is not null
                ? ConnectResultFactory(endpoint)
                : new AdbOperationResult(0, $"connected to {endpoint}", ""));
        }
        public Task<string?> GetPropAsync(string target, string propertyName, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
        public Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken cancellationToken = default) =>
            Task.FromResult(CompanionInstalled);
        public Task<AdbOperationResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken cancellationToken = default)
        {
            InstallCalled = true;
            return Task.FromResult(new AdbOperationResult(0, "Success", ""));
        }
        public Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken cancellationToken = default) =>
            Task.FromResult(55123);
        public Task RemoveForwardAsync(string target, int localPort, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Starting: Intent", ""));
        public Task<AdbOperationResult> LaunchAppAsync(string target, string packageName, CancellationToken cancellationToken = default)
        {
            LaunchCalled = true;
            return Task.FromResult(LaunchAppResult);
        }
    }
}
