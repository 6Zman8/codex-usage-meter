package io.github.sixzman8.codexremote

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.concurrent.thread

class ProtocolTest {
    private val v2 = Pc(
        "Ab_9-xYz012", "PC", false, "192.168.0.107", 43130, "AbCdEfGhIjKlMnOpQrStUv",
        api = 2, mac = "AA:BB:CC:DD:EE:FF", publicHost = "home.example.org", publicPort = 43131, wakePort = 43131,
    )

    @Test
    fun signatureMatchesTheSpecVector() {
        assertEquals(
            "HxqTnkblh2EyT5-f7FBMvGsXUrWkx5iuMasd3h3PO3g",
            Signing.signature("AbCdEfGhIjKlMnOpQrStUv", "POST", "/s/Ab_9-xYz012/sleep", 1760000000, "q1w2e3r4t5y6u7i8"),
        )
    }

    @Test
    fun aNonceIsFreshBase64UrlOfAllowedLength() {
        val a = Signing.nonce()
        val b = Signing.nonce()
        assertNotEquals(a, b)
        assertTrue(a.length in 16..64 && Regex("[A-Za-z0-9_-]+").matches(a))
    }

    @Test
    fun homeAddressComesBeforeTheReportedOutsideAddressWithItsOwnPort() {
        assertEquals(listOf(Endpoint("192.168.0.107", 43130), Endpoint("home.example.org", 43131)), Addresses.order(v2))
    }

    @Test
    fun onlyTheHomeAddressWithoutAnOutsideAddressOrBeforeV2() {
        assertEquals(listOf(Endpoint("192.168.0.107", 43130)), Addresses.order(v2.copy(publicHost = "", publicPort = 0, wakePort = 0)))
        assertEquals(listOf(Endpoint("192.168.0.107", 43130)), Addresses.order(v2.copy(api = 0)))
    }

    @Test
    fun withoutTheNearbyDevicesPermissionOnlyTheOutsideAddressIsUsed() {
        assertEquals(listOf(Endpoint("home.example.org", 43131)), Addresses.order(v2, homeAllowed = false))
        assertEquals(false, Addresses.homeBlocked(v2, homeAllowed = false))
    }

    @Test
    fun aPcWithoutAnOutsideAddressIsBlockedWithoutThePermission() {
        val homeOnly = v2.copy(publicHost = "", publicPort = 0, wakePort = 0)
        assertEquals(true, Addresses.homeBlocked(homeOnly, homeAllowed = false))
        assertEquals(false, Addresses.homeBlocked(homeOnly, homeAllowed = true))
        assertEquals(true, Addresses.homeBlocked(v2.copy(api = 0), homeAllowed = false))
    }

    @Test
    fun magicPacketIs102BytesOfSixFFAndSixteenMacs() {
        val packet = WakeOnLan.packet("AA:BB:CC:DD:EE:FF")!!
        assertEquals(102, packet.size)
        val mac = byteArrayOf(0xAA.toByte(), 0xBB.toByte(), 0xCC.toByte(), 0xDD.toByte(), 0xEE.toByte(), 0xFF.toByte())
        assertArrayEquals(ByteArray(6) { 0xFF.toByte() }, packet.copyOfRange(0, 6))
        for (i in 0 until 16) assertArrayEquals(mac, packet.copyOfRange(6 + i * 6, 12 + i * 6))
        assertArrayEquals(packet, WakeOnLan.packet("aa-bb-cc-dd-ee-ff"))
    }

    @Test
    fun anInvalidMacGivesNoPacket() {
        assertNull(WakeOnLan.packet(""))
        assertNull(WakeOnLan.packet("AA:BB:CC:DD:EE"))
        assertNull(WakeOnLan.packet("GG:BB:CC:DD:EE:FF"))
    }

    @Test
    fun wakePacketsGoToTheBroadcastAddressAndTheReportedWakePort() {
        assertEquals(listOf(Endpoint("255.255.255.255", 9), Endpoint("home.example.org", 43131)), WakeOnLan.targets(v2))
        assertEquals(listOf(Endpoint("255.255.255.255", 9)), WakeOnLan.targets(v2.copy(publicHost = "", wakePort = 0)))
    }

    @Test
    fun statusKeepsTheV2Fields() {
        val ok = RemoteStatus.parse(
            """{"status":"ok","id":"Ab_9-xYz012","name":"데스크톱","version":"1.9.30","api":2,"mac":"aa:bb:cc:dd:ee:ff","publicHost":"home.example.org","publicPort":43131,"wakePort":43131}""",
        )
        assertEquals(RemoteResult.Ok("Ab_9-xYz012", "데스크톱", 2, "AA:BB:CC:DD:EE:FF", "home.example.org", 43131, 43131), ok)
    }

    @Test
    fun aV1StatusHasNoApiAndNoOutsideAddress() {
        assertEquals(
            RemoteResult.Ok("id1", "PC"),
            RemoteStatus.parse("""{"status":"ok","id":"id1","name":"PC","version":"1.9.0"}"""),
        )
    }

    @Test
    fun anOffOutsideAddressAndAnUnknownMacAreEmpty() {
        val ok = RemoteStatus.parse("""{"status":"ok","id":"i","name":"n","api":2,"mac":"","publicHost":"","publicPort":0,"wakePort":0}""")
        assertEquals(RemoteResult.Ok("i", "n", 2), ok)
    }

    @Test
    fun malformedOutsideValuesAreDropped() {
        val ok = RemoteStatus.parse("""{"status":"ok","id":"i","name":"n","api":2,"mac":"zz","publicHost":"bad host/","publicPort":43131,"wakePort":70000}""")
        assertEquals(RemoteResult.Ok("i", "n", 2), ok)
    }

    @Test
    fun aStatusThatIsNotOkOrNotJsonIsNotAnAnswer() {
        assertNull(RemoteStatus.parse("""{"status":"clock"}"""))
        assertNull(RemoteStatus.parse("<html>"))
    }

    @Test
    fun conflictsAreClockOrReplay() {
        assertEquals(RemoteResult.ClockSkew(1760000123), RemoteStatus.parseConflict("""{"status":"clock","time":1760000123}"""))
        assertEquals(RemoteResult.Replay, RemoteStatus.parseConflict("""{"status":"replay"}"""))
        assertNull(RemoteStatus.parseConflict("nope"))
        assertNull(RemoteStatus.parseConflict("""{"status":"busy"}"""))
    }

    @Test
    fun onlyALinkBodyNamingThisPcIsALinkChange() {
        assertTrue(RemoteStatus.isLinkOf("""{"status":"link","id":"Ab_9-xYz012"}""", "Ab_9-xYz012"))
        assertFalse(RemoteStatus.isLinkOf("""{"status":"link","id":"someoneElse"}""", "Ab_9-xYz012"))
        assertFalse(RemoteStatus.isLinkOf("""{"status":"link"}""", "Ab_9-xYz012"))
        assertFalse(RemoteStatus.isLinkOf("""{"status":"error","id":"Ab_9-xYz012"}""", "Ab_9-xYz012"))
        assertFalse(RemoteStatus.isLinkOf("<html><body>404 Not Found</body></html>", "Ab_9-xYz012"))
        assertFalse(RemoteStatus.isLinkOf("", "Ab_9-xYz012"))
    }

    @Test
    fun theWakeFieldIsAKnownValueUnknownOrNotReported() {
        fun wake(field: String) = RemoteStatus.parse("""{"status":"ok","id":"i","name":"n","api":2$field}""")?.wake
        assertEquals("ready", wake(""","wake":"ready""""))
        assertEquals("wireless", wake(""","wake":"wireless""""))
        assertEquals("unarmed", wake(""","wake":"unarmed""""))
        assertEquals("", wake(""","wake":"maybe""""))
        assertNull(wake(""))
    }

    @Test
    fun theScreenStateIsOnOffUnknownOrNotReported() {
        fun screen(field: String) = RemoteStatus.parse("""{"status":"ok","id":"i","name":"n","api":2$field}""")?.screen
        assertEquals("off", screen(""","screen":"off""""))
        assertEquals("on", screen(""","screen":"on""""))
        assertEquals("", screen(""","screen":"""""))
        assertEquals("", screen(""","screen":"dimmed""""))
        assertNull(screen(""))
    }

    @Test
    fun clockSkewIsAClearKoreanMessageAndItsOwnLinkState() {
        assertTrue(clockSkewText("데스크톱").contains("시계"))
        assertEquals(Link.ClockSkew, LinkRules.afterStatus("i", RemoteResult.ClockSkew(1), Link.Online, fromPoll = true, missedBefore = false))
    }

    @Test
    fun restartAndShutdownAreSignedPostsToTheirOwnPaths() {
        Stub { 200 to """{"status":"ok"}""" }.use { stub ->
            val pc = v2.copy(host = "127.0.0.1", port = stub.port, publicHost = "", publicPort = 0, wakePort = 0)
            for ((action, path) in listOf(RemoteAction.Restart to "/s/Ab_9-xYz012/restart", RemoteAction.Shutdown to "/s/Ab_9-xYz012/shutdown")) {
                assertTrue(runBlocking { RemoteClient.send(pc, action) } is RemoteResult.Ok)
                val (line, headers) = stub.requests.last()
                assertEquals("POST $path", line)
                assertEquals("1", headers["x-codex-remote"])
                val time = headers.getValue("x-codex-time").toLong()
                assertEquals(Signing.signature(pc.token, "POST", path, time, headers.getValue("x-codex-nonce")), headers["x-codex-signature"])
            }
            assertEquals(2, stub.requests.size)
        }
    }

    @Test
    fun anOlderMeterNeedsUpdatingButAnotherDevicesNotFoundIsNoAnswer() {
        fun sendTo(statusId: String?): Pair<RemoteResult, List<String>> = Stub { path ->
            if (path.endsWith("/status") && statusId != null) 200 to """{"status":"ok","id":"$statusId","name":"PC","api":2}""" else 404 to "not found"
        }.use { stub ->
            val pc = v2.copy(host = "127.0.0.1", port = stub.port, publicHost = "", publicPort = 0, wakePort = 0)
            runBlocking { RemoteClient.send(pc, RemoteAction.Restart) } to stub.requests.map { it.first }
        }
        assertEquals(RemoteResult.Unsupported to listOf("POST /s/Ab_9-xYz012/restart", "GET /s/Ab_9-xYz012/status"), sendTo("Ab_9-xYz012"))
        assertEquals(RemoteResult.Unreachable, sendTo("someoneElse").first)
        assertEquals(RemoteResult.Unreachable, sendTo(null).first)
        assertTrue(Buttons.updateMeterText("데스크톱").contains("업데이트"))
    }

    @Test
    fun aMeterBeforeTheSignedApiIsNotAskedToRestartOrShutDown() {
        Stub { 404 to "not found" }.use { stub ->
            val v1 = v2.copy(host = "127.0.0.1", port = stub.port, api = 0, publicHost = "", publicPort = 0, wakePort = 0)
            assertEquals(RemoteResult.Unsupported, runBlocking { RemoteClient.send(v1, RemoteAction.Shutdown) })
            assertTrue(stub.requests.isEmpty())
        }
    }

    /** A loopback HTTP server that answers each request with [answer] for its path and records the request line and headers. */
    private class Stub(private val answer: (String) -> Pair<Int, String>) : AutoCloseable {
        private val socket = ServerSocket(0, 8, InetAddress.getLoopbackAddress())
        val port: Int = socket.localPort
        val requests = CopyOnWriteArrayList<Pair<String, Map<String, String>>>()

        init {
            thread(isDaemon = true) {
                while (true) {
                    val client = try { socket.accept() } catch (_: IOException) { break }
                    client.use {
                        val reader = it.getInputStream().bufferedReader()
                        val (method, path) = (reader.readLine() ?: return@use).split(' ')
                        val headers = generateSequence { reader.readLine()?.takeIf { h -> h.isNotEmpty() } }
                            .associate { h -> h.substringBefore(':').lowercase() to h.substringAfter(':').trim() }
                        requests += "$method $path" to headers
                        val (code, body) = answer(path)
                        val bytes = body.toByteArray()
                        it.getOutputStream().write(
                            "HTTP/1.1 $code X\r\nContent-Type: application/json\r\nContent-Length: ${bytes.size}\r\nConnection: close\r\n\r\n".toByteArray() + bytes,
                        )
                    }
                }
            }
        }

        override fun close() = socket.close()
    }
}
