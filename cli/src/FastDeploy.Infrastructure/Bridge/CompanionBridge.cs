using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastDeploy.Application.Ports;
using FastDeploy.Domain.Deployments;

namespace FastDeploy.Infrastructure.Bridge;

public sealed class CompanionBridge : ICompanionBridge
{
    private readonly IAdbGateway _adb;
    private readonly HttpClient _http;

    public CompanionBridge(IAdbGateway adb, HttpClient? httpClient = null)
    {
        _adb = adb;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken cancellationToken = default)
    {
        var sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var requestId = Guid.NewGuid().ToString("N");

        var launchResult = await _adb.LaunchCompanionForConfirmationAsync(
            adbTarget,
            CompanionConstants.MainActivity,
            sessionToken,
            requestId,
            cancellationToken);

        if (!launchResult.IsSuccess ||
            launchResult.CombinedOutput.Contains("Error:", StringComparison.OrdinalIgnoreCase) ||
            launchResult.CombinedOutput.Contains("Exception", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Failed to launch Companion App: {launchResult.CombinedOutput}");

        await RemoveStaleForwardsAsync(adbTarget, CompanionConstants.DeviceBridgePort, cancellationToken);

        var localPort = await _adb.ForwardToDevicePortAsync(adbTarget, CompanionConstants.DeviceBridgePort, cancellationToken);
        var baseUri = new Uri($"http://127.0.0.1:{localPort}");

        var session = new Session(_adb, _http, adbTarget, localPort, baseUri, sessionToken, requestId);
        try
        {
            await session.WaitForHealthAsync(TimeSpan.FromSeconds(8), cancellationToken);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    private async Task RemoveStaleForwardsAsync(string adbTarget, int devicePort, CancellationToken cancellationToken)
    {
        var remoteSpec = $"tcp:{devicePort}";
        try
        {
            var existing = await _adb.ListForwardsAsync(adbTarget, cancellationToken);
            foreach (var forward in existing)
            {
                if (!string.Equals(forward.Target, adbTarget, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.Equals(forward.Remote, remoteSpec, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!forward.Local.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!int.TryParse(forward.Local["tcp:".Length..], out var staleLocalPort) || staleLocalPort <= 0)
                    continue;

                try
                {
                    await _adb.RemoveForwardAsync(adbTarget, staleLocalPort, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Best-effort cleanup of stale forwards
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Best-effort sweep; do not block new session creation
        }
    }

    private sealed class Session : ICompanionBridgeSession
    {
        private readonly IAdbGateway _adb;
        private readonly HttpClient _http;
        private readonly string _adbTarget;
        private readonly int _localPort;
        private readonly Uri _baseUri;
        private readonly string _sessionToken;
        private readonly string _requestId;
        private int _disposed;

        public Session(
            IAdbGateway adb,
            HttpClient http,
            string adbTarget,
            int localPort,
            Uri baseUri,
            string sessionToken,
            string requestId)
        {
            _adb = adb;
            _http = http;
            _adbTarget = adbTarget;
            _localPort = localPort;
            _baseUri = baseUri;
            _sessionToken = sessionToken;
            _requestId = requestId;

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        public string RequestId => _requestId;

        public async Task WaitForHealthAsync(TimeSpan maxWait, CancellationToken ct)
        {
            var deadline = DateTimeOffset.UtcNow + maxWait;
            Exception? lastError = null;

            while (DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, "/health"));
                    using var resp = await _http.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode) return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lastError = ex;
                }
                await Task.Delay(250, ct);
            }

            throw new TimeoutException($"FastDeploy Companion App bridge did not respond within {maxWait.TotalSeconds:0}s.", lastError);
        }

        public Task<InstallApprovalResult> RequestAndAwaitApprovalAsync(
            InstallApprovalRequest request,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            var wirePayload = new WireIncomingRequest(
                Action: "install",
                RequestId: request.RequestId,
                PackageName: request.PackageName,
                AppLabel: request.AppLabel,
                VersionName: request.VersionName,
                VersionCode: request.VersionCode,
                FileSizeBytes: request.FileSizeBytes,
                Sha256: request.Sha256,
                HostName: request.HostName,
                TimeoutSeconds: request.TimeoutSeconds,
                RequestedAtUtc: request.RequestedAtUtc.ToString("O"));

            return SendAndAwaitDecisionAsync(wirePayload, timeout, cancellationToken);
        }

        public Task<InstallApprovalResult> RequestAndAwaitUninstallApprovalAsync(
            UninstallApprovalRequest request,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            var wirePayload = new WireIncomingRequest(
                Action: "uninstall",
                RequestId: request.RequestId,
                PackageName: request.PackageName,
                AppLabel: request.PackageName,
                VersionName: string.Empty,
                VersionCode: 0,
                FileSizeBytes: 0,
                Sha256: string.Empty,
                HostName: request.HostName,
                TimeoutSeconds: request.TimeoutSeconds,
                RequestedAtUtc: request.RequestedAtUtc.ToString("O"),
                KeepData: request.KeepData);

            return SendAndAwaitDecisionAsync(wirePayload, timeout, cancellationToken);
        }

        public Task<InstallApprovalResult> RequestAndAwaitLogcatApprovalAsync(
            LogcatApprovalRequest request,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            var wirePayload = new WireIncomingRequest(
                Action: "logcat",
                RequestId: request.RequestId,
                PackageName: request.PackageName ?? string.Empty,
                AppLabel: string.IsNullOrWhiteSpace(request.PackageName) ? "Device Logcat" : request.PackageName,
                VersionName: string.Empty,
                VersionCode: 0,
                FileSizeBytes: 0,
                Sha256: string.Empty,
                HostName: request.HostName,
                TimeoutSeconds: request.TimeoutSeconds,
                RequestedAtUtc: request.RequestedAtUtc.ToString("O"),
                FilterSummary: request.FilterSummary,
                Follow: request.Follow);

            return SendAndAwaitDecisionAsync(wirePayload, timeout, cancellationToken);
        }

        private async Task<InstallApprovalResult> SendAndAwaitDecisionAsync(
            WireIncomingRequest wirePayload,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var payloadJson = JsonSerializer.Serialize(wirePayload);
            var handoffMaxWait = timeout < TimeSpan.FromSeconds(4) ? timeout : TimeSpan.FromSeconds(4);
            var handoffDeadline = DateTimeOffset.UtcNow + handoffMaxWait;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var postReq = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "/v1/requests"));
                postReq.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);
                postReq.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

                using var postResp = await _http.SendAsync(postReq, cancellationToken);
                if (postResp.IsSuccessStatusCode)
                {
                    try
                    {
                        var immediate = await postResp.Content.ReadFromJsonAsync<WireStatusResponse>(cancellationToken: cancellationToken);
                        if (string.Equals(immediate?.Status, "approved", StringComparison.OrdinalIgnoreCase))
                            return new InstallApprovalResult(ApprovalOutcome.Approved, wirePayload.RequestId, AutoApproved: true);
                        if (string.Equals(immediate?.Status, "denied", StringComparison.OrdinalIgnoreCase))
                            return new InstallApprovalResult(ApprovalOutcome.Denied, wirePayload.RequestId, immediate?.Message);
                    }
                    catch (JsonException)
                    {
                        // Fall through to normal polling
                    }
                    break;
                }

                if (postResp.StatusCode == HttpStatusCode.Unauthorized && DateTimeOffset.UtcNow < handoffDeadline)
                {
                    await Task.Delay(150, cancellationToken);
                    continue;
                }

                var body = await postResp.Content.ReadAsStringAsync(cancellationToken);
                return new InstallApprovalResult(
                    ApprovalOutcome.BridgeError,
                    wirePayload.RequestId,
                    $"Companion rejected request ({(int)postResp.StatusCode}): {body}");
            }

            var deadline = DateTimeOffset.UtcNow + timeout;
            try
            {
                while (DateTimeOffset.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var statusReq = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, $"/v1/requests/{wirePayload.RequestId}/status"));
                        statusReq.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);

                        using var statusResp = await _http.SendAsync(statusReq, cancellationToken);
                        if (statusResp.IsSuccessStatusCode)
                        {
                            var dto = await statusResp.Content.ReadFromJsonAsync<WireStatusResponse>(cancellationToken: cancellationToken);
                            switch (dto?.Status?.ToLowerInvariant())
                            {
                                case "approved":
                                    return new InstallApprovalResult(ApprovalOutcome.Approved, wirePayload.RequestId);
                                case "denied":
                                    return new InstallApprovalResult(ApprovalOutcome.Denied, wirePayload.RequestId, dto?.Message);
                                case "cancelled":
                                    return new InstallApprovalResult(ApprovalOutcome.TimedOut, wirePayload.RequestId, dto?.Message);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is JsonException or HttpRequestException)
                    {
                        // Retry next tick
                    }

                    await Task.Delay(500, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                using var cancelCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await TryCancelAsync(wirePayload.RequestId, cancelCts.Token);
                throw;
            }

            await TryCancelAsync(wirePayload.RequestId, cancellationToken);
            return new InstallApprovalResult(ApprovalOutcome.TimedOut, wirePayload.RequestId, "Approval timed out.");
        }

        public async Task ReportCompletionAsync(InstallCompletionNotification notification, CancellationToken cancellationToken = default)
        {
            try
            {
                var wire = new WireCompletePayload(notification.Success, notification.AdbOutput, notification.InstalledAtUtc.ToString("O"));
                using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, $"/v1/requests/{_requestId}/complete"));
                req.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);
                req.Content = new StringContent(JsonSerializer.Serialize(wire), Encoding.UTF8, "application/json");
                using var _ = await _http.SendAsync(req, cancellationToken);
            }
            catch
            {
                // Best-effort post-install sync
            }
        }

        private async Task TryCancelAsync(string reqId, CancellationToken ct)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, $"/v1/requests/{reqId}/cancel"));
                req.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);
                using var _ = await _http.SendAsync(req, ct);
            }
            catch { /* best effort */ }
        }

        private void OnProcessExit(object? sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                _adb.RemoveForwardAsync(_adbTarget, _localPort, cts.Token).GetAwaiter().GetResult();
            }
            catch
            {
                // Best-effort cleanup during abrupt process exit
            }
        }

        public async ValueTask DisposeAsync()
        {
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await _adb.RemoveForwardAsync(_adbTarget, _localPort);
        }
    }

    private sealed record WireIncomingRequest(
        [property: JsonPropertyName("action")] string Action,
        [property: JsonPropertyName("requestId")] string RequestId,
        [property: JsonPropertyName("packageName")] string PackageName,
        [property: JsonPropertyName("appLabel")] string AppLabel,
        [property: JsonPropertyName("versionName")] string VersionName,
        [property: JsonPropertyName("versionCode")] long VersionCode,
        [property: JsonPropertyName("fileSizeBytes")] long FileSizeBytes,
        [property: JsonPropertyName("sha256")] string Sha256,
        [property: JsonPropertyName("hostName")] string HostName,
        [property: JsonPropertyName("timeoutSeconds")] int TimeoutSeconds,
        [property: JsonPropertyName("requestedAtUtc")] string RequestedAtUtc,
        [property: JsonPropertyName("keepData")] bool KeepData = false,
        [property: JsonPropertyName("filterSummary")] string? FilterSummary = null,
        [property: JsonPropertyName("follow")] bool Follow = false
    );

    private sealed record WireStatusResponse(
        [property: JsonPropertyName("requestId")] string RequestId,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("message")] string? Message
    );

    private sealed record WireCompletePayload(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("adbOutput")] string AdbOutput,
        [property: JsonPropertyName("installedAtUtc")] string InstalledAtUtc
    );
}
