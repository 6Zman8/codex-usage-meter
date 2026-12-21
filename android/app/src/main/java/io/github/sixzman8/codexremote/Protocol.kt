package io.github.sixzman8.codexremote

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/** An address the app tries for a PC. */
data class Endpoint(val host: String, val port: Int)

/** Request signing of the v2 API (docs/PHONE_APP.md, "서명 API와 밖에서 쓰기"). */
object Signing {
    private val base64 = Base64.getUrlEncoder().withoutPadding()
    private val random = SecureRandom()

    /** 16 random bytes as 22 base64url characters; the meter takes 16 to 64. */
    fun nonce(): String = base64.encodeToString(ByteArray(16).also(random::nextBytes))

    /** base64url (no padding) HMAC-SHA256 of `method\npath\ntime\nnonce`, keyed with the token's UTF-8 bytes. */
    fun signature(token: String, method: String, path: String, time: Long, nonce: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(token.toByteArray(Charsets.UTF_8), "HmacSHA256"))
        return base64.encodeToString(mac.doFinal("$method\n$path\n$time\n$nonce".toByteArray(Charsets.UTF_8)))
    }
}

object Addresses {
    fun home(pc: Pc) = Endpoint(pc.host, pc.port)

    /** The last reported outside address; only a v2 meter is reachable from outside. */
    fun outside(pc: Pc): Endpoint? =
        if (pc.api < 2 || pc.publicHost.isEmpty() || pc.publicPort !in 1..65535) null else Endpoint(pc.publicHost, pc.publicPort)

    /**
     * The registered home-network address first, then the outside address. Without the nearby devices permission
     * ([homeAllowed] false) the home address is left out when there is an outside address to use instead.
     */
    fun order(pc: Pc, homeAllowed: Boolean = true): List<Endpoint> {
        val outside = outside(pc) ?: return listOf(home(pc))
        return if (homeAllowed) listOf(home(pc), outside) else listOf(outside)
    }

    /** True when the PC cannot be reached at all for lack of the nearby devices permission: it has no outside address. */
    fun homeBlocked(pc: Pc, homeAllowed: Boolean) = !homeAllowed && outside(pc) == null
}

/** The status field `wake` (meter 1.10.2+): whether the PC can be woken by a magic packet. */
object Wake {
    const val READY = "ready"
    const val WIRELESS = "wireless"
    const val UNARMED = "unarmed"

    /** A known value, or `""` (unknown) for anything else. */
    fun clean(value: String): String = value.takeIf { it == READY || it == WIRELESS || it == UNARMED } ?: ""

    /** The last stored `wake` must be ready; a PC whose meter never sent `wake` (1.10.1 and older) is judged by its MAC. */
    fun possible(pc: Pc): Boolean = pc.mac.isNotEmpty() && (pc.wake == null || pc.wake == READY)
}

/** Wake-on-LAN: the magic packet and where the app sends it. */
object WakeOnLan {
    const val PORT = 9
    const val BROADCAST = "255.255.255.255"
    const val SEND_COUNT = 3
    const val SEND_INTERVAL_MS = 1000L
    /** After the first quick ones the packet goes on for the whole wait: a PC that is still shutting down misses them. */
    const val RESEND_INTERVAL_MS = 2000L

    /** The pause after the [sent]th packet of a wake. */
    fun gapAfter(sent: Int): Long = if (sent < SEND_COUNT) SEND_INTERVAL_MS else RESEND_INTERVAL_MS

    private val macPattern = Regex("^[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}$")

    /** The six bytes of `AA:BB:CC:DD:EE:FF` (also with `-`), or null when [text] is no MAC. */
    fun parseMac(text: String): ByteArray? {
        if (!macPattern.matches(text)) return null
        return text.split(':', '-').map { it.toInt(16).toByte() }.toByteArray()
    }

    /** 0xFF six times, then the MAC sixteen times: 102 bytes. */
    fun packet(mac: String): ByteArray? {
        val bytes = parseMac(mac) ?: return null
        return ByteArray(6) { 0xFF.toByte() } + (1..16).flatMap { bytes.asList() }
    }

    /** The home network's broadcast address, and the outside address's wake port when the meter reported one. */
    fun targets(pc: Pc): List<Endpoint> {
        val broadcast = Endpoint(BROADCAST, PORT)
        if (pc.publicHost.isEmpty() || pc.wakePort !in 1..65535) return listOf(broadcast)
        return listOf(broadcast, Endpoint(pc.publicHost, pc.wakePort))
    }

    /** One UDP datagram to every target; a target that cannot be reached (no network, unknown name) is skipped. */
    suspend fun send(packet: ByteArray, targets: List<Endpoint>) = withContext(Dispatchers.IO) {
        try {
            DatagramSocket().use { socket ->
                socket.broadcast = true
                for (target in targets) {
                    try {
                        socket.send(DatagramPacket(packet, packet.size, InetAddress.getByName(target.host), target.port))
                    } catch (_: IOException) {
                    } catch (_: SecurityException) {
                    }
                }
            }
        } catch (_: IOException) {
        } catch (_: SecurityException) {
        }
    }
}

/** Reads the meter's JSON answers. */
object RemoteStatus {
    private val hostPattern = Regex("^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$")

    /** A 200 answer: `status` must be `ok`; the v2 fields are optional and ignored when malformed. Null for anything else. */
    fun parse(body: String): RemoteResult.Ok? {
        val json = try {
            JSONObject(body)
        } catch (_: Exception) {
            return null
        }
        if (json.string("status") != "ok") return null
        val mac = json.string("mac").let { text -> WakeOnLan.parseMac(text)?.joinToString(":") { "%02X".format(it) } ?: "" }
        val publicHost = json.string("publicHost").takeIf { hostPattern.matches(it) } ?: ""
        return RemoteResult.Ok(
            id = json.string("id"),
            name = json.string("name"),
            api = json.optInt("api", 0),
            mac = mac,
            publicHost = publicHost,
            publicPort = if (publicHost.isEmpty()) 0 else json.optInt("publicPort", 0).takeIf { it in 1..65535 } ?: 0,
            wakePort = if (publicHost.isEmpty()) 0 else json.optInt("wakePort", 0).takeIf { it in 1..65535 } ?: 0,
            screen = if (json.has("screen")) json.string("screen").takeIf { it == "on" || it == "off" } ?: "" else null,
            wake = if (json.has("wake")) Wake.clean(json.string("wake")) else null,
        )
    }

    /** A 409 answer: the PC's clock is off by more than 300 s (`clock`, with the PC's time), or the nonce was used before (`replay`); null for anything else. */
    fun parseConflict(body: String): RemoteResult? {
        val json = try {
            JSONObject(body)
        } catch (_: Exception) {
            return null
        }
        return when (json.string("status")) {
            "clock" -> RemoteResult.ClockSkew(json.optLong("time", 0))
            "replay" -> RemoteResult.Replay
            else -> null
        }
    }

    /** A `/s/` 404 means the link was renewed only when its body is `{"status":"link","id":<this PC's id>}`. */
    fun isLinkOf(body: String, pcId: String): Boolean {
        val json = try {
            JSONObject(body)
        } catch (_: Exception) {
            return false
        }
        return json.string("status") == "link" && json.string("id") == pcId
    }

    private fun JSONObject.string(key: String): String = if (isNull(key)) "" else optString(key)
}
