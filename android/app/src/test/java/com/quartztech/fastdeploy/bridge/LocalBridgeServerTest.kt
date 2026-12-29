package com.quartztech.fastdeploy.bridge

import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.net.HttpURLConnection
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

        val (statusCode1, statusBody1) = httpRequest("GET", "/v1/requests/req-42/status", token = "secret-nonce-123")
        assertEquals(200, statusCode1)
        assertEquals("pending", JSONObject(statusBody1).getString("status"))

        handler.statuses["req-42"] = ApprovalStatus.APPROVED
        val (statusCode2, statusBody2) = httpRequest("GET", "/v1/requests/req-42/status", token = "secret-nonce-123")
        assertEquals(200, statusCode2)
        assertEquals("approved", JSONObject(statusBody2).getString("status"))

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
            if (token != null) {
                setRequestProperty(LocalBridgeServer.TOKEN_HEADER, token)
            }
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
        val completed = ConcurrentHashMap<String, CompleteInstallPayload>()

        override fun expectedToken(): String = token
        override fun onIncomingRequest(request: IncomingInstallRequest) {
            statuses[request.requestId] = ApprovalStatus.PENDING
        }
        override fun getRequestStatus(requestId: String): ApprovalStatus? = statuses[requestId]
        override fun onCancelRequest(requestId: String) {
            statuses[requestId] = ApprovalStatus.CANCELLED
        }
        override fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload) {
            completed[requestId] = payload
        }
    }
}
