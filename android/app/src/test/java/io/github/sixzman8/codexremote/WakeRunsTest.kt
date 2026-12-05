package io.github.sixzman8.codexremote

import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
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
}
