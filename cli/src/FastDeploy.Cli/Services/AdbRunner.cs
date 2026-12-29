using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace FastDeploy.Cli.Services;

public sealed record AdbCommandResult(int ExitCode, string StdOut, string StdErr)
{
    public bool IsSuccess => ExitCode == 0;
    public string CombinedOutput => string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : $"{StdOut}\n{StdErr}".Trim();
}

public sealed record AdbDeviceInfo(
    string TransportId,
    string State,
    string? Model,
    string? DeviceName
);

public sealed record MdnsServiceInfo(
    string ServiceName,
    string ServiceType,
    string Endpoint
);

public interface IAdbRunner
{
    string AdbExecutable { get; }
    Task<AdbCommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<string?> GetVersionAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AdbDeviceInfo>> ListDevicesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MdnsServiceInfo>> ListMdnsServicesAsync(CancellationToken ct = default);
    Task<AdbCommandResult> PairAsync(string endpoint, string pairingCode, CancellationToken ct = default);
    Task<AdbCommandResult> ConnectAsync(string endpoint, CancellationToken ct = default);
    Task<string?> GetPropAsync(string target, string propertyName, CancellationToken ct = default);
    Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken ct = default);
    Task<AdbCommandResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken ct = default);
    Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken ct = default);
    Task RemoveForwardAsync(string target, int localPort, CancellationToken ct = default);
    Task<AdbCommandResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken ct = default);
    Task<AdbCommandResult> LaunchAppAsync(string target, string packageName, CancellationToken ct = default);
}

public sealed partial class AdbRunner : IAdbRunner
{
    public string AdbExecutable { get; }

    public AdbRunner(string? adbPath = null)
    {
        AdbExecutable = string.IsNullOrWhiteSpace(adbPath) ? "adb" : adbPath;
    }

    public async Task<AdbCommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbExecutable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new AdbCommandResult(-1, string.Empty, $"Failed to start '{AdbExecutable}'.");
            }
        }
        catch (Exception ex)
        {
            return new AdbCommandResult(-1, string.Empty, $"Could not execute '{AdbExecutable}': {ex.Message}");
        }

        using var linkedCts = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        if (timeout.HasValue && linkedCts is not null)
        {
            linkedCts.CancelAfter(timeout.Value);
        }

        var token = linkedCts?.Token ?? ct;
        var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        var stderrTask = process.StandardError.ReadToEndAsync(token);

        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best-effort */ }
            throw;
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return new AdbCommandResult(process.ExitCode, stdout, stderr);
    }

    public async Task<string?> GetVersionAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["version"], ct, TimeSpan.FromSeconds(5));
        if (!result.IsSuccess)
        {
            return null;
        }

        var firstLine = result.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        return firstLine?.Trim();
    }

    public async Task<IReadOnlyList<AdbDeviceInfo>> ListDevicesAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["devices", "-l"], ct, TimeSpan.FromSeconds(10));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"adb devices failed: {result.CombinedOutput}");
        }

        return ParseDevicesOutput(result.StdOut);
    }

    public async Task<IReadOnlyList<MdnsServiceInfo>> ListMdnsServicesAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["mdns", "services"], ct, TimeSpan.FromSeconds(10));
        if (!result.IsSuccess)
        {
            return [];
        }

        return ParseMdnsOutput(result.StdOut);
    }

    public Task<AdbCommandResult> PairAsync(string endpoint, string pairingCode, CancellationToken ct = default)
    {
        return RunAsync(["pair", endpoint, pairingCode], ct, TimeSpan.FromSeconds(20));
    }

    public Task<AdbCommandResult> ConnectAsync(string endpoint, CancellationToken ct = default)
    {
        return RunAsync(["connect", endpoint], ct, TimeSpan.FromSeconds(15));
    }

    public async Task<string?> GetPropAsync(string target, string propertyName, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", target, "shell", "getprop", propertyName], ct, TimeSpan.FromSeconds(10));
        if (!result.IsSuccess)
        {
            return null;
        }

        var val = result.StdOut.Trim();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    public async Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", target, "shell", "pm", "list", "packages", packageName], ct, TimeSpan.FromSeconds(10));
        if (!result.IsSuccess)
        {
            return false;
        }

        return result.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(line => string.Equals(line.Trim(), $"package:{packageName}", StringComparison.Ordinal));
    }

    public Task<AdbCommandResult> InstallApkAsync(
        string target,
        string apkPath,
        bool allowDowngrade,
        bool grantPermissions,
        CancellationToken ct = default)
    {
        var args = new List<string> { "-s", target, "install", "-r" };
        if (allowDowngrade)
        {
            args.Add("-d");
        }
        if (grantPermissions)
        {
            args.Add("-g");
        }
        args.Add(apkPath);

        return RunAsync(args, ct, TimeSpan.FromMinutes(3));
    }

    public async Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", target, "forward", "tcp:0", $"tcp:{devicePort}"], ct, TimeSpan.FromSeconds(10));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"adb forward failed: {result.CombinedOutput}");
        }

        var portText = result.StdOut.Trim();
        if (!int.TryParse(portText, out var localPort) || localPort <= 0)
        {
            throw new InvalidOperationException($"Unexpected adb forward output: '{portText}'");
        }

        return localPort;
    }

    public async Task RemoveForwardAsync(string target, int localPort, CancellationToken ct = default)
    {
        await RunAsync(["-s", target, "forward", "--remove", $"tcp:{localPort}"], ct, TimeSpan.FromSeconds(5));
    }

    public Task<AdbCommandResult> LaunchCompanionForConfirmationAsync(
        string target,
        string activityComponent,
        string sessionToken,
        string requestId,
        CancellationToken ct = default)
    {
        return RunAsync(
            [
                "-s", target,
                "shell", "am", "start",
                "-n", activityComponent,
                "--es", "fastdeploy_action", "CONFIRM_INSTALL",
                "--es", "fastdeploy_token", sessionToken,
                "--es", "fastdeploy_request_id", requestId
            ],
            ct,
            TimeSpan.FromSeconds(15));
    }

    public Task<AdbCommandResult> LaunchAppAsync(string target, string packageName, CancellationToken ct = default)
    {
        return RunAsync(
            ["-s", target, "shell", "monkey", "-p", packageName, "-c", "android.intent.category.LAUNCHER", "1"],
            ct,
            TimeSpan.FromSeconds(15));
    }

    public static IReadOnlyList<AdbDeviceInfo> ParseDevicesOutput(string stdout)
    {
        var devices = new List<AdbDeviceInfo>();
        var lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) ||
                line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith('*'))
            {
                continue;
            }

            var parts = WhitespaceRegex().Split(line);
            if (parts.Length < 2)
            {
                continue;
            }

            var transportId = parts[0];
            var state = parts[1];
            string? model = null;
            string? deviceName = null;

            for (var i = 2; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                {
                    model = parts[i]["model:".Length..];
                }
                else if (parts[i].StartsWith("device:", StringComparison.OrdinalIgnoreCase))
                {
                    deviceName = parts[i]["device:".Length..];
                }
            }

            devices.Add(new AdbDeviceInfo(transportId, state, model, deviceName));
        }

        return devices;
    }

    public static IReadOnlyList<MdnsServiceInfo> ParseMdnsOutput(string stdout)
    {
        var services = new List<MdnsServiceInfo>();
        var lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) ||
                line.StartsWith("List of discovered", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = WhitespaceRegex().Split(line);
            if (parts.Length < 3)
            {
                continue;
            }

            services.Add(new MdnsServiceInfo(parts[0], parts[1], parts[2]));
        }

        return services;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
