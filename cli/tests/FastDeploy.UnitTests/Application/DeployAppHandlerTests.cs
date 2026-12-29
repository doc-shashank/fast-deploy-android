using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Deployments;
using FastDeploy.Application.UseCases.Devices;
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
        public List<AdbDeviceSnapshot> Devices { get; set; } = [];
        public List<MdnsServiceSnapshot> MdnsServices { get; set; } = [];
        public bool CompanionInstalled { get; set; }
        public bool InstallCalled { get; private set; }
        public bool LaunchCalled { get; private set; }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("Android Debug Bridge version 1.0.41");
        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AdbDeviceSnapshot>>(Devices);
        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>(MdnsServices);
        public Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, "Successfully paired", ""));
        public Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdbOperationResult(0, $"connected to {endpoint}", ""));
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
            return Task.FromResult(new AdbOperationResult(0, "Events injected: 1", ""));
        }
    }
}
