using System.CommandLine;
using System.Text.Json;
using FastDeploy.Application;
using FastDeploy.Application.Ports;
using FastDeploy.Cli;
using FastDeploy.Cli.Abstractions;
using FastDeploy.Cli.Commands;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FastDeploy.CliTests;

public sealed class CleanCliInvocationTests
{
    [Fact]
    public async Task NoArgs_DisplaysHelpToStdoutAndReturnsZero()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync([]);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("device", stdout);
        Assert.Contains("deploy", stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task DeviceList_JsonMode_WritesStructuredJsonToStdoutOnly()
    {
        var device = Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", DateTimeOffset.UtcNow).Value;
        var (exitCode, stdout, stderr) = await InvokeAsync(["device", "list", "--json"], seedDevices: [device]);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("\"deviceId\": \"pixel7\"", stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task DeviceRemove_MissingDevice_ReturnsExitCode3AndWritesToStderrOnly()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync(["device", "remove", "ghost", "--json"]);

        Assert.Equal(ExitCodes.NotFound, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("Device.NotFound", stderr);
    }

    [Fact]
    public async Task Deploy_DeniedByUser_ReturnsExitCode5AndWritesErrorToStderr()
    {
        var device = Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", DateTimeOffset.UtcNow).Value;
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["deploy", "--device", "pixel7", "--app", "sample.apk", "--json"],
            seedDevices: [device],
            approvalOutcome: ApprovalOutcome.Denied);

        Assert.Equal(ExitCodes.Unauthorized, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("Deploy.RejectedByUser", stderr);
    }

    [Fact]
    public async Task Deploy_SilentFlag_SuppressesPlainOutputOnSuccess()
    {
        var device = Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", DateTimeOffset.UtcNow).Value;
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["deploy", "--device", "pixel7", "--app", "sample.apk", "--silent"],
            seedDevices: [device],
            approvalOutcome: ApprovalOutcome.Approved);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Empty(stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task Doctor_WhenAdbUnavailable_JsonMode_EmitsDiagnosticsAndReturnsExitCode1()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync(["doctor", "--json"], adbAvailable: false);

        Assert.Equal(ExitCodes.GeneralError, exitCode);
        var jsonText = !string.IsNullOrWhiteSpace(stdout) ? stdout : stderr;
        Assert.False(string.IsNullOrWhiteSpace(jsonText));

        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("report", out var report), $"Expected 'report' in doctor JSON output: {jsonText}");
        Assert.False(report.GetProperty("adbAvailable").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("cliVersion").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("registryPath").GetString()));
        Assert.Equal("Adb.Unavailable", root.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task RootCommand_UsesInjectedHostCliVersionInsteadOfHardcoded001()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync([], cliVersion: "0.2.5");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("v0.2.5", stdout);
        Assert.DoesNotContain("v0.0.1", stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task Register_QrMode_JsonMode_KeepsStdoutPureJson()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["device", "register", "pixel7", "--qr", "--json"]);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Empty(stderr);
        Assert.DoesNotContain("TERMINAL-QR-ART", stdout);
        Assert.DoesNotContain("http://127.0.0.1:", stdout);

        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal("registered", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("pixel7", doc.RootElement.GetProperty("device").GetProperty("deviceId").GetString());
    }

    [Fact]
    public async Task Register_QrMode_PlainMode_PrintsTerminalQrAndUrl()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["device", "register", "pixel7", "--qr"]);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Empty(stderr);
        Assert.Contains("TERMINAL-QR-ART", stdout);
        Assert.Contains("http://127.0.0.1:59999/", stdout);
        Assert.Contains("Registered device 'pixel7'", stdout);
    }

    [Fact]
    public async Task Uninstall_JsonMode_ReturnsStructuredSuccess()
    {
        var device = Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", DateTimeOffset.UtcNow).Value;
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["uninstall", "--device", "pixel7", "--package", "com.example.app", "--keep-data", "--json"],
            seedDevices: [device],
            approvalOutcome: ApprovalOutcome.Approved);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Empty(stderr);
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal("uninstalled", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("com.example.app", doc.RootElement.GetProperty("packageName").GetString());
        Assert.True(doc.RootElement.GetProperty("keepData").GetBoolean());
    }

    [Fact]
    public async Task Uninstall_SelfPackage_ReturnsExitCode2()
    {
        var device = Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", DateTimeOffset.UtcNow).Value;
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["uninstall", "--device", "pixel7", "--package", CompanionConstants.PackageId, "--json"],
            seedDevices: [device]);

        Assert.Equal(ExitCodes.ValidationError, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("Uninstall.SelfForbidden", stderr);
    }

    [Fact]
    public async Task Logcat_JsonMode_DefaultsToBoundedSnapshot()
    {
        var device = Device.Register("pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", DateTimeOffset.UtcNow).Value;
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["logcat", "--device", "pixel7", "--package", "com.example.app", "--json"],
            seedDevices: [device]);

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Empty(stderr);
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("lineCount").GetInt32());
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> InvokeAsync(
        string[] args,
        Device[]? seedDevices = null,
        ApprovalOutcome approvalOutcome = ApprovalOutcome.Approved,
        bool adbAvailable = true,
        string cliVersion = "0.0.1")
    {
        var console = new FakeCliConsole();
        var services = new ServiceCollection();
        services.AddSingleton<ICliConsole>(console);
        services.AddApplication();
        services.AddCli();

        var qrServer = new StubQrPairingServer();
        services.AddSingleton<IDeviceRepository>(new InMemoryDeviceRepo(seedDevices ?? []));
        services.AddSingleton<IAdbGateway>(new StubAdbGateway(adbAvailable, () => qrServer.LastServiceName));
        services.AddSingleton<IApkInspector>(new StubApkInspector());
        services.AddSingleton<ICompanionBridge>(new StubBridge(approvalOutcome));
        services.AddSingleton<ICompanionApkLocator>(new StubApkLocator());
        services.AddSingleton<IHostEnvironmentInfo>(new StubHostEnv(cliVersion));
        services.AddSingleton<IQrPairingServer>(qrServer);

        await using var sp = services.BuildServiceProvider();
        var root = CommandTreeBuilder.Build(sp);
        var config = new InvocationConfiguration { Output = console.Out, Error = console.Error };
        var code = await root.Parse(args).InvokeAsync(config);

        return (code, console.OutText, console.ErrorText);
    }

    private sealed class FakeCliConsole : ICliConsole
    {
        private readonly StringWriter _out = new();
        private readonly StringWriter _err = new();
        public TextWriter Out => _out;
        public TextWriter Error => _err;
        public string OutText => _out.ToString();
        public string ErrorText => _err.ToString();
    }

    private sealed class InMemoryDeviceRepo(params Device[] seed) : IDeviceRepository
    {
        private readonly Dictionary<string, Device> _map = seed.ToDictionary(d => d.DeviceId, StringComparer.OrdinalIgnoreCase);
        public string StorageLocation => "memory://devices.json";
        public Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Device>>(_map.Values.ToList());
        public Task<Device?> GetByIdAsync(string id, CancellationToken ct = default) => Task.FromResult(_map.GetValueOrDefault(id));
        public Task SaveAsync(Device device, CancellationToken ct = default) { _map[device.DeviceId] = device; return Task.CompletedTask; }
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(_map.Remove(id));
    }

    private sealed class StubAdbGateway(bool adbAvailable = true, Func<string?>? expectedQrService = null) : IAdbGateway
    {
        private bool _paired;
        public string ExecutablePath => "adb";
        public Task<string?> GetVersionAsync(CancellationToken ct = default) => Task.FromResult<string?>(adbAvailable ? "1.0.41" : null);
        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AdbDeviceSnapshot>>([new("192.168.1.42:5555", "device", "Pixel_7", "panther")]);
        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken ct = default)
        {
            var svc = expectedQrService?.Invoke();
            if (svc is not null)
            {
                if (!_paired)
                {
                    return Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>(
                        [new MdnsServiceSnapshot(svc, "_adb-tls-pairing._tcp", "192.168.1.42:41987")]);
                }

                return Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>(
                    [new MdnsServiceSnapshot("adb-SER1", "_adb-tls-connect._tcp", "192.168.1.42:37000")]);
            }

            return Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>([]);
        }
        public Task<AdbOperationResult> PairAsync(string e, string c, CancellationToken ct = default)
        {
            _paired = true;
            return Task.FromResult(new AdbOperationResult(0, "Successfully paired", ""));
        }
        public Task<AdbOperationResult> ConnectAsync(string e, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "connected", ""));
        public Task<string?> GetPropAsync(string t, string p, CancellationToken ct = default) => Task.FromResult<string?>("SER1");
        public Task<bool> IsPackageInstalledAsync(string t, string p, CancellationToken ct = default) => Task.FromResult(true);
        public Task<AdbOperationResult> InstallApkAsync(string t, string a, bool d, bool g, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "Success", ""));
        public Task<AdbOperationResult> UninstallPackageAsync(string t, string p, bool k, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "Success", ""));
        public Task<int?> GetProcessIdAsync(string t, string p, CancellationToken ct = default) => Task.FromResult<int?>(9001);
        public Task<AdbOperationResult> ClearLogcatAsync(string t, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "", ""));
        public Task<AdbOperationResult> GetLogcatSnapshotAsync(string t, LogcatAdbFilter f, int m, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "log-1\nlog-2\n", ""));
        public Task<int> StreamLogcatAsync(string t, LogcatAdbFilter f, Action<string> onLine, CancellationToken ct = default) { onLine("live-1"); return Task.FromResult(0); }
        public Task<int> ForwardToDevicePortAsync(string t, int p, CancellationToken ct = default) => Task.FromResult(55000);
        public Task RemoveForwardAsync(string t, int p, CancellationToken ct = default) => Task.CompletedTask;
        public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string t, string a, string s, string r, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "Starting", ""));
        public Task<AdbOperationResult> LaunchAppAsync(string t, string p, CancellationToken ct = default) => Task.FromResult(new AdbOperationResult(0, "ok", ""));
    }

    private sealed class StubApkInspector : IApkInspector
    {
        public Task<Result<ApkArtifact>> InspectAsync(string apkPath, CancellationToken ct = default) =>
            Task.FromResult(ApkArtifact.Create(apkPath, "com.example.app", "Demo", "1.0.0", 1, 2048, new string('b', 64)));
    }

    private sealed class StubBridge(ApprovalOutcome outcome) : ICompanionBridge
    {
        public Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken ct = default) =>
            Task.FromResult<ICompanionBridgeSession>(new Session(outcome));

        private sealed class Session(ApprovalOutcome outcome) : ICompanionBridgeSession
        {
            public string RequestId => "req-test";
            public Task<InstallApprovalResult> RequestAndAwaitApprovalAsync(InstallApprovalRequest r, TimeSpan t, CancellationToken ct = default) =>
                Task.FromResult(new InstallApprovalResult(outcome, RequestId));
            public Task<InstallApprovalResult> RequestAndAwaitUninstallApprovalAsync(UninstallApprovalRequest r, TimeSpan t, CancellationToken ct = default) =>
                Task.FromResult(new InstallApprovalResult(outcome, RequestId));
            public Task<InstallApprovalResult> RequestAndAwaitLogcatApprovalAsync(LogcatApprovalRequest r, TimeSpan t, CancellationToken ct = default) =>
                Task.FromResult(new InstallApprovalResult(outcome, RequestId, AutoApproved: outcome == ApprovalOutcome.Approved));
            public Task ReportCompletionAsync(InstallCompletionNotification n, CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class StubApkLocator : ICompanionApkLocator { public string? ResolveApkPath(string? p = null) => null; }
    private sealed class StubHostEnv(string cliVersion = "0.0.1") : IHostEnvironmentInfo
    {
        public string MachineName => "CLI-TEST-HOST";
        public string RuntimeDescription => ".NET 10.0";
        public string CliVersion => cliVersion;
    }

    private sealed class StubQrPairingServer : IQrPairingServer
    {
        public string? LastServiceName { get; private set; }

        public Task<IQrPairingSession> StartAsync(
            string deviceId,
            QrPairingPayload payload,
            TimeSpan timeout,
            bool openBrowser,
            CancellationToken cancellationToken = default)
        {
            LastServiceName = payload.ServiceName;
            return Task.FromResult<IQrPairingSession>(new Session());
        }

        private sealed class Session : IQrPairingSession
        {
            public Uri LocalUrl { get; } = new("http://127.0.0.1:59999/");
            public string TerminalQr => "TERMINAL-QR-ART";
            public void UpdateStatus(QrPairingStage stage, string message) { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
