package io.github.sixzman8.codexremote

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL

/** [newer]: added after the signed API; meters answer it only through `/s/` requests, and older ones do not know it. */
enum class RemoteAction(val path: String, val newer: Boolean = false) {
    ScreenOff("screen-off"), ScreenOn("screen-on"), Sleep("sleep"), Restart("restart", newer = true), Shutdown("shutdown", newer = true)
}

sealed interface RemoteResult {
    /**
     * The meter answered ok. [id] and [name] are the meter's; actions answer with empty values.
     * The rest is the v2 status (docs/PHONE_APP.md): [api] 0 when absent, [mac] canonical or empty,
     * and the outside address with its ports, all empty/0 when the meter has 밖에서도 쓰기 off.
     */
    data class Ok(
        val id: String,
        val name: String,
        val api: Int = 0,
        val mac: String = "",
        val publicHost: String = "",
        val publicPort: Int = 0,
        val wakePort: Int = 0,
        /** The answer came through the outside address, not the registered home address. */
        val viaOutside: Boolean = false,
        /** The meter's screen state `on`, `off` or `""` (unknown); null when the meter does not report it (1.10.0 and older). */
        val screen: String? = null,
        /** `ready`, `wireless`, `unarmed` or `""` (unknown); null when the meter does not report it (1.10.1 and older). */
        val wake: String? = null,
    ) : RemoteResult
    /** The PC's link was renewed: a v1 404, or a v2 404 whose `link` body names this PC. */
    data object LinkChanged : RemoteResult
    /** A v1 meter answered with another HTTP error. */
    data class Refused(val code: Int) : RemoteResult
    /** 409 `clock`: the PC's clock differs from the phone's by more than 300 s; [pcTime] is the PC's Unix time. */
    data class ClockSkew(val pcTime: Long) : RemoteResult
    /** 409 `replay` even with a fresh nonce. */
    data object Replay : RemoteResult
    /** No answer: PC off or asleep, another network, or the meter's remote is off. */
    data object Unreachable : RemoteResult
    /** This PC's meter answered but does not know the action: it needs updating. */
    data object Unsupported : RemoteResult
}

fun clockSkewText(name: String) =
    "폰과 ${name}의 시계가 5분 넘게 차이 나서 요청을 보낼 수 없습니다. 폰의 설정에서 날짜·시간을 '자동'으로 켜고 PC의 시계도 맞춘 뒤 다시 시도해 주세요."

/**
 * The meter's phone API (docs/PHONE_APP.md). A meter that reported `api` >= 2 gets signed `/s/<pcId>/...` requests,
 * the others v1 `/r/<token>/...`; the home address is tried first, then the last reported outside address.
 */
object RemoteClient {
    private const val STATUS_TIMEOUT_MS = 2500
    private const val ACTION_TIMEOUT_MS = 6000
    private const val MAX_BODY = 16 * 1024

    /** [homeAllowed] is false while the nearby devices permission is missing: only the outside address is used then. */
    suspend fun status(pc: Pc, homeAllowed: Boolean = true): RemoteResult = call(pc, homeAllowed, "status", "GET", STATUS_TIMEOUT_MS)

    suspend fun send(pc: Pc, action: RemoteAction, homeAllowed: Boolean = true): RemoteResult =
        if (action.newer && pc.api < 2) RemoteResult.Unsupported else call(pc, homeAllowed, action.path, "POST", ACTION_TIMEOUT_MS, action.newer)

    /** Tells a woken PC a person woke it; v2 meters only. */
    suspend fun wake(pc: Pc, homeAllowed: Boolean = true): RemoteResult = call(pc, homeAllowed, "wake", "POST", ACTION_TIMEOUT_MS)

    private suspend fun call(pc: Pc, homeAllowed: Boolean, resource: String, method: String, timeoutMs: Int, newer: Boolean = false): RemoteResult = withContext(Dispatchers.IO) {
        // A stranger's device on a foreign network may answer at the home address, so only this PC's own answers end the search.
        var refused: RemoteResult? = null
        val home = Addresses.home(pc)
        for (endpoint in Addresses.order(pc, homeAllowed)) {
            // A cancelled wake must not go on to the next address.
            ensureActive()
            // A home address that silently drops packets (phone outside) must not hold an action for its whole timeout.
            val connectMs = if (endpoint == home) minOf(timeoutMs, STATUS_TIMEOUT_MS) else timeoutMs
            when (val result = once(pc, endpoint, resource, method, connectMs, timeoutMs, newer)) {
                is RemoteResult.Ok -> return@withContext if (endpoint == home) result else result.copy(viaOutside = true)
                is RemoteResult.ClockSkew, RemoteResult.Replay, RemoteResult.LinkChanged, RemoteResult.Unsupported -> return@withContext result
                is RemoteResult.Refused -> if (refused == null) refused = result
                RemoteResult.Unreachable -> Unit
            }
        }
        refused ?: RemoteResult.Unreachable
    }

    /** A replayed nonce is retried once with a new one. */
    private fun once(pc: Pc, endpoint: Endpoint, resource: String, method: String, connectMs: Int, readMs: Int, newer: Boolean): RemoteResult {
        val first = request(pc, endpoint, resource, method, connectMs, readMs, newer)
        return if (first == RemoteResult.Replay) request(pc, endpoint, resource, method, connectMs, readMs, newer) else first
    }

    private fun request(pc: Pc, endpoint: Endpoint, resource: String, method: String, connectMs: Int, readMs: Int, newer: Boolean = false): RemoteResult {
        val signed = pc.api >= 2
        val path = if (signed) "/s/${pc.id}/$resource" else "/r/${pc.token}/$resource"
        val connection = try {
            URL("http", endpoint.host, endpoint.port, path).openConnection() as HttpURLConnection
        } catch (_: IOException) {
            return RemoteResult.Unreachable
        }
        return try {
            connection.requestMethod = method
            connection.connectTimeout = connectMs
            connection.readTimeout = readMs
            connection.useCaches = false
            connection.instanceFollowRedirects = false
            connection.setRequestProperty("X-Codex-Remote", "1")
            if (signed) {
                val time = System.currentTimeMillis() / 1000
                val nonce = Signing.nonce()
                connection.setRequestProperty("X-Codex-Time", time.toString())
                connection.setRequestProperty("X-Codex-Nonce", nonce)
                connection.setRequestProperty("X-Codex-Signature", Signing.signature(pc.token, method, path, time, nonce))
            }
            // The meter answers one request per connection.
            connection.setRequestProperty("Connection", "close")
            if (method == "POST") {
                // The meter rejects request bodies; an explicit zero length keeps the POST body-less.
                connection.doOutput = true
                connection.setFixedLengthStreamingMode(0)
                connection.outputStream.close()
            }
            val code = connection.responseCode
            if (code == HttpURLConnection.HTTP_OK) {
                val ok = RemoteStatus.parse(connection.inputStream.use { readLimited(it) })
                return ok ?: if (signed) RemoteResult.Unreachable else RemoteResult.Refused(code)
            }
            if (!signed) return if (code == HttpURLConnection.HTTP_NOT_FOUND) RemoteResult.LinkChanged else RemoteResult.Refused(code)
            // Any answer that is not this PC's own (another device's 404, HTML, an unknown code) counts as no answer at this address.
            val body = connection.errorStream?.use { readLimited(it) }.orEmpty()
            when (code) {
                HttpURLConnection.HTTP_NOT_FOUND -> when {
                    RemoteStatus.isLinkOf(body, pc.id) -> RemoteResult.LinkChanged
                    // An older meter refuses a newer action before the signature check; only this PC's own status tells it from another device's 404.
                    newer && request(pc, endpoint, "status", "GET", connectMs, readMs).let { it is RemoteResult.Ok && it.id == pc.id } -> RemoteResult.Unsupported
                    else -> RemoteResult.Unreachable
                }
                HttpURLConnection.HTTP_CONFLICT -> RemoteStatus.parseConflict(body) ?: RemoteResult.Unreachable
                else -> RemoteResult.Unreachable
            }
        } catch (_: IOException) {
            RemoteResult.Unreachable
        } catch (_: SecurityException) {
            // Raised instead of a timeout on some builds when local network access is not allowed.
            RemoteResult.Unreachable
        } finally {
            connection.disconnect()
        }
    }

    private fun readLimited(input: InputStream): String {
        val bytes = input.readNBytesCompat(MAX_BODY)
        return bytes.toString(Charsets.UTF_8)
    }

    private fun InputStream.readNBytesCompat(limit: Int): ByteArray {
        val out = java.io.ByteArrayOutputStream()
        val buffer = ByteArray(4096)
        while (out.size() < limit) {
            val read = read(buffer, 0, minOf(buffer.size, limit - out.size()))
            if (read < 0) break
            out.write(buffer, 0, read)
        }
        return out.toByteArray()
    }
}

/** HTTPS downloads of the release manifest and APK. */
object UpdateClient {
    private const val TIMEOUT_MS = 15000
    private const val MAX_APK_BYTES = 200L * 1024 * 1024

    suspend fun fetchManifest(baseUrl: String): UpdateInfo? = withContext(Dispatchers.IO) {
        val connection = open(baseUrl + Updates.MANIFEST_FILE)
        try {
            if (connection.responseCode != HttpURLConnection.HTTP_OK) return@withContext null
            Updates.parse(connection.inputStream.use { it.readBytes().toString(Charsets.UTF_8) })
        } finally {
            connection.disconnect()
        }
    }

    /** Streams the APK to [target], reporting 0–100; throws IOException on any failure. */
    suspend fun download(baseUrl: String, target: File, progress: (Int) -> Unit) = withContext(Dispatchers.IO) {
        val connection = open(baseUrl + Updates.APK_FILE)
        try {
            if (connection.responseCode != HttpURLConnection.HTTP_OK) throw IOException("HTTP ${connection.responseCode}")
            val total = connection.contentLengthLong
            target.parentFile?.mkdirs()
            connection.inputStream.use { input ->
                target.outputStream().use { output ->
                    val buffer = ByteArray(64 * 1024)
                    var done = 0L
                    var shown = -1
                    while (true) {
                        val read = input.read(buffer)
                        if (read < 0) break
                        done += read
                        if (done > MAX_APK_BYTES) throw IOException("too large")
                        output.write(buffer, 0, read)
                        if (total > 0) {
                            val percent = (done * 100 / total).toInt().coerceIn(0, 100)
                            if (percent != shown) {
                                shown = percent
                                progress(percent)
                            }
                        }
                    }
                }
            }
        } finally {
            connection.disconnect()
        }
    }

    private fun open(url: String): HttpURLConnection = (URL(url).openConnection() as HttpURLConnection).apply {
        connectTimeout = TIMEOUT_MS
        readTimeout = TIMEOUT_MS
        useCaches = false
        instanceFollowRedirects = true
    }
}
