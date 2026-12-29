using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FastDeploy.Application.Ports;
using FastDeploy.Domain.Deployments;
using FastDeploy.Infrastructure.Bridge;
using Xunit;

namespace FastDeploy.UnitTests.Infrastructure;

public sealed class CompanionBridgeTests
{
    [Fact]
    public async Task RequestAndAwaitApproval_SendsExplicitContentLengthWithoutChunkedTransfer()
    {
        var captured = new ConcurrentBag<CapturedHttpRequest>();

        await using var server = new RawLoopbackHttpServer(req =>
        {
            captured.Add(req);

            if (req.Method == "GET" && req.Path == "/health")
                return (200, "OK", """{"status":"ok","version":"0.0.1"}""");

            if (req.Method == "POST" && req.Path == "/v1/requests")
                return (202, "Accepted", """{"requestId":"req-1","status":"pending"}""");

            if (req.Method == "GET" && req.Path.StartsWith("/v1/requests/", StringComparison.Ordinal) && req.Path.EndsWith("/status", StringComparison.Ordinal))
                return (200, "OK", """{"requestId":"req-1","status":"approved"}""");

            if (req.Method == "POST" && req.Path.StartsWith("/v1/requests/", StringComparison.Ordinal) && req.Path.EndsWith("/complete", StringComparison.Ordinal))
                return (200, "OK", """{"status":"recorded"}""");

            return (404, "Not Found", """{"error":"not_found"}""");
        });

        var adb = new StubBridgeAdbGateway(server.Port);
        var bridge = new CompanionBridge(adb);

        await using var session = await bridge.OpenSessionAsync("192.168.1.42:37000");

        var approvalReq = new InstallApprovalRequest(
            RequestId: session.RequestId,
            PackageName: "com.example.demo",
            AppLabel: "Demo App",
            VersionName: "1.0.0",
            VersionCode: 1,
            FileSizeBytes: 1024,
            Sha256: new string('a', 64),
            HostName: "TEST-PC",
            TimeoutSeconds: 30,
            RequestedAtUtc: DateTimeOffset.UtcNow);

        var approval = await session.RequestAndAwaitApprovalAsync(approvalReq, TimeSpan.FromSeconds(5));
        Assert.Equal(ApprovalOutcome.Approved, approval.Outcome);

        await session.ReportCompletionAsync(new InstallCompletionNotification(true, "Success", DateTimeOffset.UtcNow));

        var postRequest = Assert.Single(captured, r => r.Method == "POST" && r.Path == "/v1/requests");
        AssertHasExplicitContentLengthWithoutChunked(postRequest);

        var completeRequest = Assert.Single(captured, r => r.Method == "POST" && r.Path.EndsWith("/complete", StringComparison.Ordinal));
        AssertHasExplicitContentLengthWithoutChunked(completeRequest);
    }

    [Fact]
    public async Task OpenSession_WhenAmStartPrintsErrorWithZeroExitCode_ThrowsInvalidOperationException()
    {
        await using var server = new RawLoopbackHttpServer(req =>
            req.Path == "/health"
                ? (200, "OK", """{"status":"ok","version":"0.0.1"}""")
                : (404, "Not Found", """{"error":"not_found"}"""));

        var adb = new StubBridgeAdbGateway(server.Port)
        {
            LaunchResult = new AdbOperationResult(0, "Error: Activity not started, unable to resolve Intent", "")
        };
        var bridge = new CompanionBridge(adb);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bridge.OpenSessionAsync("192.168.1.42:37000"));
    }

    [Fact]
    public async Task RequestAndAwaitApproval_WhenFirstPostReturns401DuringTokenHandoff_RetriesAndSucceeds()
    {
        var postAttempts = 0;

        await using var server = new RawLoopbackHttpServer(req =>
        {
            if (req.Method == "GET" && req.Path == "/health")
                return (200, "OK", """{"status":"ok","version":"0.0.1"}""");

            if (req.Method == "POST" && req.Path == "/v1/requests")
            {
                var attempt = Interlocked.Increment(ref postAttempts);
                if (attempt <= 2)
                    return (401, "Unauthorized", """{"error":"invalid_token"}""");

                return (202, "Accepted", """{"requestId":"req-retry","status":"pending"}""");
            }

            if (req.Method == "GET" && req.Path.EndsWith("/status", StringComparison.Ordinal))
                return (200, "OK", """{"requestId":"req-retry","status":"approved"}""");

            return (404, "Not Found", """{"error":"not_found"}""");
        });

        var adb = new StubBridgeAdbGateway(server.Port);
        var bridge = new CompanionBridge(adb);

        await using var session = await bridge.OpenSessionAsync("192.168.1.42:37000");

        var approvalReq = new InstallApprovalRequest(
            RequestId: session.RequestId,
            PackageName: "com.example.demo",
            AppLabel: "Demo App",
            VersionName: "1.0.0",
            VersionCode: 1,
            FileSizeBytes: 1024,
            Sha256: new string('b', 64),
            HostName: "TEST-PC",
            TimeoutSeconds: 30,
            RequestedAtUtc: DateTimeOffset.UtcNow);

        var approval = await session.RequestAndAwaitApprovalAsync(approvalReq, TimeSpan.FromSeconds(10));

        Assert.Equal(ApprovalOutcome.Approved, approval.Outcome);
        Assert.Equal(3, postAttempts);
    }

    [Fact]
    public async Task OpenSession_RemovesStaleCompanionForwardsForTargetOnly()
    {
        await using var server = new RawLoopbackHttpServer(req =>
            req.Path == "/health"
                ? (200, "OK", """{"status":"ok","version":"0.0.2"}""")
                : (404, "Not Found", """{"error":"not_found"}"""));

        var target = "192.168.1.42:37000";
        var adb = new StubBridgeAdbGateway(server.Port)
        {
            ExistingForwards =
            [
                new AdbForwardSnapshot(target, "tcp:51001", $"tcp:{CompanionConstants.DeviceBridgePort}"),
                new AdbForwardSnapshot(target, "tcp:8081", "tcp:8081"),
                new AdbForwardSnapshot("192.168.1.99:37000", "tcp:51002", $"tcp:{CompanionConstants.DeviceBridgePort}")
            ]
        };
        var bridge = new CompanionBridge(adb);

        var session = await bridge.OpenSessionAsync(target);
        Assert.Single(adb.RemovedForwards);
        Assert.Equal((target, 51001), adb.RemovedForwards[0]);

        await session.DisposeAsync();
        await session.DisposeAsync(); // idempotent

        Assert.Equal(2, adb.RemovedForwards.Count);
        Assert.Equal((target, server.Port), adb.RemovedForwards[1]);
    }

    [Fact]
    public async Task RequestAndAwaitApproval_WhenCancelled_NotifiesCompanionCancelAndRemovesForward()
    {
        var cancelCalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var server = new RawLoopbackHttpServer(req =>
        {
            if (req.Method == "GET" && req.Path == "/health")
                return (200, "OK", """{"status":"ok","version":"0.0.2"}""");

            if (req.Method == "POST" && req.Path == "/v1/requests")
                return (202, "Accepted", """{"requestId":"req-cancel","status":"pending"}""");

            if (req.Method == "GET" && req.Path.EndsWith("/status", StringComparison.Ordinal))
                return (200, "OK", """{"requestId":"req-cancel","status":"pending"}""");

            if (req.Method == "POST" && req.Path.EndsWith("/cancel", StringComparison.Ordinal))
            {
                cancelCalled.TrySetResult(true);
                return (200, "OK", """{"status":"cancelled"}""");
            }

            return (404, "Not Found", """{"error":"not_found"}""");
        });

        var target = "192.168.1.42:37000";
        var adb = new StubBridgeAdbGateway(server.Port);
        var bridge = new CompanionBridge(adb);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await using (var session = await bridge.OpenSessionAsync(target))
        {
            var approvalReq = new InstallApprovalRequest(
                RequestId: session.RequestId,
                PackageName: "com.example.demo",
                AppLabel: "Demo App",
                VersionName: "1.0.0",
                VersionCode: 1,
                FileSizeBytes: 1024,
                Sha256: new string('c', 64),
                HostName: "TEST-PC",
                TimeoutSeconds: 30,
                RequestedAtUtc: DateTimeOffset.UtcNow);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                session.RequestAndAwaitApprovalAsync(approvalReq, TimeSpan.FromSeconds(10), cts.Token));
        }

        Assert.True(cancelCalled.Task.IsCompletedSuccessfully);
        Assert.Contains((target, server.Port), adb.RemovedForwards);
    }

    private static void AssertHasExplicitContentLengthWithoutChunked(CapturedHttpRequest req)
    {
        var hasTransferEncodingChunked = req.Headers.TryGetValue("transfer-encoding", out var te) &&
            te.Contains("chunked", StringComparison.OrdinalIgnoreCase);
        Assert.False(hasTransferEncodingChunked, $"Request {req.Method} {req.Path} must not use Transfer-Encoding: chunked.");

        Assert.True(req.Headers.TryGetValue("content-length", out var clValue), $"Request {req.Method} {req.Path} must include Content-Length.");
        Assert.True(int.TryParse(clValue, out var declaredLength), $"Content-Length '{clValue}' is not a valid integer.");
        Assert.Equal(Encoding.UTF8.GetByteCount(req.Body), declaredLength);
        Assert.True(declaredLength > 0);
    }

    private sealed record CapturedHttpRequest(
        string Method,
        string Path,
        Dictionary<string, string> Headers,
        string Body);

    private sealed class RawLoopbackHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<CapturedHttpRequest, (int StatusCode, string Reason, string Body)> _handler;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        public int Port { get; }

        public RawLoopbackHttpServer(Func<CapturedHttpRequest, (int StatusCode, string Reason, string Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                try
                {
                    var req = await ReadRawRequestAsync(stream, _cts.Token);
                    if (req is null) return;

                    var (statusCode, reason, body) = _handler(req);
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var responseHeader =
                        $"HTTP/1.1 {statusCode} {reason}\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Connection: close\r\n\r\n";
                    var headerBytes = Encoding.ASCII.GetBytes(responseHeader);
                    await stream.WriteAsync(headerBytes, _cts.Token);
                    await stream.WriteAsync(bodyBytes, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch
                {
                    // Ignore disconnect during teardown
                }
            }
        }

        private static async Task<CapturedHttpRequest?> ReadRawRequestAsync(NetworkStream stream, CancellationToken ct)
        {
            var headerBuf = new MemoryStream();
            var single = new byte[1];
            var state = 0;
            while (true)
            {
                var read = await stream.ReadAsync(single, ct);
                if (read == 0) return null;
                var b = single[0];
                headerBuf.WriteByte(b);
                state = state switch
                {
                    0 => b == '\r' ? 1 : 0,
                    1 => b == '\n' ? 2 : (b == '\r' ? 1 : 0),
                    2 => b == '\r' ? 3 : 0,
                    3 => b == '\n' ? 4 : (b == '\r' ? 1 : 0),
                    _ => 0
                };
                if (state == 4) break;
            }

            var headerText = Encoding.ASCII.GetString(headerBuf.ToArray());
            var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;

            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return null;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var sep = lines[i].IndexOf(':');
                if (sep > 0)
                    headers[lines[i][..sep].Trim().ToLowerInvariant()] = lines[i][(sep + 1)..].Trim();
            }

            string body;
            if (headers.TryGetValue("transfer-encoding", out var te) &&
                te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                body = await ReadChunkedBodyAsync(stream, ct);
            }
            else if (headers.TryGetValue("content-length", out var clStr) && int.TryParse(clStr, out var cl) && cl > 0)
            {
                var buf = new byte[cl];
                var offset = 0;
                while (offset < cl)
                {
                    var r = await stream.ReadAsync(buf.AsMemory(offset, cl - offset), ct);
                    if (r == 0) break;
                    offset += r;
                }
                body = Encoding.UTF8.GetString(buf, 0, offset);
            }
            else
            {
                body = string.Empty;
            }

            return new CapturedHttpRequest(parts[0], parts[1], headers, body);
        }

        private static async Task<string> ReadChunkedBodyAsync(NetworkStream stream, CancellationToken ct)
        {
            var bodyMs = new MemoryStream();
            while (true)
            {
                var sizeLine = await ReadLineAsync(stream, ct);
                if (string.IsNullOrEmpty(sizeLine)) break;
                var semi = sizeLine.IndexOf(';');
                var hex = (semi >= 0 ? sizeLine[..semi] : sizeLine).Trim();
                var chunkSize = Convert.ToInt32(hex, 16);
                if (chunkSize == 0)
                {
                    _ = await ReadLineAsync(stream, ct); // trailing CRLF
                    break;
                }

                var chunkBuf = new byte[chunkSize];
                var offset = 0;
                while (offset < chunkSize)
                {
                    var r = await stream.ReadAsync(chunkBuf.AsMemory(offset, chunkSize - offset), ct);
                    if (r == 0) break;
                    offset += r;
                }
                bodyMs.Write(chunkBuf, 0, offset);
                _ = await ReadLineAsync(stream, ct); // CRLF after chunk
            }

            return Encoding.UTF8.GetString(bodyMs.ToArray());
        }

        private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken ct)
        {
            var ms = new MemoryStream();
            var single = new byte[1];
            while (true)
            {
                var r = await stream.ReadAsync(single, ct);
                if (r == 0) break;
                if (single[0] == '\n') break;
                if (single[0] != '\r') ms.WriteByte(single[0]);
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener.Stop();
            try { await _acceptLoop; } catch { /* ignore */ }
            _cts.Dispose();
        }
    }

    private sealed class StubBridgeAdbGateway(int forwardedPort) : IAdbGateway
    {
        public AdbOperationResult LaunchResult { get; set; } = new(0, "Starting: Intent", "");
        public List<AdbForwardSnapshot> ExistingForwards { get; init; } = [];
        public List<(string Target, int LocalPort)> RemovedForwards { get; } = [];

        public string ExecutablePath => "adb";
        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("1.0.41");
        public Task<IReadOnlyList<AdbDeviceSnapshot>> ListDevicesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AdbDeviceSnapshot>>([]);
        public Task<IReadOnlyList<MdnsServiceSnapshot>> ListMdnsServicesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<MdnsServiceSnapshot>>([]);
        public Task<AdbOperationResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancellationToken = default) => Task.FromResult(new AdbOperationResult(0, "ok", ""));
        public Task<AdbOperationResult> ConnectAsync(string endpoint, CancellationToken cancellationToken = default) => Task.FromResult(new AdbOperationResult(0, "connected", ""));
        public Task<string?> GetPropAsync(string target, string propertyName, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<bool> IsPackageInstalledAsync(string target, string packageName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<AdbOperationResult> InstallApkAsync(string target, string apkPath, bool allowDowngrade, bool grantPermissions, CancellationToken cancellationToken = default) => Task.FromResult(new AdbOperationResult(0, "Success", ""));
        public Task<IReadOnlyList<AdbForwardSnapshot>> ListForwardsAsync(string target, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AdbForwardSnapshot>>(ExistingForwards);
        public Task<int> ForwardToDevicePortAsync(string target, int devicePort, CancellationToken cancellationToken = default) => Task.FromResult(forwardedPort);
        public Task RemoveForwardAsync(string target, int localPort, CancellationToken cancellationToken = default)
        {
            RemovedForwards.Add((target, localPort));
            return Task.CompletedTask;
        }
        public Task<AdbOperationResult> LaunchCompanionForConfirmationAsync(string target, string activityComponent, string sessionToken, string requestId, CancellationToken cancellationToken = default) =>
            Task.FromResult(LaunchResult);
        public Task<AdbOperationResult> LaunchAppAsync(string target, string packageName, CancellationToken cancellationToken = default) => Task.FromResult(new AdbOperationResult(0, "ok", ""));
    }
}
