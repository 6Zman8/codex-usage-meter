package io.github.sixzman8.codexremote

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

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
}
