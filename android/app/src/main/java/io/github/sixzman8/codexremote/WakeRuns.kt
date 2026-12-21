package io.github.sixzman8.codexremote

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.util.concurrent.ConcurrentHashMap

/**
 * One wake per PC at a time, in [scope] so it outlives the button that started it, and cancellable by a tap.
 * [seconds] holds the running wakes with the seconds their block last reported.
 */
class WakeRuns(private val scope: CoroutineScope) {
    private val jobs = ConcurrentHashMap<String, Deferred<Boolean>>()
    private val _seconds = MutableStateFlow<Map<String, Long>>(emptyMap())
    val seconds: StateFlow<Map<String, Long>> = _seconds.asStateFlow()

    /** Runs [block] for the PC; false when a wake for it already runs, when it was cancelled, or as [block] says. */
    suspend fun run(id: String, block: suspend (progress: (Long) -> Unit) -> Boolean): Boolean {
        val job = scope.async(start = CoroutineStart.LAZY) {
            block { s -> _seconds.update { if (jobs[id] != null && id in it) it + (id to s) else it } }
        }
        if (jobs.putIfAbsent(id, job) != null) {
            job.cancel()
            return false
        }
        _seconds.update { it + (id to 0L) }
        job.invokeOnCompletion { if (jobs.remove(id, job)) _seconds.update { it - id } }
        job.start()
        return try {
            job.await()
        } catch (e: CancellationException) {
            if (job.isCancelled && currentCoroutineContext().isActive) false else throw e
        }
    }

    /** Stops the PC's wake at once; true when one was running. */
    fun cancel(id: String): Boolean {
        val job = jobs.remove(id) ?: return false
        _seconds.update { it - id }
        job.cancel()
        return true
    }
}

/**
 * The wait of one wake or 켜기: [send]s the magic packet again after every [gapAfter] pause until the wait ends, asks the PC
 * with [answer] right away and then every [pollMs], and returns its first non-null answer, or null once [waitMs] passed.
 * [progress] gets the seconds since the start; cancelling the caller stops the packets and the checks at once.
 */
suspend fun <T : Any> wakeWait(
    waitMs: Long,
    pollMs: Long,
    gapAfter: (sent: Int) -> Long,
    send: suspend () -> Unit,
    answer: suspend () -> T?,
    progress: (Long) -> Unit,
): T? = coroutineScope {
    val begun = System.nanoTime()
    fun elapsedMs() = (System.nanoTime() - begun) / 1_000_000
    val sender = launch {
        var sent = 0
        while (true) {
            send()
            sent++
            delay(gapAfter(sent))
        }
    }
    val clock = launch {
        while (true) {
            delay(1000)
            progress(elapsedMs() / 1000)
        }
    }
    try {
        var found = answer()
        while (found == null && elapsedMs() < waitMs) {
            delay(pollMs)
            found = answer()
        }
        found
    } finally {
        sender.cancel()
        clock.cancel()
    }
}
