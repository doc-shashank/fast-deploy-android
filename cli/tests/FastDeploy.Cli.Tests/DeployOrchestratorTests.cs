using FastDeploy.Cli.Models;
using FastDeploy.Cli.Services;
using Xunit;

namespace FastDeploy.Cli.Tests;

public sealed class DeployOrchestratorTests
{
    private static readonly ApkMetadata SampleApk = new(
        FilePath: "C:\\tmp\\app.apk",
        PackageName: "com.example.app",
        AppLabel: "Example App",
        VersionName: "1.0.0",
        VersionCode: 10,
        FileSizeBytes: 1024 * 1024,
        Sha256: new string('a', 64));

    private static readonly DeviceRecord SampleDevice = new(
        DeviceId: "pixel7",
        Serial: "SER123",
        MdnsServiceName: "adb-SER123-xyz",
        LastEndpoint: "192.168.1.42:37000",
        Model: "Pixel 7",
        RegisteredAtUtc: DateTimeOffset.UtcNow,
        LastSeenAtUtc: DateTimeOffset.UtcNow);

    [Fact]
    public async Task DeployAsync_Approved_InstallsViaAdbAndReportsCompletion()
    {
        var registry = new InMemoryRegistry(SampleDevice);
        var adb = new FakeAdbRunner
        {
            Devices = [new AdbDeviceInfo("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Approved);
        var orchestrator = new DeployOrchestrator(registry, adb, new FakeApkInspector(SampleApk), bridge);

        var result = await orchestrator.DeployAsync(new DeployOptions("pixel7", SampleApk.FilePath, LaunchAfterInstall: true));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal("installed", result.Status);
        Assert.True(adb.InstallCalled);
        Assert.True(adb.LaunchCalled);
        Assert.True(bridge.CompletionReported);
    }

    [Fact]
    public async Task DeployAsync_Denied_ReturnsExitCode2AndDoesNotInstall()
    {
        var registry = new InMemoryRegistry(SampleDevice);
        var adb = new FakeAdbRunner
        {
            Devices = [new AdbDeviceInfo("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Denied);
        var orchestrator = new DeployOrchestrator(registry, adb, new FakeApkInspector(SampleApk), bridge);

        var result = await orchestrator.DeployAsync(new DeployOptions("pixel7", SampleApk.FilePath));

        Assert.Equal(ExitCodes.RejectedByUser, result.ExitCode);
        Assert.Equal("rejected", result.Status);
        Assert.False(adb.InstallCalled);
    }

    [Fact]
    public async Task DeployAsync_TimedOut_ReturnsExitCode3()
    {
        var registry = new InMemoryRegistry(SampleDevice);
        var adb = new FakeAdbRunner
        {
            Devices = [new AdbDeviceInfo("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.TimedOut);
        var orchestrator = new DeployOrchestrator(registry, adb, new FakeApkInspector(SampleApk), bridge);

        var result = await orchestrator.DeployAsync(new DeployOptions("pixel7", SampleApk.FilePath));

        Assert.Equal(ExitCodes.ApprovalTimeout, result.ExitCode);
        Assert.False(adb.InstallCalled);
    }

    [Fact]
    public async Task DeployAsync_MissingCompanion_ReturnsExitCode7()
    {
        var registry = new InMemoryRegistry(SampleDevice);
        var adb = new FakeAdbRunner
        {
            Devices = [new AdbDeviceInfo("192.168.1.42:37000", "device", "Pixel_7", "panther")],
            CompanionInstalled = false
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Approved);
        var orchestrator = new DeployOrchestrator(registry, adb, new FakeApkInspector(SampleApk), bridge);

        var result = await orchestrator.DeployAsync(new DeployOptions("pixel7", SampleApk.FilePath));

        Assert.Equal(ExitCodes.CompanionMissing, result.ExitCode);
        Assert.False(adb.InstallCalled);
    }

    [Fact]
    public async Task DeployAsync_DiscoversNewPortViaMdnsAndUpdatesRegistry()
    {
        var registry = new InMemoryRegistry(SampleDevice);
        var adb = new FakeAdbRunner
        {
            Devices = [],
            MdnsServices = [new MdnsServiceInfo("adb-SER123-xyz", "_adb-tls-connect._tcp", "192.168.1.42:49999")],
            CompanionInstalled = true
        };
        var bridge = new FakeCompanionBridge(ApprovalOutcome.Approved);
        var orchestrator = new DeployOrchestrator(registry, adb, new FakeApkInspector(SampleApk), bridge);

        var result = await orchestrator.DeployAsync(new DeployOptions("pixel7", SampleApk.FilePath));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal("192.168.1.42:49999", result.ResolvedTarget);
        var updated = await registry.GetAsync("pixel7");
        Assert.Equal("192.168.1.42:49999", updated?.LastEndpoint);
    }

    private sealed class InMemoryRegistry(params DeviceRecord[] seed) : IDeviceRegistry
    {
        private readonly Dictionary<string, DeviceRecord> _items =
            seed.ToDictionary(d => d.DeviceId, StringComparer.OrdinalIgnoreCase);

        public string RegistryPath => "memory://devices.json";
        public Task<IReadOnlyList<DeviceRecord>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeviceRecord>>(_items.Values.ToList());
        public Task<DeviceRecord?> GetAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(_items.GetValueOrDefault(deviceId));
        public Task UpsertAsync(DeviceRecord record, CancellationToken ct = default)
        {
            _items[record.DeviceId] = record;
            return Task.CompletedTask;
        }
        public Task<bool> RemoveAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(_items.Remove(deviceId));
    }

    private sealed class FakeApkInspector(ApkMetadata meta) : IApkInspector
    {
        public Task<ApkMetadata> InspectAsync(string apkPath, CancellationToken ct = default) =>
            Task.FromResult(meta);
    }

    private sealed class FakeCompanionBridge(ApprovalOutcome outcome) : ICompanionBridge
    {
        public bool CompletionReported { get; private set; }

        public Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken ct = default) =>
            Task.FromResult<ICompanionBridgeSession>(new FakeSession(this, outcome));

        private sealed class FakeSession(FakeCompanionBridge owner, ApprovalOutcome outcome) : ICompanionBridgeSession
        {
            public string RequestId => "req-1";
            public Task<ApprovalSessionResult> RequestAndAwaitApprovalAsync(IncomingInstallRequestDto request, TimeSpan timeout, CancellationToken ct = default) =>
                Task.FromResult(new ApprovalSessionResult(outcome, RequestId));
            public Task ReportCompletionAsync(CompleteInstallRequestDto completion, CancellationToken ct = default)
            {
                owner.CompletionReported = true;
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAdbRunner : IAdbRunner
    {
        public string AdbExecutable => "adb";
        public List<AdbDeviceInfo> Devices { get; set; } = [];
        public List<MdnsServiceInfo> MdnsServices { get; set; } = [];
        public bool CompanionInstalled { get; set; }
        public bool InstallCalled { get; private set; }
        public bool LaunchCalled { get; private set; }

        public Task<AdbCommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null) =>
            Task.FromResult(new AdbCommandResult(0, "", ""));
        public Task<string?> GetVersionAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>("Android Debug Bridge version 1.0.41");
        public Task<IReadOnlyList<AdbDeviceInfo>> ListDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AdbDeviceInfo>>(Devices);
        public Task<IReadOnlyList<MdnsServiceInfo>> ListMdnsServicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MdnsServiceInfo>>(MdnsServices);
        public Task<AdbCommandResult> PairAsync(string endpoint, string pairingCode, CancellationToken ct = default) =>
            Task.FromResult(new AdbCommandResult(0, "Successfully paired", ""));
        public Task<AdbCommandResult> ConnectAsync(string endpoint, CancellationToken ct = default) =>
            Task.FromResult(new AdbCommandResult(0, $"connected to {endpoint}", ""));
        public Task<string?> GetPropAsync(string target, string propertyName, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
        public Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken ct = default) =>
            Task.FromResult(CompanionInstalled);
        public Task<AdbCommandResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken ct = default)
        {
            InstallCalled = true;
            return Task.FromResult(new AdbCommandResult(0, "Success", ""));
        }
        public Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken ct = default) =>
            Task.FromResult(55123);
        public Task RemoveForwardAsync(string target, int localPort, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task<AdbCommandResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken ct = default) =>
            Task.FromResult(new AdbCommandResult(0, "Starting: Intent", ""));
        public Task<AdbCommandResult> LaunchAppAsync(string target, string packageName, CancellationToken ct = default)
        {
            LaunchCalled = true;
            return Task.FromResult(new AdbCommandResult(0, "Events injected: 1", ""));
        }
    }
}
