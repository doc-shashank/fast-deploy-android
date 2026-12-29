package com.quartztech.fastdeploy.data.source.bridge

import com.quartztech.fastdeploy.data.model.ApprovalStatus
import com.quartztech.fastdeploy.data.model.BridgeRequestAction
import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test
import java.io.BufferedReader
import java.io.IOException
import java.io.InputStreamReader
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URL
import java.nio.charset.StandardCharsets
import java.util.concurrent.ConcurrentHashMap

class LocalBridgeServerTest {

    private lateinit var handler: FakeBridgeHandler
    private lateinit var server: LocalBridgeServer

    @Before
    fun setUp() {
        handler = FakeBridgeHandler(token = "secret-nonce-123")
        server = LocalBridgeServer(port = 0, appVersion = "0.0.1", handler = handler)
        server.start()
    }

    @After
    fun tearDown() {
        server.stop()
    }

    @Test
    fun healthEndpoint_returnsOkAndVersionWithoutAuth() {
        val (code, body) = httpRequest("GET", "/health")
        assertEquals(200, code)
        val json = JSONObject(body)
        assertEquals("ok", json.getString("status"))
        assertEquals("0.0.1", json.getString("version"))
    }

    @Test
    fun requestEndpoints_rejectMissingOrInvalidToken() {
        val payload = JSONObject()
            .put("requestId", "req-unauth")
            .put("packageName", "com.example.test")
            .toString()

        val (codeMissing, _) = httpRequest("POST", "/v1/requests", body = payload)
        assertEquals(401, codeMissing)

        val (codeWrong, _) = httpRequest("POST", "/v1/requests", token = "wrong", body = payload)
        assertEquals(401, codeWrong)
    }

    @Test
    fun fullApprovalAndCompletionLifecycle_worksEndToEnd() {
        val payload = JSONObject()
            .put("requestId", "req-42")
            .put("packageName", "com.example.demo")
            .put("appLabel", "Demo")
            .put("versionName", "1.0.0")
            .put("versionCode", 1)
            .put("fileSizeBytes", 4096)
            .put("sha256", "abcdef0123456789")
            .put("hostName", "DEV-PC")
            .put("timeoutSeconds", 60)
            .put("requestedAtUtc", "2026-12-29T10:00:00Z")
            .toString()

        val (postCode, postBody) = httpRequest("POST", "/v1/requests", token = "secret-nonce-123", body = payload)
        assertEquals(202, postCode)
        assertEquals("pending", JSONObject(postBody).getString("status"))

        handler.statuses["req-42"] = ApprovalStatus.APPROVED
        val (statusCode, statusBody) = httpRequest("GET", "/v1/requests/req-42/status", token = "secret-nonce-123")
        assertEquals(200, statusCode)
        assertEquals("approved", JSONObject(statusBody).getString("status"))

        val completeJson = JSONObject()
            .put("success", true)
            .put("adbOutput", "Success")
            .put("installedAtUtc", "2026-12-29T10:00:05Z")
            .toString()
        val (completeCode, _) = httpRequest("POST", "/v1/requests/req-42/complete", token = "secret-nonce-123", body = completeJson)
        assertEquals(200, completeCode)
        assertNotNull(handler.completed["req-42"])
        assertTrue(handler.completed["req-42"]!!.success)
    }

    @Test
    fun cancelEndpoint_transitionsRequestToCancelled() {
        handler.statuses["req-cancel"] = ApprovalStatus.PENDING
        val (code, _) = httpRequest("POST", "/v1/requests/req-cancel/cancel", token = "secret-nonce-123")
        assertEquals(200, code)
        assertEquals(ApprovalStatus.CANCELLED, handler.statuses["req-cancel"])
    }

    @Test
    fun chunkedTransferEncoding_requestAndCompleteBodiesAreParsedCorrectly() {
        val payload = JSONObject()
            .put("requestId", "req-chunked")
            .put("packageName", "com.example.chunked")
            .put("appLabel", "Chunked App")
            .put("versionName", "1.2.3")
            .put("versionCode", 12)
            .put("fileSizeBytes", 2048)
            .put("sha256", "0123456789abcdef")
            .put("hostName", "CHUNK-PC")
            .put("timeoutSeconds", 45)
            .put("requestedAtUtc", "2026-12-29T10:00:00Z")
            .toString()

        val (postCode, postBody) = sendRawChunkedPost("/v1/requests", "secret-nonce-123", payload)
        assertEquals("Expected 202 Accepted for chunked POST /v1/requests, got $postCode: $postBody", 202, postCode)
        assertEquals("pending", JSONObject(postBody).getString("status"))
        assertEquals("com.example.chunked", handler.received["req-chunked"]?.packageName)

        val completeJson = JSONObject()
            .put("success", true)
            .put("adbOutput", "Success")
            .put("installedAtUtc", "2026-12-29T10:00:05Z")
            .toString()
        val (completeCode, completeBody) = sendRawChunkedPost("/v1/requests/req-chunked/complete", "secret-nonce-123", completeJson)
        assertEquals("Expected 200 OK for chunked POST /complete, got $completeCode: $completeBody", 200, completeCode)
        assertNotNull(handler.completed["req-chunked"])
        assertTrue(handler.completed["req-chunked"]!!.success)
    }

    @Test
    fun start_whenPortAlreadyBound_resetsRunningFlagAndAllowsSubsequentStart() {
        val occupier = ServerSocket(0, 16, InetAddress.getLoopbackAddress())
        val occupiedPort = occupier.localPort
        val contendedServer = LocalBridgeServer(port = occupiedPort, appVersion = "0.0.1", handler = handler)

        try {
            try {
                contendedServer.start()
                fail("Expected IOException when port $occupiedPort is already bound")
            } catch (_: IOException) {
                // Expected bind failure
            }

            assertFalse("isRunning must be reset to false after bind failure", contendedServer.isRunning)

            occupier.close()

            contendedServer.start()
            assertTrue("Server should start successfully once port is free", contendedServer.isRunning)

            val conn = (URL("http://127.0.0.1:$occupiedPort/health").openConnection() as HttpURLConnection).apply {
                requestMethod = "GET"
                connectTimeout = 3000
                readTimeout = 3000
            }
            assertEquals(200, conn.responseCode)
            conn.disconnect()
        } finally {
            try { occupier.close() } catch (_: Exception) {}
            contendedServer.stop()
        }
    }

    @Test
    fun cancelEndpoint_unknownRequestId_returns404() {
        val (code, _) = httpRequest("POST", "/v1/requests/unknown-id/cancel", token = "secret-nonce-123")
        assertEquals(404, code)
    }

    @Test
    fun uninstallAndLogcatActions_whenAutoApproved_return200Immediately() {
        handler.nextStatus = ApprovalStatus.APPROVED

        val uninstallPayload = JSONObject()
            .put("action", "uninstall")
            .put("requestId", "req-uninst-1")
            .put("packageName", "com.example.old")
            .put("keepData", true)
            .put("hostName", "DEV-PC")
            .toString()

        val (uCode, uBody) = httpRequest("POST", "/v1/requests", token = "secret-nonce-123", body = uninstallPayload)
        assertEquals(200, uCode)
        assertEquals("approved", JSONObject(uBody).getString("status"))
        assertEquals(BridgeRequestAction.UNINSTALL, handler.received["req-uninst-1"]?.action)
        assertTrue(handler.received["req-uninst-1"]?.keepData == true)

        val logcatPayload = JSONObject()
            .put("action", "logcat")
            .put("requestId", "req-log-1")
            .put("packageName", "")
            .put("filterSummary", "level:W+ | mode:snapshot(50)")
            .put("follow", false)
            .put("hostName", "DEV-PC")
            .toString()

        val (lCode, lBody) = httpRequest("POST", "/v1/requests", token = "secret-nonce-123", body = logcatPayload)
        assertEquals(200, lCode)
        assertEquals("approved", JSONObject(lBody).getString("status"))
        assertEquals(BridgeRequestAction.LOGCAT, handler.received["req-log-1"]?.action)
        assertEquals("level:W+ | mode:snapshot(50)", handler.received["req-log-1"]?.filterSummary)
    }

    private fun sendRawChunkedPost(path: String, token: String, body: String): Pair<Int, String> {
        val bodyBytes = body.toByteArray(StandardCharsets.UTF_8)
        val splitAt = (bodyBytes.size / 2).coerceAtLeast(1)
        val chunk1 = bodyBytes.copyOfRange(0, splitAt)
        val chunk2 = bodyBytes.copyOfRange(splitAt, bodyBytes.size)

        Socket("127.0.0.1", server.boundPort).use { socket ->
            socket.soTimeout = 3000
            val out = socket.getOutputStream()
            val headers = buildString {
                append("POST $path HTTP/1.1\r\n")
                append("Host: 127.0.0.1:${server.boundPort}\r\n")
                append("${LocalBridgeServer.TOKEN_HEADER}: $token\r\n")
                append("Content-Type: application/json; charset=utf-8\r\n")
                append("Transfer-Encoding: chunked\r\n")
                append("Connection: close\r\n")
                append("\r\n")
            }
            out.write(headers.toByteArray(StandardCharsets.US_ASCII))
            out.write("${chunk1.size.toString(16)}\r\n".toByteArray(StandardCharsets.US_ASCII))
            out.write(chunk1)
            out.write("\r\n".toByteArray(StandardCharsets.US_ASCII))
            if (chunk2.isNotEmpty()) {
                out.write("${chunk2.size.toString(16)}\r\n".toByteArray(StandardCharsets.US_ASCII))
                out.write(chunk2)
                out.write("\r\n".toByteArray(StandardCharsets.US_ASCII))
            }
            out.write("0\r\n\r\n".toByteArray(StandardCharsets.US_ASCII))
            out.flush()

            val reader = BufferedReader(InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8))
            val statusLine = reader.readLine() ?: return 0 to ""
            val statusCode = statusLine.split(' ').getOrNull(1)?.toIntOrNull() ?: 0
            while (true) {
                val line = reader.readLine() ?: break
                if (line.isEmpty()) break
            }
            val respBody = reader.readText()
            return statusCode to respBody
        }
    }

    private fun httpRequest(
        method: String,
        path: String,
        token: String? = null,
        body: String? = null
    ): Pair<Int, String> {
        val conn = (URL("http://127.0.0.1:${server.boundPort}$path").openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = 3000
            readTimeout = 3000
            if (token != null) setRequestProperty(LocalBridgeServer.TOKEN_HEADER, token)
            if (body != null) {
                doOutput = true
                setRequestProperty("Content-Type", "application/json")
                outputStream.use { it.write(body.toByteArray(StandardCharsets.UTF_8)) }
            }
        }
        val code = conn.responseCode
        val stream = if (code in 200..299) conn.inputStream else conn.errorStream
        val text = stream?.bufferedReader(StandardCharsets.UTF_8)?.use { it.readText() } ?: ""
        conn.disconnect()
        return code to text
    }

    private class FakeBridgeHandler(private val token: String) : LocalBridgeServer.BridgeRequestHandler {
        val statuses = ConcurrentHashMap<String, ApprovalStatus>()
        val received = ConcurrentHashMap<String, IncomingInstallRequest>()
        val completed = ConcurrentHashMap<String, CompleteInstallPayload>()
        var nextStatus: ApprovalStatus = ApprovalStatus.PENDING

        override fun expectedToken(): String = token
        override fun onIncomingRequest(request: IncomingInstallRequest): ApprovalStatus {
            received[request.requestId] = request
            statuses[request.requestId] = nextStatus
            return nextStatus
        }
        override fun getRequestStatus(requestId: String): ApprovalStatus? = statuses[requestId]
        override fun onCancelRequest(requestId: String): Boolean {
            if (!statuses.containsKey(requestId)) return false
            statuses[requestId] = ApprovalStatus.CANCELLED
            return true
        }
        override fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload) {
            completed[requestId] = payload
        }
    }
}
