using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using FastDeploy.Application.Ports;

namespace FastDeploy.Infrastructure.Adb;

public sealed partial class AdbGateway : IAdbGateway
{
    public string ExecutablePath { get; }

    public AdbGateway(string? adbPath = null)
    {
        ExecutablePath = string.IsNullOrWhiteSpace(adbPath) ? "adb" : adbPath;
    }

    public async Task<AdbOperationResult> RunAsync(
        IReadOnlyList<string> args,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new AdbOperationResult(-1, string.Empty, $"Failed to start '{ExecutablePath}'.");
        }
        catch (Exception ex)
        {
            return new AdbOperationResult(-1, string.Empty, $"Could not execute '{ExecutablePath}': {ex.Message}");
        }

        using var linkedCts = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeout.HasValue && linkedCts is not null)
            linkedCts.CancelAfter(timeout.Value);

        var token = linkedCts?.Token ?? cancellationToken;
        var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        var stderrTask = process.StandardError.ReadToEndAsync(token);

        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            if (!cancellationToken.IsCancellationRequested)
                return new AdbOperationResult(-1, string.Empty, $"ADB command timed out after {timeout?.TotalSeconds:0}s.");
            throw;
        }

        return new AdbOperationResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["version"], cancellationToken, TimeSpan.FromSeconds(5));
        if (!res.IsSuccess) return null;
        return res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
    }

    public async Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["devices", "-l"], cancellationToken, TimeSpan.FromSeconds(10));
        if (!res.IsSuccess)
            throw new InvalidOperationException($"adb devices failed: {res.CombinedOutput}");
        return ParseDevicesOutput(res.StdOut);
    }

    public async Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["mdns", "services"], cancellationToken, TimeSpan.FromSeconds(10));
        return res.IsSuccess ? ParseMdnsOutput(res.StdOut) : [];
    }

    public Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default) =>
        RunAsync(["pair", endpoint, pairingCode], cancellationToken, TimeSpan.FromSeconds(20));

    public Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default) =>
        RunAsync(["connect", endpoint], cancellationToken, TimeSpan.FromSeconds(15));

    public async Task<string?> GetPropAsync(string target, string propertyName, CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["-s", target, "shell", "getprop", propertyName], cancellationToken, TimeSpan.FromSeconds(10));
        if (!res.IsSuccess) return null;
        var val = res.StdOut.Trim();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    public async Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["-s", target, "shell", "pm", "list", "packages", packageName], cancellationToken, TimeSpan.FromSeconds(10));
        if (!res.IsSuccess) return false;
        return res.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(line => string.Equals(line.Trim(), $"package:{packageName}", StringComparison.Ordinal));
    }

    public Task<AdbOperationResult> InstallApkAsync(
        string target,
        string apkPath,
        bool allowDowngrade,
        bool grantPermissions,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "-s", target, "install", "-r" };
        if (allowDowngrade) args.Add("-d");
        if (grantPermissions) args.Add("-g");
        args.Add(apkPath);
        return RunAsync(args, cancellationToken, TimeSpan.FromMinutes(3));
    }

    public async Task<IReadOnlyList<AdbForwardSnapshot>> ListForwardsAsync(string target, CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["-s", target, "forward", "--list"], cancellationToken, TimeSpan.FromSeconds(5));
        return res.IsSuccess ? ParseForwardsOutput(res.StdOut) : [];
    }

    public async Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["-s", target, "forward", "tcp:0", $"tcp:{devicePort}"], cancellationToken, TimeSpan.FromSeconds(10));
        if (!res.IsSuccess)
            throw new InvalidOperationException($"adb forward failed: {res.CombinedOutput}");

        var portText = res.StdOut.Trim();
        if (!int.TryParse(portText, out var localPort) || localPort <= 0)
            throw new InvalidOperationException($"Unexpected adb forward output: '{portText}'");

        return localPort;
    }

    public async Task RemoveForwardAsync(string target, int localPort, CancellationToken cancellationToken = default)
    {
        await RunAsync(["-s", target, "forward", "--remove", $"tcp:{localPort}"], cancellationToken, TimeSpan.FromSeconds(5));
    }

    public static IReadOnlyList<string> BuildLaunchCompanionArgs(
        string target,
        string activityComponent,
        string sessionToken,
        string requestId) =>
    [
        "-s", target,
        "shell", "am", "start", "-W",
        "-n", activityComponent,
        "--es", "fastdeploy_action", "CONFIRM_INSTALL",
        "--es", "fastdeploy_token", sessionToken,
        "--es", "fastdeploy_request_id", requestId
    ];

    public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(
        string target,
        string activityComponent,
        string sessionToken,
        string requestId,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(
            BuildLaunchCompanionArgs(target, activityComponent, sessionToken, requestId),
            cancellationToken,
            TimeSpan.FromSeconds(15));
    }

    public Task<AdbOperationResult> LaunchAppAsync(string target, string packageName, CancellationToken cancellationToken = default) =>
        RunAsync(["-s", target, "shell", "monkey", "-p", packageName, "-c", "android.intent.category.LAUNCHER", "1"], cancellationToken, TimeSpan.FromSeconds(15));

    public static IReadOnlyList<AdbDeviceSnapshot> ParseDevicesOutput(string stdout)
    {
        var devices = new List<AdbDeviceSnapshot>();
        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) ||
                line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith('*'))
                continue;

            var parts = WhitespaceRegex().Split(line);
            if (parts.Length < 2) continue;

            string? model = null;
            string? deviceName = null;
            for (var i = 2; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                    model = parts[i]["model:".Length..];
                else if (parts[i].StartsWith("device:", StringComparison.OrdinalIgnoreCase))
                    deviceName = parts[i]["device:".Length..];
            }

            devices.Add(new AdbDeviceSnapshot(parts[0], parts[1], model, deviceName));
        }
        return devices;
    }

    public static IReadOnlyList<MdnsServiceSnapshot> ParseMdnsOutput(string stdout)
    {
        var services = new List<MdnsServiceSnapshot>();
        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) ||
                line.StartsWith("List of discovered", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = WhitespaceRegex().Split(line);
            if (parts.Length < 3) continue;
            services.Add(new MdnsServiceSnapshot(parts[0], parts[1], parts[2]));
        }
        return services;
    }

    public static IReadOnlyList<AdbForwardSnapshot> ParseForwardsOutput(string stdout)
    {
        var forwards = new List<AdbForwardSnapshot>();
        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var parts = WhitespaceRegex().Split(line);
            if (parts.Length < 3) continue;
            forwards.Add(new AdbForwardSnapshot(parts[0], parts[1], parts[2]));
        }
        return forwards;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
