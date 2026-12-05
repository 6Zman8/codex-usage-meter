package io.github.sixzman8.codexremote

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class LinkRulesTest {
    private val id = "desktop0001"

    @Test
    fun aConnectedPcStaysConnectedThroughOneMissedPollButNotTwo() {
        val first = LinkRules.afterStatus(id, RemoteResult.Unreachable, Link.Online, fromPoll = true, missedBefore = false)
        assertNull(first)
        val second = LinkRules.afterStatus(id, RemoteResult.Unreachable, Link.Online, fromPoll = true, missedBefore = true)
        assertEquals(Link.Offline, second)
        // 다시 확인 (not a poll) and PCs that were not connected report the miss at once.
        assertEquals(Link.Offline, LinkRules.afterStatus(id, RemoteResult.Unreachable, Link.Online, fromPoll = false, missedBefore = false))
        assertEquals(Link.Offline, LinkRules.afterStatus(id, RemoteResult.Unreachable, Link.Checking, fromPoll = true, missedBefore = false))
        assertEquals(Link.LinkChanged, LinkRules.afterStatus(id, RemoteResult.LinkChanged, Link.Online, fromPoll = true, missedBefore = false))
        assertEquals(Link.Online, LinkRules.afterStatus(id, RemoteResult.Ok(id, "데스크톱"), Link.Offline, fromPoll = true, missedBefore = true))
    }

    @Test
    fun aBare404IsNotALinkChange() {
        assertEquals(Link.Offline, LinkRules.afterStatus(id, RemoteResult.Refused(404), Link.Online, fromPoll = false, missedBefore = false))
    }

    @Test
    fun onlyThePcItselfEndsTheWakeWait() {
        assertFalse(LinkRules.isAwake(id, RemoteResult.Refused(404)))
        assertFalse(LinkRules.isAwake(id, RemoteResult.Unreachable))
        assertFalse(LinkRules.isAwake(id, RemoteResult.Ok("someoneElse", "x")))
        assertTrue(LinkRules.isAwake(id, RemoteResult.Ok(id, "데스크톱")))
        assertTrue(LinkRules.isAwake(id, RemoteResult.LinkChanged))
        assertTrue(LinkRules.isAwake(id, RemoteResult.ClockSkew(1)))
    }

    @Test
    fun theLeftButtonTurnsTheScreenOnOnlyWhenTheConnectedMeterSaysItIsOff() {
        assertEquals(LeftButton.ScreenOn, Buttons.left(Link.Online, "off"))
        assertEquals(LeftButton.ScreenOff, Buttons.left(Link.Online, "on"))
        assertEquals(LeftButton.ScreenOff, Buttons.left(Link.Online, ""))
        assertEquals(LeftButton.ScreenOff, Buttons.left(Link.Online, null))
        assertEquals(LeftButton.ScreenOff, Buttons.left(Link.Offline, "off"))
    }

    private val oldMeter = Pc(id, "노트북", false, "192.168.0.9", 43130, "tokenAAAA", api = 2, mac = "AA:BB:CC:DD:EE:FF")

    @Test
    fun aMeterWithoutWakeIsJudgedByItsMac() {
        assertEquals(RightButton.Sleep, Buttons.right(Link.Online, oldMeter, waking = false))
        assertEquals(RightButton.Wake, Buttons.right(Link.Offline, oldMeter, waking = false))
        assertEquals(RightButton.Sleep, Buttons.right(Link.Offline, oldMeter.copy(mac = ""), waking = false))
        assertEquals(RightButton.Sleep, Buttons.right(Link.LinkChanged, oldMeter, waking = false))
        // The wake progress stays in its slot until the wake ends.
        assertEquals(RightButton.Wake, Buttons.right(Link.Online, oldMeter, waking = true))
    }

    @Test
    fun onlyAReadyPcOffersWakeEvenWithAKnownMac() {
        assertEquals(RightButton.Wake, Buttons.right(Link.Offline, oldMeter.copy(wake = "ready"), waking = false))
        for (wake in listOf("wireless", "unarmed", "")) {
            assertEquals(wake, RightButton.Sleep, Buttons.right(Link.Offline, oldMeter.copy(wake = wake), waking = false))
        }
    }

    @Test
    fun theOfflineTextSaysWhyAPcCannotBeWokenAndNeverAdvisesAQrScan() {
        assertTrue(Buttons.offlineText(oldMeter.copy(wake = "ready")).contains("'절전 해제'를 꾹 누르면 깨울 수 있습니다."))
        val wireless = Buttons.offlineText(oldMeter.copy(wake = "wireless"))
        assertTrue(wireless.contains("와이파이로 연결된 PC는 폰으로 깨울 수 없습니다. PC에서 키보드나 전원 버튼을 눌러 깨워 주세요."))
        val unarmed = Buttons.offlineText(oldMeter.copy(wake = "unarmed"))
        assertTrue(unarmed.contains("폰으로 깨우려면 PC 미터기의 ⚙ 설정 → 폰 리모컨에서 랜카드 깨우기 허용을 눌러 주세요."))
        for (text in listOf(wireless, unarmed, Buttons.offlineText(oldMeter.copy(mac = "")))) {
            assertFalse(text, text.contains("절전 해제") || text.contains("QR"))
        }
    }
}
