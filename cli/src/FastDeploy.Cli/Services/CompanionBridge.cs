using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FastDeploy.Cli.Models;

namespace FastDeploy.Cli.Services;

public enum ApprovalOutcome
{
    Approved,
    Denied,
    TimedOut,
    BridgeError
}

public sealed record ApprovalSessionResult(
    ApprovalOutcome Outcome,
    string RequestId,
    string? ErrorMessage = null
);

public interface ICompanionBridgeSession : IAsyncDisposable
{
    string RequestId { get; }
    Task<ApprovalSessionResult> RequestAndAwaitApprovalAsync(
        IncomingInstallRequestDto request,
        TimeSpan timeout,
        CancellationToken ct = default);
    Task ReportCompletionAsync(CompleteInstallRequestDto completion, CancellationToken ct = default);
}

public interface ICompanionBridge
{
    Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken ct = default);
}

public sealed class CompanionBridge : ICompanionBridge
{
    private readonly IAdbRunner _adb;
    private readonly HttpClient _http;

    public CompanionBridge(IAdbRunner adb, HttpClient? httpClient = null)
    {
        _adb = adb;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<ICompanionBridgeSession> OpenSessionAsync(string adbTarget, CancellationToken ct = default)
    {
        var sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var requestId = Guid.NewGuid().ToString("N");

        var launchResult = await _adb.LaunchCompanionForConfirmationAsync(
            adbTarget,
            CompanionConstants.MainActivity,
            sessionToken,
            requestId,
            ct);

        if (!launchResult.IsSuccess)
        {
            throw new InvalidOperationException($"Failed to launch Companion App: {launchResult.CombinedOutput}");
        }

        var localPort = await _adb.ForwardToDevicePortAsync(adbTarget, CompanionConstants.DeviceBridgePort, ct);
        var baseUri = new Uri($"http://127.0.0.1:{localPort}");

        var session = new CompanionBridgeSession(_adb, _http, adbTarget, localPort, baseUri, sessionToken, requestId);
        try
        {
            await session.WaitForHealthAsync(TimeSpan.FromSeconds(8), ct);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    private sealed class CompanionBridgeSession : ICompanionBridgeSession
    {
        private readonly IAdbRunner _adb;
        private readonly HttpClient _http;
        private readonly string _adbTarget;
        private readonly int _localPort;
        private readonly Uri _baseUri;
        private readonly string _sessionToken;
        private bool _disposed;

        public string RequestId { get; }

        public CompanionBridgeSession(
            IAdbRunner adb,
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
            RequestId = requestId;
        }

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
                    if (resp.IsSuccessStatusCode)
                    {
                        return;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lastError = ex;
                }

                await Task.Delay(250, ct);
            }

            throw new TimeoutException(
                $"FastDeploy Companion App bridge did not respond within {maxWait.TotalSeconds:0}s.",
                lastError);
        }

        public async Task<ApprovalSessionResult> RequestAndAwaitApprovalAsync(
            IncomingInstallRequestDto request,
            TimeSpan timeout,
            CancellationToken ct = default)
        {
            using (var postReq = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "/v1/requests")))
            {
                postReq.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);
                postReq.Content = JsonContent.Create(request);

                using var postResp = await _http.SendAsync(postReq, ct);
                if (!postResp.IsSuccessStatusCode)
                {
                    var body = await postResp.Content.ReadAsStringAsync(ct);
                    return new ApprovalSessionResult(
                        ApprovalOutcome.BridgeError,
                        request.RequestId,
                        $"Companion rejected request creation ({(int)postResp.StatusCode}): {body}");
                }
            }

            var deadline = DateTimeOffset.UtcNow + timeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    using var statusReq = new HttpRequestMessage(
                        HttpMethod.Get,
                        new Uri(_baseUri, $"/v1/requests/{request.RequestId}/status"));
                    statusReq.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);

                    using var statusResp = await _http.SendAsync(statusReq, ct);
                    if (statusResp.IsSuccessStatusCode)
                    {
                        var dto = await statusResp.Content.ReadFromJsonAsync<RequestStatusResponseDto>(
                            cancellationToken: ct);
                        var status = dto?.Status?.ToLowerInvariant();
                        if (status == "approved")
                        {
                            return new ApprovalSessionResult(ApprovalOutcome.Approved, request.RequestId);
                        }
                        if (status == "denied")
                        {
                            return new ApprovalSessionResult(ApprovalOutcome.Denied, request.RequestId, dto?.Message);
                        }
                        if (status == "cancelled")
                        {
                            return new ApprovalSessionResult(ApprovalOutcome.TimedOut, request.RequestId, dto?.Message);
                        }
                    }
                }
                catch (JsonException)
                {
                    // Retry next tick
                }
                catch (HttpRequestException)
                {
                    // Transient reconnect while device wakes
                }

                await Task.Delay(500, ct);
            }

            await TryCancelAsync(request.RequestId, ct);
            return new ApprovalSessionResult(ApprovalOutcome.TimedOut, request.RequestId, "Approval timed out.");
        }

        public async Task ReportCompletionAsync(CompleteInstallRequestDto completion, CancellationToken ct = default)
        {
            try
            {
                using var req = new HttpRequestMessage(
                    HttpMethod.Post,
                    new Uri(_baseUri, $"/v1/requests/{RequestId}/complete"));
                req.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);
                req.Content = JsonContent.Create(completion);
                using var _ = await _http.SendAsync(req, ct);
            }
            catch
            {
                // Best-effort post-install sync; APK install already completed via ADB.
            }
        }

        private async Task TryCancelAsync(string requestId, CancellationToken ct)
        {
            try
            {
                using var req = new HttpRequestMessage(
                    HttpMethod.Post,
                    new Uri(_baseUri, $"/v1/requests/{requestId}/cancel"));
                req.Headers.Add(CompanionConstants.TokenHeaderName, _sessionToken);
                using var _ = await _http.SendAsync(req, ct);
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            await _adb.RemoveForwardAsync(_adbTarget, _localPort);
        }
    }
}
