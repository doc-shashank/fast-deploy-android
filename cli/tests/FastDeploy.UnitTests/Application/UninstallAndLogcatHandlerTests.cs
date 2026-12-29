using FastDeploy.Application.Ports;
using FastDeploy.Application.UseCases.Deployments;
using FastDeploy.Application.UseCases.Diagnostics;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;
using Xunit;

namespace FastDeploy.UnitTests.Application;

public sealed class UninstallAndLogcatHandlerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Uninstall_SelfPackage_ReturnsValidationError()
    {
        var (handler, _, _) = CreateUninstallHarness();

        var res = await handler.HandleAsync(new UninstallAppCommand("pixel7", CompanionConstants.PackageId));

        Assert.False(res.IsSuccess);
        Assert.Equal("Uninstall.SelfForbidden", res.Error!.Code);
        Assert.Equal(ErrorType.Validation, res.Error.Type);
    }

    [Fact]
    public async Task Uninstall_PackageNotInstalled_ReturnsNotFound()
    {
        var (handler, adb, _) = CreateUninstallHarness();
        adb.InstalledPackages.Remove("com.example.app");

        var res = await handler.HandleAsync(new UninstallAppCommand("pixel7", "com.example.app"));

        Assert.False(res.IsSuccess);
        Assert.Equal("Uninstall.PackageNotInstalled", res.Error!.Code);
        Assert.Equal(ErrorType.NotFound, res.Error.Type);
    }

    [Fact]
    public async Task Uninstall_DeniedByUser_ReturnsForbiddenWithoutCallingAdbUninstall()
    {
        var (handler, adb, bridge) = CreateUninstallHarness();
        bridge.UninstallResult = new InstallApprovalResult(ApprovalOutcome.Denied, "req-1");

        var res = await handler.HandleAsync(new UninstallAppCommand("pixel7", "com.example.app"));

        Assert.False(res.IsSuccess);
        Assert.Equal("Uninstall.RejectedByUser", res.Error!.Code);
        Assert.Equal(ErrorType.Forbidden, res.Error.Type);
        Assert.Null(adb.LastUninstalledPackage);
    }

    [Fact]
    public async Task Uninstall_AutoApprovedWithKeepData_CallsAdbAndReportsCompletion()
    {
        var (handler, adb, bridge) = CreateUninstallHarness();
        bridge.UninstallResult = new InstallApprovalResult(ApprovalOutcome.Approved, "req-1", AutoApproved: true);

        var res = await handler.HandleAsync(new UninstallAppCommand("pixel7", "com.example.app", KeepData: true));

        Assert.True(res.IsSuccess);
        Assert.True(res.Value.AutoApproved);
        Assert.True(res.Value.KeepData);
        Assert.Equal("com.example.app", adb.LastUninstalledPackage);
        Assert.True(adb.LastKeepData);
        Assert.True(bridge.CompletionReported);
    }

    [Fact]
    public async Task Logcat_InvalidLevel_ReturnsValidationError()
    {
        var (handler, _, _) = CreateLogcatHarness();

        var res = await handler.GetSnapshotAsync(new GetLogcatCommand("pixel7", MinLevel: "Z"));

        Assert.False(res.IsSuccess);
        Assert.Equal("Logcat.InvalidLevel", res.Error!.Code);
        Assert.Equal(ErrorType.Validation, res.Error.Type);
    }

    [Fact]
    public async Task Logcat_DeniedByUser_ReturnsForbidden()
    {
        var (handler, _, bridge) = CreateLogcatHarness();
        bridge.LogcatResult = new InstallApprovalResult(ApprovalOutcome.Denied, "req-1");

        var res = await handler.GetSnapshotAsync(new GetLogcatCommand("pixel7"));

        Assert.False(res.IsSuccess);
        Assert.Equal("Logcat.RejectedByUser", res.Error!.Code);
        Assert.Equal(ErrorType.Forbidden, res.Error.Type);
    }

    [Fact]
    public async Task Logcat_AutoApprovedSnapshot_ClearsResolvesPidAndReturnsLines()
    {
        var (handler, adb, _) = CreateLogcatHarness();
        adb.PidForPackage = 4321;
        adb.SnapshotOutput = "line-1\nline-2\n";

        var res = await handler.GetSnapshotAsync(new GetLogcatCommand(
            DeviceId: "pixel7",
            PackageName: "com.example.app",
            MinLevel: "W",
            ClearFirst: true,
            Lines: 50));

        Assert.True(res.IsSuccess);
        Assert.True(adb.ClearedLogcat);
        Assert.Equal(4321, res.Value.Pid);
        Assert.Equal(["line-1", "line-2"], res.Value.Lines);
        Assert.True(res.Value.AutoApproved);
    }

    private static (UninstallAppHandler, FakeAdb, FakeBridge) CreateUninstallHarness()
    {
        var repo = new InMemoryRepo();
        repo.Seed(Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", FixedNow).Value);
        var adb = new FakeAdb();
        var bridge = new FakeBridge();
        var handler = new UninstallAppHandler(repo, adb, bridge, new FakeHostEnv(), new FixedTimeProvider(FixedNow));
        return (handler, adb, bridge);
    }

    private static (GetLogcatHandler, FakeAdb, FakeBridge) CreateLogcatHarness()
    {
        var repo = new InMemoryRepo();
        repo.Seed(Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", FixedNow).Value);
        var adb = new FakeAdb();
        var bridge = new FakeBridge();
        var handler = new GetLogcatHandler(repo, adb, bridge, new FakeHostEnv(), new FixedTimeProvider(FixedNow));
        return (handler, adb, bridge);
    }

    private sealed class InMemoryRepo : IDeviceRepository
    {
        private readonly Dictionary<string, Device> _store = new(StringComparer.OrdinalIgnoreCase);
        public string StorageLocation => "memory";
        public void Seed(Device d) => _store[d.DeviceId] = d;
        public Task<Device?> GetByIdAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue(deviceId, out var d) ? d : null);
        public Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Device>>(_store.Values.ToList());
        public Task SaveAsync(Device device, CancellationToken ct = default) { _store[device.DeviceId] = device; return Task.CompletedTask; }
        public Task<bool> DeleteAsync(string deviceId, CancellationToken ct = default) => Task.FromResult(_store.Remove(deviceId));
    }

    private sealed class FakeAdb : IAdbGateway
    {
        public string ExecutablePath => "adb";
        public HashSet<string> InstalledPackages { get; } = [CompanionConstants.PackageId, "com.example.app"];
        public string? LastUninstalledPackage { get; private set; }
        public bool LastKeepData { get; private set; }
        public bool ClearedLogcat { get; private set; }
        public int? PidForPackage { get; set; }
        public string SnapshotOutput { get; set; } = string.Empty;

        public Task<string?> GetVersionAsync(CancellationToken ct = default) => Task.FromResult<string?>("35.0.0");
        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AdbDeviceSnapshot>>([new("192.168.1.42:5555", "device", "Pixel_7", "panther")]);
        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>([]);
        public Task<AdbOperationResult> PairAsync(string e, string c, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "Successfully paired", ""));
        public Task<AdbOperationResult> ConnectAsync(string e, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "connected", ""));
        public Task<string?> GetPropAsync(string t, string p, CancellationToken ct = default) => Task.FromResult<string?>("SER1");
        public Task<bool> IsPackageInstalledAsync(string t, string pkg, CancellationToken ct = default) =>
            Task.FromResult(InstalledPackages.Contains(pkg));
        public Task<AdbOperationResult> InstallApkAsync(string t, string a, bool d, bool g, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "Success", ""));
        public Task<AdbOperationResult> UninstallPackageAsync(string t, string pkg, bool keepData, CancellationToken ct = default)
        {
            LastUninstalledPackage = pkg;
            LastKeepData = keepData;
            return Task.FromResult(new AdbOperationResult(0, "Success", ""));
        }
        public Task<int?> GetProcessIdAsync(string t, string pkg, CancellationToken ct = default) =>
            Task.FromResult(PidForPackage);
        public Task<AdbOperationResult> ClearLogcatAsync(string t, CancellationToken ct = default)
        {
            ClearedLogcat = true;
            return Task.FromResult(new AdbOperationResult(0, "", ""));
        }
        public Task<AdbOperationResult> GetLogcatSnapshotAsync(string t, LogcatAdbFilter f, int maxLines, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, SnapshotOutput, ""));
        public Task<int> StreamLogcatAsync(string t, LogcatAdbFilter f, Action<string> onLine, CancellationToken ct = default)
        {
            onLine("streamed-1");
            return Task.FromResult(0);
        }
        public Task<int> ForwardToDevicePortAsync(string t, int p, CancellationToken ct = default) => Task.FromResult(50000);
        public Task RemoveForwardAsync(string t, int p, CancellationToken ct = default) => Task.CompletedTask;
        public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string t, string a, string tok, string r, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "Starting", ""));
        public Task<AdbOperationResult> LaunchAppAsync(string t, string pkg, CancellationToken ct = default) =>
            Task.FromResult(new AdbOperationResult(0, "Events injected: 1", ""));
    }

    private sealed class FakeBridge : ICompanionBridge
    {
        public InstallApprovalResult UninstallResult { get; set; } = new(ApprovalOutcome.Approved, "req-1");
        public InstallApprovalResult LogcatResult { get; set; } = new(ApprovalOutcome.Approved, "req-1", AutoApproved: true);
        public bool CompletionReported { get; private set; }

        public Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken ct = default) =>
            Task.FromResult<ICompanionBridgeSession>(new Session(this));

        private sealed class Session(FakeBridge owner) : ICompanionBridgeSession
        {
            public string RequestId => "req-1";
            public Task<InstallApprovalResult> RequestAndAwaitApprovalAsync(InstallApprovalRequest r, TimeSpan t, CancellationToken ct = default) =>
                Task.FromResult(new InstallApprovalResult(ApprovalOutcome.Approved, RequestId));
            public Task<InstallApprovalResult> RequestAndAwaitUninstallApprovalAsync(UninstallApprovalRequest r, TimeSpan t, CancellationToken ct = default) =>
                Task.FromResult(owner.UninstallResult);
            public Task<InstallApprovalResult> RequestAndAwaitLogcatApprovalAsync(LogcatApprovalRequest r, TimeSpan t, CancellationToken ct = default) =>
                Task.FromResult(owner.LogcatResult);
            public Task ReportCompletionAsync(InstallCompletionNotification n, CancellationToken ct = default)
            {
                owner.CompletionReported = true;
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeHostEnv : IHostEnvironmentInfo
    {
        public string MachineName => "TEST-PC";
        public string RuntimeDescription => ".NET 10";
        public string CliVersion => "0.0.3";
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
