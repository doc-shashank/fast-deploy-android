package com.quartztech.fastdeploy.bridge

import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Minimal, zero-dependency HTTP/1.1 JSON server bound strictly to 127.0.0.1.
 * Tunneled by the FastDeploy CLI via `adb forward tcp:0 tcp:47832` and guarded
 * by a per-deploy ephemeral session token header (`X-FastDeploy-Token`).
 */
class LocalBridgeServer(
    private val port: Int = DEFAULT_PORT,
    private val appVersion: String = "0.0.1",
    private val handler: BridgeRequestHandler
) {
    interface BridgeRequestHandler {
        fun expectedToken(): String?
        fun onIncomingRequest(request: IncomingInstallRequest)
        fun getRequestStatus(requestId: String): ApprovalStatus?
        fun onCancelRequest(requestId: String)
        fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload)
    }

    private val running = AtomicBoolean(false)
    private var serverSocket: ServerSocket? = null
    private val executor = Executors.newCachedThreadPool()

    val boundPort: Int
        get() = serverSocket?.localPort ?: port

    val isRunning: Boolean
        get() = running.get()

    fun start() {
        if (!running.compareAndSet(false, true)) return

        val socket = ServerSocket(port, 16, InetAddress.getLoopbackAddress())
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
        if (!running.compareAndSet(true, false)) return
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
                val incoming = IncomingInstallRequest(
                    requestId = obj.getString("requestId"),
                    packageName = obj.getString("packageName"),
                    appLabel = obj.optString("appLabel", obj.getString("packageName")),
                    versionName = obj.optString("versionName", "unknown"),
                    versionCode = obj.optLong("versionCode", 0L),
                    fileSizeBytes = obj.optLong("fileSizeBytes", 0L),
                    sha256 = obj.optString("sha256", ""),
                    hostName = obj.optString("hostName", "Unknown Host"),
                    timeoutSeconds = obj.optInt("timeoutSeconds", 60),
                    requestedAtUtc = obj.optString("requestedAtUtc", "")
                )
                handler.onIncomingRequest(incoming)
                val resp = JSONObject()
                    .put("requestId", incoming.requestId)
                    .put("status", ApprovalStatus.PENDING.wireValue)
                    .toString()
                HttpResponse(202, "Accepted", resp)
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
            handler.onCancelRequest(requestId)
            return HttpResponse(200, "OK", """{"status":"cancelled"}""")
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

        val contentLength = headers["content-length"]?.toIntOrNull()?.coerceIn(0, MAX_BODY_BYTES) ?: 0
        val body = if (contentLength > 0) {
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

        return HttpRequest(method, path, headers, body)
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
