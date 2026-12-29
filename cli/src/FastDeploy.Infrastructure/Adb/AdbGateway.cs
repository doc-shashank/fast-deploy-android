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

    public Task<AdbOperationResult> EnableTcpIpAsync(string target, int port, CancellationToken cancellationToken = default) =>
        RunAsync(["-s", target, "tcpip", port.ToString()], cancellationToken, TimeSpan.FromSeconds(15));

    public async Task<IReadOnlyList<string>> GetDeviceIpAddressesAsync(string target, CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["-s", target, "shell", "ip", "-f", "inet", "addr", "show"], cancellationToken, TimeSpan.FromSeconds(10));
        return res.IsSuccess ? ParseDeviceIpAddresses(res.StdOut) : [];
    }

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

    public Task<AdbOperationResult> UninstallPackageAsync(
        string target,
        string packageName,
        bool keepData,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "-s", target, "uninstall" };
        if (keepData) args.Add("-k");
        args.Add(packageName);
        return RunAsync(args, cancellationToken, TimeSpan.FromMinutes(1));
    }

    public async Task<int?> GetProcessIdAsync(
        string target,
        string packageName,
        CancellationToken cancellationToken = default)
    {
        var res = await RunAsync(["-s", target, "shell", "pidof", "-s", packageName], cancellationToken, TimeSpan.FromSeconds(5));
        if (!res.IsSuccess) return null;
        return int.TryParse(res.StdOut.Trim(), out var pid) && pid > 0 ? pid : null;
    }

    public Task<AdbOperationResult> ClearLogcatAsync(
        string target,
        CancellationToken cancellationToken = default) =>
        RunAsync(["-s", target, "logcat", "-c"], cancellationToken, TimeSpan.FromSeconds(10));

    public Task<AdbOperationResult> GetLogcatSnapshotAsync(
        string target,
        LogcatAdbFilter filter,
        int maxLines,
        CancellationToken cancellationToken = default)
    {
        var args = BuildLogcatArgs(target, filter, dump: true, maxLines: maxLines);
        return RunAsync(args, cancellationToken, TimeSpan.FromSeconds(30));
    }

    public async Task<int> StreamLogcatAsync(
        string target,
        LogcatAdbFilter filter,
        Action<string> onLine,
        CancellationToken cancellationToken = default)
    {
        var args = BuildLogcatArgs(target, filter, dump: false, maxLines: null);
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
        if (!process.Start())
            return -1;

        var drainErrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
                if (line is null)
                    break;
                onLine(line);
            }

            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            return 0;
        }
        finally
        {
            try { await drainErrTask; } catch { /* best effort */ }
        }
    }

    internal static List<string> BuildLogcatArgs(string target, LogcatAdbFilter filter, bool dump, int? maxLines)
    {
        var args = new List<string> { "-s", target, "logcat", "-v", "time" };
        if (dump)
        {
            args.Add("-d");
            if (maxLines.HasValue)
            {
                args.Add("-t");
                args.Add(maxLines.Value.ToString());
            }
        }
        if (filter.Pid.HasValue)
        {
            args.Add($"--pid={filter.Pid.Value}");
        }

        var level = string.IsNullOrWhiteSpace(filter.MinLevel) ? "V" : filter.MinLevel.Trim().ToUpperInvariant();
        if (filter.Tags is { Count: > 0 })
        {
            foreach (var tag in filter.Tags)
            {
                args.Add($"{tag}:{level}");
            }
            args.Add("*:S");
        }
        else if (!string.IsNullOrWhiteSpace(filter.MinLevel))
        {
            args.Add($"*:{level}");
        }

        return args;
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

    public static IReadOnlyList<string> ParseDeviceIpAddresses(string stdout)
    {
        var candidates = new List<(int Priority, string Ip)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? currentInterface = null;

        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var ifaceMatch = InterfaceHeaderRegex().Match(rawLine);
            if (ifaceMatch.Success)
            {
                currentInterface = ifaceMatch.Groups[1].Value.Trim();
            }

            var inetMatch = InetAddressRegex().Match(rawLine);
            if (!inetMatch.Success)
                continue;

            var ip = inetMatch.Groups[1].Value.Trim();
            var iface = currentInterface ?? string.Empty;

            if (!IsUsableDeviceIp(ip) || IsIgnoredInterface(iface))
                continue;

            if (seen.Add(ip))
            {
                candidates.Add((GetInterfacePriority(iface, ip), ip));
            }
        }

        return candidates
            .OrderBy(c => c.Priority)
            .Select(c => c.Ip)
            .ToList();
    }

    private static bool IsUsableDeviceIp(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out var parsed) ||
            parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = parsed.GetAddressBytes();
        // Exclude loopback (127.0.0.0/8), unspecified (0.0.0.0), and link-local (169.254.0.0/16).
        if (bytes[0] is 0 or 127)
            return false;
        if (bytes[0] == 169 && bytes[1] == 254)
            return false;

        return true;
    }

    private static bool IsPrivateIpv4(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out var parsed) ||
            parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = parsed.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] is >= 16 and <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }

    private static bool IsIgnoredInterface(string iface)
    {
        if (string.IsNullOrWhiteSpace(iface))
            return false;

        return iface.Equals("lo", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("rmnet", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("r_rmnet", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("v4-rmnet", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("ccmni", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("wwan", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("pdp", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("clat", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("dummy", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("tun", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("tap", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("ppp", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("sit", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("ip6tnl", StringComparison.OrdinalIgnoreCase) ||
               iface.StartsWith("epdg", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetInterfacePriority(string iface, string ip)
    {
        if (iface.StartsWith("wlan", StringComparison.OrdinalIgnoreCase) ||
            iface.StartsWith("ap", StringComparison.OrdinalIgnoreCase) ||
            iface.StartsWith("swlan", StringComparison.OrdinalIgnoreCase) ||
            iface.StartsWith("softap", StringComparison.OrdinalIgnoreCase) ||
            iface.StartsWith("p2p", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return IsPrivateIpv4(ip) ? 1 : 2;
    }

    [GeneratedRegex(@"^\s*\d+:\s+([^:@\s]+)")]
    private static partial Regex InterfaceHeaderRegex();

    [GeneratedRegex(@"\binet\s+(\d{1,3}(?:\.\d{1,3}){3})(?:/\d+)?\b")]
    private static partial Regex InetAddressRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
