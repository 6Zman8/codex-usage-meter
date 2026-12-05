package io.github.sixzman8.codexremote

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PcListTest {
    private val desktop = PairingInfo("desktop0001", "192.168.0.107", 43130, "tokenDesktop0000000001")
    private val laptop = PairingInfo("laptop00001", "192.168.0.25", 43130, "tokenLaptop00000000001")

    private fun twoPcs(): List<Pc> = PcList.pair(PcList.pair(emptyList(), desktop).list, laptop).list

    @Test
    fun aNewPcStartsWithThePlaceholderName() {
        val result = PcList.pair(emptyList(), desktop)
        assertTrue(result.added)
        assertEquals(listOf(Pc(desktop.id, "PC", false, desktop.host, desktop.port, desktop.token)), result.list)
    }

    @Test
    fun rescanningAKnownPcUpdatesItsAddressAndKeepsItsNameAndPlace() {
        val renamed = PcList.rename(twoPcs(), desktop.id, "거실 PC")
        val moved = PairingInfo(desktop.id, "192.168.0.200", 50000, "tokenRenewed0000000001")
        val result = PcList.pair(renamed, moved)
        assertFalse(result.added)
        assertEquals(2, result.list.size)
        assertEquals(Pc(desktop.id, "거실 PC", true, "192.168.0.200", 50000, "tokenRenewed0000000001"), result.list[0])
        assertEquals(renamed[1], result.list[1])
    }

    @Test
    fun theMeterNameFillsThePlaceholderAndFollowsLaterMeterRenames() {
        var list = PcList.applyMeterName(twoPcs(), desktop.id, " 데스크톱 ")
        assertEquals("데스크톱", list[0].name)
        assertFalse(list[0].nameIsCustom)
        list = PcList.applyMeterName(list, desktop.id, "DESKTOP-NEW")
        assertEquals("DESKTOP-NEW", list[0].name)
        assertEquals("PC", list[1].name)
    }

    @Test
    fun theMeterNameNeverReplacesTheUsersName() {
        val list = PcList.rename(twoPcs(), laptop.id, "노트북")
        assertEquals(list, PcList.applyMeterName(list, laptop.id, "LAPTOP-123"))
    }

    @Test
    fun aBlankMeterNameChangesNothing() {
        val list = twoPcs()
        assertEquals(list, PcList.applyMeterName(list, desktop.id, "  "))
        assertEquals(list, PcList.applyMeterName(list, desktop.id, null))
    }

    @Test
    fun renameTrimsAndIgnoresBlankNames() {
        val list = PcList.rename(twoPcs(), desktop.id, "  데스크톱  ")
        assertEquals(Pc(desktop.id, "데스크톱", true, desktop.host, desktop.port, desktop.token), list[0])
        assertEquals(list, PcList.rename(list, desktop.id, "   "))
        assertEquals(PcList.MAX_NAME_LENGTH, PcList.rename(list, desktop.id, "가".repeat(50))[0].name.length)
    }

    @Test
    fun moveAndRemoveKeepTheRestInOrder() {
        val list = twoPcs()
        assertEquals(listOf(laptop.id, desktop.id), PcList.move(list, laptop.id, -1).map { it.id })
        assertEquals(listOf(laptop.id, desktop.id), PcList.move(list, desktop.id, 1).map { it.id })
        assertEquals(list, PcList.move(list, desktop.id, -1))
        assertEquals(list, PcList.move(list, laptop.id, 1))
        assertEquals(listOf(laptop.id), PcList.remove(list, desktop.id).map { it.id })
    }

    @Test
    fun theSavedListReadsBackUnchanged() {
        val list = PcList.rename(twoPcs(), laptop.id, "노트북 \"작업용\"")
        assertEquals(list, PcList.fromJson(PcList.toJson(list)))
    }

    @Test
    fun wakeIsStoredSavedAndKeptWhenAnOlderMeterOmitsIt() {
        val ready = PcList.applyMeterStatus(twoPcs(), desktop.id, RemoteResult.Ok(desktop.id, "d", 2, "AA:BB:CC:DD:EE:FF", wake = "ready"))
        assertEquals("ready", ready[0].wake)
        assertEquals(ready, PcList.fromJson(PcList.toJson(ready)))
        assertEquals("ready", PcList.applyMeterStatus(ready, desktop.id, RemoteResult.Ok(desktop.id, "d", 2))[0].wake)
        assertEquals("wireless", PcList.applyMeterStatus(ready, desktop.id, RemoteResult.Ok(desktop.id, "d", 2, wake = "wireless"))[0].wake)
        // A meter that has just started reports "" until it has read its card; that must not take 절전 해제 away.
        assertEquals("ready", PcList.applyMeterStatus(ready, desktop.id, RemoteResult.Ok(desktop.id, "d", 2, wake = ""))[0].wake)
        // A meter that never sent wake stays null, so the MAC decides; saving keeps that distinct from "" (unknown).
        val never = twoPcs()
        assertEquals(null, PcList.fromJson(PcList.toJson(never))[0].wake)
        val unknown = PcList.applyMeterStatus(never, desktop.id, RemoteResult.Ok(desktop.id, "d", 2, wake = ""))
        assertEquals("", PcList.fromJson(PcList.toJson(unknown))[0].wake)
    }

    @Test
    fun theMeterStatusIsStoredAndSurvivesSavingAndARescan() {
        val status = RemoteResult.Ok(desktop.id, "데스크톱", 2, "AA:BB:CC:DD:EE:FF", "home.example.org", 43131, 43131)
        val list = PcList.applyMeterStatus(twoPcs(), desktop.id, status)
        assertEquals(Pc(desktop.id, "데스크톱", false, desktop.host, desktop.port, desktop.token, 2, "AA:BB:CC:DD:EE:FF", "home.example.org", 43131, 43131), list[0])
        assertEquals(twoPcs()[1], list[1])
        assertEquals(list, PcList.fromJson(PcList.toJson(list)))
        val rescanned = PcList.pair(list, PairingInfo(desktop.id, "192.168.0.9", 43130, "tokenRenewed0000000001")).list[0]
        assertEquals("AA:BB:CC:DD:EE:FF", rescanned.mac)
        assertEquals(43131, rescanned.publicPort)
    }

    private fun withOutside() = PcList.applyMeterStatus(
        twoPcs(), desktop.id, RemoteResult.Ok(desktop.id, "d", 2, "AA:BB:CC:DD:EE:FF", "h.example.org", 43131, 43131),
    )

    @Test
    fun anEmptyOutsideAddressFromTheHomeAddressClearsItButKeepsTheKnownMac() {
        val cleared = PcList.applyMeterStatus(withOutside(), desktop.id, RemoteResult.Ok(desktop.id, "d", 2))
        assertEquals(Pc(desktop.id, "d", false, desktop.host, desktop.port, desktop.token, 2, "AA:BB:CC:DD:EE:FF"), cleared[0])
    }

    @Test
    fun anEmptyOutsideAddressThatCameThroughTheOutsideAddressKeepsIt() {
        val list = withOutside()
        val kept = PcList.applyMeterStatus(list, desktop.id, RemoteResult.Ok(desktop.id, "d", 2, viaOutside = true))
        assertEquals(list, kept)
    }

    @Test
    fun aNewOutsideAddressFromTheOutsideAddressReplacesTheOldOne() {
        val moved = PcList.applyMeterStatus(withOutside(), desktop.id, RemoteResult.Ok(desktop.id, "d", 2, "", "new.example.org", 43140, 43140, viaOutside = true))
        assertEquals(Triple("new.example.org", 43140, 43140), Triple(moved[0].publicHost, moved[0].publicPort, moved[0].wakePort))
    }

    @Test
    fun aStatusWithoutApiNeverLowersAStoredV2() {
        val list = withOutside()
        assertEquals(list, PcList.applyMeterStatus(list, desktop.id, RemoteResult.Ok(desktop.id, "d", 0, "AA:BB:CC:DD:EE:FF", "h.example.org", 43131, 43131)))
        assertEquals(2, PcList.applyMeterStatus(list, desktop.id, RemoteResult.Ok(desktop.id, "d", 1))[0].api)
    }

    @Test
    fun aStatusOfAnotherPcIdChangesNothing() {
        val list = withOutside()
        assertEquals(list, PcList.applyMeterStatus(list, desktop.id, RemoteResult.Ok("someoneElse", "evil", 0, "11:22:33:44:55:66", "evil.example.org", 1, 1)))
    }

    @Test
    fun unreadableSavedDataGivesAnEmptyListAndBadEntriesAreSkipped() {
        assertEquals(emptyList<Pc>(), PcList.fromJson("not json"))
        assertEquals(emptyList<Pc>(), PcList.fromJson(null))
        val mixed = """[{"id":"a","name":"A","host":"10.0.0.1","port":43130,"token":"tokenAAAA"},{"id":"","host":"x","port":1,"token":"t"},{"id":"b","host":"10.0.0.2","port":0,"token":"tokenBBBB"}]"""
        assertEquals(listOf(Pc("a", "A", false, "10.0.0.1", 43130, "tokenAAAA")), PcList.fromJson(mixed))
    }
}
