package io.github.sixzman8.codexremote

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ShutDownTest {
    private val id = "desktop0001"
    private val desktop = Pc(id, "데스크톱", false, "192.168.0.9", 43130, "tokenAAAA", api = 2, mac = "AA:BB:CC:DD:EE:FF", wake = "ready")
    private val off = mapOf(id to 1_000L)

    @Test
    fun anAcceptedShutdownLeavesOnlyOnePowerOnButtonThatNeedsAWakeReadyPc() {
        assertEquals(off, ShutDown.afterAction(emptyMap(), id, RemoteAction.Shutdown, 1_000L))
        for (link in listOf(Link.Offline, Link.Checking, Link.LinkChanged, Link.ClockSkew)) {
            assertTrue(link.name, ShutDown.onlyPowerOn(shutDown = true, link = link, poweringOn = false))
        }
        assertTrue(ShutDown.canPowerOn(desktop, poweringOn = false))
        assertFalse("a running 켜기 is cancelled with a tap, not held again", ShutDown.canPowerOn(desktop, poweringOn = true))
        for (wake in listOf("wireless", "unarmed", "")) {
            assertTrue(wake, ShutDown.onlyPowerOn(shutDown = true, link = Link.Offline, poweringOn = false))
            assertFalse(wake, ShutDown.canPowerOn(desktop.copy(wake = wake), poweringOn = false))
        }
        assertFalse("without a MAC", ShutDown.canPowerOn(desktop.copy(wake = null, mac = ""), poweringOn = false))
    }

    @Test
    fun aSleepARestartOrAPcThatJustWentAwayKeepTheWakeButton() {
        for (action in listOf(RemoteAction.Sleep, RemoteAction.Restart, RemoteAction.ScreenOff, RemoteAction.ScreenOn)) {
            assertEquals(action.name, emptyMap<String, Long>(), ShutDown.afterAction(emptyMap(), id, action, 1_000L))
        }
        assertEquals("a sleep after a shutdown that did not happen", emptyMap<String, Long>(), ShutDown.afterAction(off, id, RemoteAction.Sleep, 2_000L))
        assertFalse(ShutDown.onlyPowerOn(shutDown = false, link = Link.Offline, poweringOn = false))
        assertEquals(RightButton.Wake, Buttons.right(Link.Offline, desktop, waking = false))
        assertTrue(Buttons.offlineText(desktop).contains("'절전 해제'를 꾹 누르면 깨울 수 있습니다."))
    }

    @Test
    fun theFirstAnswerAfterTheSettleEndsItAndBringsTheTwoButtonsBack() {
        val two = off + ("laptop00001" to 5L)
        for (answer in listOf(RemoteResult.Ok(id, "데스크톱"), RemoteResult.ClockSkew(1), RemoteResult.LinkChanged, RemoteResult.Unsupported)) {
            assertEquals(answer.toString(), mapOf("laptop00001" to 5L), ShutDown.afterAnswer(two, id, answer, settling = false))
        }
        for (silence in listOf(RemoteResult.Unreachable, RemoteResult.Refused(404), RemoteResult.Replay, RemoteResult.Ok("someoneElse", "x"))) {
            assertEquals(silence.toString(), off, ShutDown.afterAnswer(off, id, silence, settling = false))
        }
        assertFalse(ShutDown.onlyPowerOn(shutDown = false, link = Link.Online, poweringOn = false))
        assertEquals(LeftButton.ScreenOff, Buttons.left(Link.Online, "on"))
        assertEquals(RightButton.Sleep, Buttons.right(Link.Online, desktop, waking = false))
        // A running 켜기 keeps its slot until the run itself ends, even once the poll saw the PC.
        assertTrue(ShutDown.onlyPowerOn(shutDown = true, link = Link.Online, poweringOn = true))
    }

    @Test
    fun answersInsideTheShutdownSettleDoNotEndIt() {
        assertEquals(60_000L, LinkRules.settleMs(RemoteAction.Shutdown))
        assertEquals(15_000L, LinkRules.settleMs(RemoteAction.Sleep))
        assertEquals(15_000L, LinkRules.settleMs(RemoteAction.Restart))
        for (answer in listOf(RemoteResult.Ok(id, "데스크톱"), RemoteResult.ClockSkew(1), RemoteResult.LinkChanged)) {
            assertEquals(answer.toString(), off, ShutDown.afterAnswer(off, id, answer, settling = true))
            assertFalse(answer.toString(), LinkRules.isBack(id, answer, settling = true))
        }
        // After an app restart the settle goes on by the wall clock of the accepted 컴 종료.
        assertEquals(50_000L, ShutDown.settleLeftMs(1_000_000L, 1_010_000L))
        assertEquals(0L, ShutDown.settleLeftMs(1_000_000L, 1_061_000L))
        assertEquals("a clock set back", 60_000L, ShutDown.settleLeftMs(1_000_000L, 900_000L))
    }

    @Test
    fun theStateSurvivesAnAppRestart() {
        val two = mapOf(id to 1_766_000_000_000L, "laptop00001" to 5L)
        assertEquals(two, ShutDown.fromJson(ShutDown.toJson(two)))
        assertEquals(emptyMap<String, Long>(), ShutDown.fromJson(ShutDown.toJson(emptyMap())))
        for (broken in listOf(null, "", "not json", "[1,2]")) {
            assertEquals(broken.toString(), emptyMap<String, Long>(), ShutDown.fromJson(broken))
        }
    }

    @Test
    fun theTextsSayThePcIsOffAndHowToTurnItOn() {
        assertEquals("데스크톱이 꺼져 있습니다. '켜기'를 꾹 누르면 켤 수 있습니다.", ShutDown.offlineText(desktop))
        val wireless = ShutDown.offlineText(desktop.copy(wake = "wireless"))
        assertTrue(wireless, wireless.contains("와이파이로 연결된 PC는 폰으로 켤 수 없습니다. PC의 전원 버튼을 눌러 켜 주세요."))
        val unarmed = ShutDown.offlineText(desktop.copy(wake = "unarmed"))
        assertTrue(unarmed, unarmed.contains("PC의 전원 버튼을 눌러 켜 주세요.") && unarmed.contains("랜카드 깨우기 허용"))
        assertEquals("데스크톱이 꺼져 있습니다. PC의 전원 버튼을 눌러 켜 주세요.", ShutDown.offlineText(desktop.copy(wake = null, mac = "")))
        for (text in listOf(ShutDown.offlineText(desktop), wireless, unarmed)) {
            assertTrue(text, text.startsWith("데스크톱이 꺼져 있습니다."))
            assertFalse(text, text.contains("절전") || text.contains("QR"))
        }
        assertTrue(ShutDown.acceptedText(desktop).endsWith("다시 켜려면 '켜기'를 꾹 누르세요."))
        assertTrue(ShutDown.acceptedText(desktop.copy(wake = "wireless")).endsWith("다시 켜려면 PC의 전원 버튼을 누르세요."))
    }

    @Test
    fun aPowerOnWithoutAnswerNamesBothPossibilities() {
        val text = ShutDown.timeoutText("데스크톱")
        assertTrue(text, text.startsWith("데스크톱에 켜기 신호를 보냈지만 3분 동안 응답이 없습니다."))
        assertTrue("on, waiting for a login: $text", text.contains("로그인하기 전") && text.contains("미터기는 로그인한 뒤 시작됩니다"))
        assertTrue("no power-on from the network: $text", text.contains("꺼진 상태에서 네트워크로 켜는 설정") && text.contains("BIOS"))
        assertFalse(text, text.contains("깨어") || text.contains("깨우"))
    }
}
