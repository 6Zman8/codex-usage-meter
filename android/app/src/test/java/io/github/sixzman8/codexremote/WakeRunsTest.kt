package io.github.sixzman8.codexremote

import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class WakeRunsTest {
    private val id = "desktop0001"

    @Test
    fun aTapStopsTheRunningWakeAtOnceAndFreesTheSlot() = runBlocking {
        withTimeout(5000) {
            val runs = WakeRuns(this)
            var checks = 0
            val wake = async {
                runs.run(id) { progress ->
                    while (true) {
                        checks++
                        progress(checks.toLong())
                        delay(10)
                    }
                    @Suppress("UNREACHABLE_CODE")
                    true
                }
            }
            while (checks < 3) delay(5)
            assertTrue("the slot shows the reported progress", (runs.seconds.value[id] ?: 0L) >= 1L)
            assertTrue(runs.cancel(id))
            assertEquals(emptyMap<String, Long>(), runs.seconds.value)
            assertFalse("a cancelled wake reports no success", wake.await())
            val stoppedAt = checks
            delay(100)
            assertEquals("no status check runs after the tap", stoppedAt, checks)
            assertFalse("nothing is left to cancel", runs.cancel(id))
        }
    }

    @Test
    fun oneWakePerPcAtATimeAndANewOneAfterTheLastEnded() = runBlocking {
        withTimeout(5000) {
            val runs = WakeRuns(this)
            val first = async { runs.run(id) { delay(200); true } }
            delay(20)
            assertEquals(setOf(id), runs.seconds.value.keys)
            assertFalse("a second wake for the same PC does not start", runs.run(id) { true })
            assertTrue(first.await())
            assertEquals(emptyMap<String, Long>(), runs.seconds.value)
            assertTrue(runs.run(id) { true })
        }
    }

    @Test
    fun afterThreeQuickPacketsOneGoesEveryTwoSeconds() {
        assertEquals(listOf(1000L, 1000L, 2000L, 2000L), (1..4).map(WakeOnLan::gapAfter))
        assertEquals(2000L, WakeOnLan.gapAfter(90))
    }

    /** The real pauses in milliseconds instead of seconds: three quick packets, then one every 10 ms. */
    private val quick: (Int) -> Long = { sent -> if (sent < 3) 1L else 10L }

    @Test
    fun thePacketsGoOnWhileThePcIsSilentAndStopWithItsAnswer() = runBlocking {
        withTimeout(5000) {
            var sent = 0
            val found = wakeWait(60_000, 5, quick, { sent++ }, { if (sent >= 10) "awake" else null }, {})
            assertEquals("awake", found)
            val stoppedAt = sent
            assertTrue("packets kept going after the first three while the PC was silent ($sent)", stoppedAt >= 10)
            delay(100)
            assertEquals("no packet after the answer", stoppedAt, sent)
        }
    }

    @Test
    fun aWaitWithoutAnswerSendsUntilItsTimeIsUpAndThenStops() = runBlocking {
        withTimeout(5000) {
            var sent = 0
            val begun = System.nanoTime()
            val found = wakeWait<String>(200, 5, quick, { sent++ }, { null }, {})
            val tookMs = (System.nanoTime() - begun) / 1_000_000
            assertNull(found)
            assertTrue("it waited the whole time ($tookMs ms)", tookMs >= 200)
            val stoppedAt = sent
            assertTrue("packets kept going after the first three ($sent)", stoppedAt > 6)
            delay(100)
            assertEquals("no packet after the timeout", stoppedAt, sent)
        }
    }

    @Test
    fun aTapStopsThePacketsAtOnce() = runBlocking {
        withTimeout(5000) {
            val runs = WakeRuns(this)
            var sent = 0
            val wake = async { runs.run(id) { progress -> wakeWait<String>(60_000, 5, quick, { sent++ }, { null }, progress) != null } }
            while (sent < 6) delay(5)
            assertTrue(runs.cancel(id))
            assertFalse("a cancelled wake reports no success", wake.await())
            val stoppedAt = sent
            delay(100)
            assertEquals("no packet after the tap", stoppedAt, sent)
        }
    }
}
