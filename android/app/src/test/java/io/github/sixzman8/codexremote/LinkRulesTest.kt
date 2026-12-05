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

    @Test
    fun theRightButtonWakesAnOfflinePcWithAKnownMac() {
        val mac = "AA:BB:CC:DD:EE:FF"
        assertEquals(RightButton.Sleep, Buttons.right(Link.Online, mac, waking = false))
        assertEquals(RightButton.Wake, Buttons.right(Link.Offline, mac, waking = false))
        assertEquals(RightButton.Sleep, Buttons.right(Link.Offline, "", waking = false))
        assertEquals(RightButton.Sleep, Buttons.right(Link.LinkChanged, mac, waking = false))
        // The wake progress stays in its slot until the wake ends.
        assertEquals(RightButton.Wake, Buttons.right(Link.Online, mac, waking = true))
    }
}
