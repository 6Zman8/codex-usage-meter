package io.github.sixzman8.codexremote

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.async
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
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
