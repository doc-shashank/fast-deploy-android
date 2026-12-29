package com.quartztech.fastdeploy.data.source.bridge

import com.quartztech.fastdeploy.data.model.ApprovalStatus
import com.quartztech.fastdeploy.data.model.BridgeRequestAction
import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

internal class LocalBridgeServer(
    private val port: Int = DEFAULT_PORT,
    private val appVersion: String = "0.0.3",
    private val handler: BridgeRequestHandler
) {
    interface BridgeRequestHandler {
        fun expectedToken(): String?
        fun onIncomingRequest(request: IncomingInstallRequest): ApprovalStatus
        fun getRequestStatus(requestId: String): ApprovalStatus?
        fun onCancelRequest(requestId: String): Boolean
        fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload)
    }

    private val running = AtomicBoolean(false)
    @Volatile
    private var serverSocket: ServerSocket? = null
    private val executor = Executors.newCachedThreadPool()

    val boundPort: Int
        get() = serverSocket?.localPort ?: port

    val isRunning: Boolean
        get() = running.get()

    fun start() {
        if (!running.compareAndSet(false, true)) return

        val socket = try {
            ServerSocket().apply {
                reuseAddress = true
                bind(InetSocketAddress(InetAddress.getLoopbackAddress(), port), 16)
            }
        } catch (t: Throwable) {
            running.set(false)
            throw t
        }
        serverSocket = socket

        executor.execute {
            while (running.get()) {
                try {
                    val client = socket.accept()
                    executor.execute { handleClient(client) }
                } catch (_: IOException) {
                    if (!running.get()) break
                }
            }
        }
    }

    fun stop() {
        running.set(false)
        try {
            serverSocket?.close()
        } catch (_: IOException) {
        }
        serverSocket = null
    }

    private fun handleClient(socket: Socket) {
        socket.use { s ->
            s.soTimeout = 5000
            val input = BufferedInputStream(s.getInputStream())
            val output = s.getOutputStream()

            val request = readHttpRequest(input) ?: return
            val response = route(request)

            val bodyBytes = response.body.toByteArray(StandardCharsets.UTF_8)
            val headers = buildString {
                append("HTTP/1.1 ${response.statusCode} ${response.reason}\r\n")
                append("Content-Type: application/json; charset=utf-8\r\n")
                append("Content-Length: ${bodyBytes.size}\r\n")
                append("Connection: close\r\n")
                append("\r\n")
            }
            output.write(headers.toByteArray(StandardCharsets.US_ASCII))
            output.write(bodyBytes)
            output.flush()
        }
    }

    private fun route(req: HttpRequest): HttpResponse {
        if (req.method == "GET" && req.path == "/health") {
            val json = JSONObject()
                .put("status", "ok")
                .put("version", appVersion)
                .toString()
            return HttpResponse(200, "OK", json)
        }

        val expectedToken = handler.expectedToken()
        val providedToken = req.headers[TOKEN_HEADER.lowercase()]
        if (expectedToken.isNullOrBlank() || providedToken != expectedToken) {
            return HttpResponse(401, "Unauthorized", """{"error":"invalid_token"}""")
        }

        if (req.method == "POST" && req.path == "/v1/requests") {
            return try {
                val obj = JSONObject(req.body)
                val action = BridgeRequestAction.fromWire(obj.optString("action", "install"))
                val packageName = obj.optString("packageName", "")
                if (action != BridgeRequestAction.LOGCAT && packageName.isBlank()) {
                    return HttpResponse(400, "Bad Request", """{"error":"packageName_required"}""")
                }
                val incoming = IncomingInstallRequest(
                    requestId = obj.getString("requestId"),
                    packageName = packageName,
                    appLabel = obj.optString("appLabel", packageName.ifBlank { "Device Logcat" }),
                    versionName = obj.optString("versionName", "unknown"),
                    versionCode = obj.optLong("versionCode", 0L),
                    fileSizeBytes = obj.optLong("fileSizeBytes", 0L),
                    sha256 = obj.optString("sha256", ""),
                    hostName = obj.optString("hostName", "Unknown Host"),
                    timeoutSeconds = obj.optInt("timeoutSeconds", 60),
                    requestedAtUtc = obj.optString("requestedAtUtc", ""),
                    action = action,
                    keepData = obj.optBoolean("keepData", false),
                    filterSummary = obj.optString("filterSummary", ""),
                    follow = obj.optBoolean("follow", false)
                )
                val initialStatus = handler.onIncomingRequest(incoming)
                val resp = JSONObject()
                    .put("requestId", incoming.requestId)
                    .put("status", initialStatus.wireValue)
                    .toString()
                if (initialStatus == ApprovalStatus.APPROVED) {
                    HttpResponse(200, "OK", resp)
                } else {
                    HttpResponse(202, "Accepted", resp)
                }
            } catch (e: Exception) {
                HttpResponse(400, "Bad Request", JSONObject().put("error", e.message ?: "invalid_json").toString())
            }
        }

        val statusMatch = STATUS_REGEX.matchEntire(req.path)
        if (req.method == "GET" && statusMatch != null) {
            val requestId = statusMatch.groupValues[1]
            val status = handler.getRequestStatus(requestId)
                ?: return HttpResponse(404, "Not Found", """{"error":"request_not_found"}""")
            val resp = JSONObject()
                .put("requestId", requestId)
                .put("status", status.wireValue)
                .toString()
            return HttpResponse(200, "OK", resp)
        }

        val cancelMatch = CANCEL_REGEX.matchEntire(req.path)
        if (req.method == "POST" && cancelMatch != null) {
            val requestId = cancelMatch.groupValues[1]
            val cancelled = handler.onCancelRequest(requestId)
            return if (cancelled) {
                HttpResponse(200, "OK", """{"status":"cancelled"}""")
            } else {
                HttpResponse(404, "Not Found", """{"error":"request_not_found"}""")
            }
        }

        val completeMatch = COMPLETE_REGEX.matchEntire(req.path)
        if (req.method == "POST" && completeMatch != null) {
            val requestId = completeMatch.groupValues[1]
            return try {
                val obj = JSONObject(req.body)
                val payload = CompleteInstallPayload(
                    success = obj.optBoolean("success", false),
                    adbOutput = obj.optString("adbOutput", ""),
                    installedAtUtc = obj.optString("installedAtUtc", "")
                )
                handler.onCompleteRequest(requestId, payload)
                HttpResponse(200, "OK", """{"status":"recorded"}""")
            } catch (e: Exception) {
                HttpResponse(400, "Bad Request", JSONObject().put("error", e.message ?: "invalid_json").toString())
            }
        }

        return HttpResponse(404, "Not Found", """{"error":"not_found"}""")
    }

    private fun readHttpRequest(input: BufferedInputStream): HttpRequest? {
        val headerBytes = ByteArrayOutputStream()
        var state = 0
        while (true) {
            val b = input.read()
            if (b == -1) return null
            headerBytes.write(b)
            state = when (state) {
                0 -> if (b == '\r'.code) 1 else 0
                1 -> if (b == '\n'.code) 2 else if (b == '\r'.code) 1 else 0
                2 -> if (b == '\r'.code) 3 else 0
                3 -> if (b == '\n'.code) 4 else if (b == '\r'.code) 1 else 0
                else -> 0
            }
            if (state == 4) break
            if (headerBytes.size() > MAX_HEADER_BYTES) return null
        }

        val headerText = headerBytes.toString(StandardCharsets.US_ASCII.name())
        val lines = headerText.split("\r\n").filter { it.isNotEmpty() }
        if (lines.isEmpty()) return null

        val requestParts = lines[0].split(' ')
        if (requestParts.size < 2) return null

        val method = requestParts[0].uppercase()
        val path = requestParts[1].substringBefore('?')

        val headers = mutableMapOf<String, String>()
        for (i in 1 until lines.size) {
            val sep = lines[i].indexOf(':')
            if (sep > 0) {
                val k = lines[i].substring(0, sep).trim().lowercase()
                val v = lines[i].substring(sep + 1).trim()
                headers[k] = v
            }
        }

        val isChunked = headers["transfer-encoding"]?.contains("chunked", ignoreCase = true) == true
        val body = if (isChunked) {
            readChunkedBody(input, MAX_BODY_BYTES) ?: return null
        } else {
            val contentLength = headers["content-length"]?.toIntOrNull()?.coerceIn(0, MAX_BODY_BYTES) ?: 0
            if (contentLength > 0) {
                val buf = ByteArray(contentLength)
                var readTotal = 0
                while (readTotal < contentLength) {
                    val r = input.read(buf, readTotal, contentLength - readTotal)
                    if (r == -1) break
                    readTotal += r
                }
                String(buf, 0, readTotal, StandardCharsets.UTF_8)
            } else {
                ""
            }
        }

        return HttpRequest(method, path, headers, body)
    }

    private fun readChunkedBody(input: BufferedInputStream, maxBytes: Int): String? {
        val out = ByteArrayOutputStream()
        while (true) {
            val sizeLine = readAsciiLine(input) ?: return null
            val hex = sizeLine.substringBefore(';').trim()
            val chunkSize = hex.toIntOrNull(16) ?: return null
            if (chunkSize < 0) return null
            if (chunkSize == 0) {
                // Consume trailer headers until blank line
                while (true) {
                    val trailer = readAsciiLine(input) ?: break
                    if (trailer.isEmpty()) break
                }
                break
            }
            if (out.size() + chunkSize > maxBytes) return null
            val buf = ByteArray(chunkSize)
            var readTotal = 0
            while (readTotal < chunkSize) {
                val r = input.read(buf, readTotal, chunkSize - readTotal)
                if (r == -1) return null
                readTotal += r
            }
            out.write(buf, 0, readTotal)
            // Consume CRLF after chunk data
            val crlf = readAsciiLine(input) ?: return null
            if (crlf.isNotEmpty()) return null
        }
        return out.toString(StandardCharsets.UTF_8.name())
    }

    private fun readAsciiLine(input: BufferedInputStream): String? {
        val line = ByteArrayOutputStream()
        while (true) {
            val b = input.read()
            if (b == -1) return if (line.size() == 0) null else line.toString(StandardCharsets.US_ASCII.name())
            if (b == '\n'.code) break
            if (b != '\r'.code) {
                line.write(b)
                if (line.size() > MAX_HEADER_BYTES) return null
            }
        }
        return line.toString(StandardCharsets.US_ASCII.name())
    }

    private data class HttpRequest(
        val method: String,
        val path: String,
        val headers: Map<String, String>,
        val body: String
    )

    private data class HttpResponse(
        val statusCode: Int,
        val reason: String,
        val body: String
    )

    companion object {
        const val DEFAULT_PORT = 47832
        const val TOKEN_HEADER = "X-FastDeploy-Token"
        private const val MAX_HEADER_BYTES = 16 * 1024
        private const val MAX_BODY_BYTES = 256 * 1024

        private val STATUS_REGEX = Regex("^/v1/requests/([^/]+)/status$")
        private val CANCEL_REGEX = Regex("^/v1/requests/([^/]+)/cancel$")
        private val COMPLETE_REGEX = Regex("^/v1/requests/([^/]+)/complete$")
    }
}
