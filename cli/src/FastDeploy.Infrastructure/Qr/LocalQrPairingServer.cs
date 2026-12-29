using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FastDeploy.Application.Ports;
using QRCoder;

namespace FastDeploy.Infrastructure.Qr;

public sealed class LocalQrPairingServer : IQrPairingServer
{
    public Task<IQrPairingSession> StartAsync(
        string deviceId,
        QrPairingPayload payload,
        TimeSpan timeout,
        bool openBrowser,
        CancellationToken cancellationToken = default)
    {
        using var qrGenerator = new QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(payload.QrText, QRCodeGenerator.ECCLevel.M);
        using var svgQr = new SvgQRCode(qrData);

        var svgMarkup = svgQr.GetGraphic(
            8,
            "#0f172a",
            "#ffffff",
            drawQuietZones: true,
            sizingMode: SvgQRCode.SizingMode.ViewBoxAttribute);
        var terminalQr = RenderCompactUnicodeQr(qrData);

        var session = new LocalQrPairingSession(
            deviceId,
            svgMarkup,
            terminalQr,
            timeout,
            openBrowser);

        session.Start();
        return Task.FromResult<IQrPairingSession>(session);
    }

    private static string RenderCompactUnicodeQr(QRCodeData qrData)
    {
        var matrix = qrData.ModuleMatrix;
        var size = matrix.Count;
        // QRCoder adds a 4-module quiet zone on each side; trim to 1 module for compact terminal rendering.
        const int trim = 3;
        var start = size > trim * 2 ? trim : 0;
        var end = size > trim * 2 ? size - trim : size;

        var sb = new StringBuilder();
        for (var y = start; y < end; y += 2)
        {
            for (var x = start; x < end; x++)
            {
                // Invert for dark terminals: light module = white block, dark module = space.
                var topLight = !matrix[y][x];
                var bottomLight = y + 1 < end ? !matrix[y + 1][x] : true;

                sb.Append((topLight, bottomLight) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    (false, false) => ' '
                });
            }

            if (y + 2 < end)
                sb.AppendLine();
        }

        return sb.ToString();
    }

    private sealed class LocalQrPairingSession : IQrPairingSession
    {
        private readonly string _deviceId;
        private readonly string _htmlPage;
        private readonly DateTimeOffset _expiresAtUtc;
        private readonly bool _openBrowser;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly object _stateLock = new();

        private Task? _acceptLoopTask;
        private QrPairingStage _stage = QrPairingStage.WaitingForScan;
        private string _message = "Waiting for Android device to scan the QR code...";
        private bool _hadStatusPoll;
        private bool _disposed;

        public Uri LocalUrl { get; private set; } = new("http://127.0.0.1/");
        public string TerminalQr { get; }

        public LocalQrPairingSession(
            string deviceId,
            string svgMarkup,
            string terminalQr,
            TimeSpan timeout,
            bool openBrowser)
        {
            _deviceId = deviceId;
            TerminalQr = terminalQr;
            _expiresAtUtc = DateTimeOffset.UtcNow.Add(timeout);
            _openBrowser = openBrowser;
            _htmlPage = BuildHtmlPage(deviceId, svgMarkup, (int)Math.Ceiling(timeout.TotalSeconds));
            _listener = new TcpListener(IPAddress.Loopback, 0);
        }

        public void Start()
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            LocalUrl = new Uri($"http://127.0.0.1:{port}/");

            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));

            if (_openBrowser)
            {
                TryOpenBrowser(LocalUrl);
            }
        }

        public void UpdateStatus(QrPairingStage stage, string message)
        {
            lock (_stateLock)
            {
                _stage = stage;
                _message = message;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
                return;
            _disposed = true;

            bool shouldHoldBriefly;
            lock (_stateLock)
            {
                shouldHoldBriefly = _openBrowser && _hadStatusPoll && _stage == QrPairingStage.Completed;
            }

            if (shouldHoldBriefly)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(1200));
                }
                catch
                {
                    // Ignore delay cancellation on shutdown.
                }
            }

            await _cts.CancelAsync();
            try
            {
                _listener.Stop();
            }
            catch
            {
                // Ignore listener stop errors.
            }

            if (_acceptLoopTask is not null)
            {
                try
                {
                    await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch
                {
                    // Ignore background loop shutdown timeouts/cancellations.
                }
            }

            _cts.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

                    var requestLine = await reader.ReadLineAsync(timeoutCts.Token);
                    if (string.IsNullOrWhiteSpace(requestLine))
                        return;

                    // Drain HTTP headers until empty line.
                    string? headerLine;
                    while (!string.IsNullOrEmpty(headerLine = await reader.ReadLineAsync(timeoutCts.Token)))
                    {
                    }

                    var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var method = parts.Length > 0 ? parts[0] : "GET";
                    var rawPath = parts.Length > 1 ? parts[1] : "/";
                    var path = rawPath.Split('?', 2)[0];

                    if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseAsync(stream, "405 Method Not Allowed", "text/plain; charset=utf-8", "Method Not Allowed", timeoutCts.Token);
                        return;
                    }

                    if (path is "/" or "/index.html")
                    {
                        await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", _htmlPage, timeoutCts.Token);
                    }
                    else if (string.Equals(path, "/status", StringComparison.OrdinalIgnoreCase))
                    {
                        QrPairingStage stage;
                        string message;
                        lock (_stateLock)
                        {
                            _hadStatusPoll = true;
                            stage = _stage;
                            message = _message;
                        }

                        var remainingSeconds = Math.Max(0, (int)Math.Ceiling((_expiresAtUtc - DateTimeOffset.UtcNow).TotalSeconds));
                        var json = JsonSerializer.Serialize(new
                        {
                            stage = ToWireStage(stage),
                            message,
                            deviceId = _deviceId,
                            remainingSeconds
                        });

                        await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", json, timeoutCts.Token);
                    }
                    else
                    {
                        await WriteResponseAsync(stream, "404 Not Found", "text/plain; charset=utf-8", "Not Found", timeoutCts.Token);
                    }
                }
                catch
                {
                    // Ignore malformed or prematurely closed local browser connections.
                }
            }
        }

        private static async Task WriteResponseAsync(
            NetworkStream stream,
            string statusLine,
            string contentType,
            string body,
            CancellationToken ct)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(body);
            var headers =
                $"HTTP/1.1 {statusLine}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n" +
                "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                "Connection: close\r\n\r\n";

            var headerBytes = Encoding.ASCII.GetBytes(headers);
            await stream.WriteAsync(headerBytes, ct);
            await stream.WriteAsync(bodyBytes, ct);
            await stream.FlushAsync(ct);
        }

        private static string ToWireStage(QrPairingStage stage) => stage switch
        {
            QrPairingStage.WaitingForScan => "waiting_for_scan",
            QrPairingStage.Pairing => "pairing",
            QrPairingStage.Connecting => "connecting",
            QrPairingStage.Completed => "completed",
            QrPairingStage.Failed => "failed",
            _ => "waiting_for_scan"
        };

        private static void TryOpenBrowser(Uri url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url.ToString())
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // Headless or restricted environments still have the terminal QR and URL.
            }
        }

        private static string BuildHtmlPage(string deviceId, string svgMarkup, int timeoutSeconds)
        {
            var encodedDeviceId = WebUtility.HtmlEncode(deviceId);
            return $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>FastDeploy — Pair {{encodedDeviceId}}</title>
  <style>
    :root { color-scheme: dark; }
    * { box-sizing: border-box; }
    body {
      margin: 0; min-height: 100vh; display: grid; place-items: center;
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
      background: #0b1120; color: #e2e8f0; padding: 24px;
    }
    .card {
      width: 100%; max-width: 440px; background: #111827;
      border: 1px solid #1f2937; border-radius: 20px; padding: 28px;
      box-shadow: 0 24px 60px rgba(0, 0, 0, 0.45); text-align: center;
    }
    .brand { font-size: 12px; letter-spacing: 0.14em; text-transform: uppercase; color: #60a5fa; font-weight: 700; }
    h1 { margin: 8px 0 4px; font-size: 22px; color: #f8fafc; }
    .sub { margin: 0 0 20px; color: #94a3b8; font-size: 14px; }
    .qr-wrap {
      display: inline-block; background: #ffffff; padding: 14px; border-radius: 16px;
      margin-bottom: 18px;
    }
    .qr-wrap svg { display: block; width: 240px; height: 240px; }
    .status {
      display: inline-flex; align-items: center; gap: 8px;
      padding: 8px 14px; border-radius: 999px; font-size: 13px; font-weight: 600;
      background: rgba(59, 130, 246, 0.15); color: #93c5fd; margin-bottom: 16px;
    }
    .status.completed { background: rgba(34, 197, 94, 0.16); color: #86efac; }
    .status.failed { background: rgba(239, 68, 68, 0.16); color: #fca5a5; }
    .steps {
      text-align: left; background: #0f172a; border: 1px solid #1e293b;
      border-radius: 12px; padding: 14px 16px; font-size: 13px; color: #cbd5e1;
      line-height: 1.55; margin: 0 0 12px;
    }
    .steps ol { margin: 0; padding-left: 18px; }
    .timer { font-size: 12px; color: #64748b; }
  </style>
</head>
<body>
  <main class="card">
    <div class="brand">FastDeploy Wireless ADB</div>
    <h1>Pair &ldquo;{{encodedDeviceId}}&rdquo;</h1>
    <p class="sub">Scan this QR code from Android 11+ Wireless Debugging</p>
    <div class="qr-wrap">{{svgMarkup}}</div>
    <div><span id="status" class="status">Waiting for Android device to scan...</span></div>
    <div class="steps">
      <ol>
        <li>On Android: <strong>Settings &rarr; Developer Options &rarr; Wireless Debugging</strong>.</li>
        <li>Tap <strong>Pair device with QR code</strong> and point your camera here.</li>
      </ol>
    </div>
    <div id="timer" class="timer">Expires in {{timeoutSeconds}}s</div>
  </main>
  <script>
    const statusEl = document.getElementById('status');
    const timerEl = document.getElementById('timer');
    let polling = true;
    async function poll() {
      if (!polling) return;
      try {
        const res = await fetch('/status', { cache: 'no-store' });
        if (!res.ok) throw new Error('status error');
        const data = await res.json();
        statusEl.textContent = data.message || data.stage;
        statusEl.className = 'status ' + (data.stage || '');
        if (data.stage === 'completed') {
          timerEl.textContent = 'Pairing complete. You can close this tab.';
          polling = false;
          return;
        }
        if (data.stage === 'failed') {
          timerEl.textContent = 'Pairing stopped. Check your terminal for details.';
          polling = false;
          return;
        }
        timerEl.textContent = 'Expires in ' + data.remainingSeconds + 's';
      } catch {
        timerEl.textContent = 'Session closed. You can close this tab.';
        polling = false;
        return;
      }
      setTimeout(poll, 800);
    }
    setTimeout(poll, 500);
  </script>
</body>
</html>
""";
        }
    }
}
