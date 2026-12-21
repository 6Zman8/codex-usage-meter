package io.github.sixzman8.codexremote

import android.app.Application
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.util.Log
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException

enum class Link { Checking, Online, Offline, LinkChanged, ClockSkew }

object LinkRules {
    /**
     * What a `/status` answer shows for the PC, or null to keep 연결됨: one slow Wi-Fi answer in a background
     * poll should not flash 연결 안 됨 and disable the buttons; the next poll, 다시 확인 or a failed action still reports it.
     */
    fun afterStatus(pcId: String, result: RemoteResult, shown: Link?, fromPoll: Boolean, missedBefore: Boolean): Link? =
        when (result) {
            is RemoteResult.Ok -> if (result.id.isEmpty() || result.id == pcId) Link.Online else Link.Offline
            RemoteResult.LinkChanged -> Link.LinkChanged
            is RemoteResult.Refused -> Link.Offline
            is RemoteResult.ClockSkew -> Link.ClockSkew
            RemoteResult.Replay -> Link.Offline
            RemoteResult.Unsupported -> Link.Online
            RemoteResult.Unreachable -> if (fromPoll && shown == Link.Online && !missedBefore) null else Link.Offline
        }

    /** True when a wake-wait status answer comes from the woken PC itself. */
    fun isAwake(pcId: String, result: RemoteResult): Boolean = when (result) {
        is RemoteResult.Ok -> result.id.isEmpty() || result.id == pcId
        is RemoteResult.ClockSkew, RemoteResult.LinkChanged, RemoteResult.Unsupported -> true
        is RemoteResult.Refused, RemoteResult.Replay, RemoteResult.Unreachable -> false
    }
}

enum class LeftButton { ScreenOff, ScreenOn }

enum class RightButton { Sleep, Wake }

/** The two big buttons of a PC toggle in place (docs/PHONE_APP.md, 앱 버튼). */
object Buttons {
    /** [screen] is the meter's last reported screen state, null when it does not report one. */
    fun left(link: Link, screen: String?): LeftButton = if (link == Link.Online && screen == "off") LeftButton.ScreenOn else LeftButton.ScreenOff

    fun right(link: Link, pc: Pc, waking: Boolean): RightButton =
        if (waking || (link == Link.Offline && Wake.possible(pc))) RightButton.Wake else RightButton.Sleep

    /** The notice for a PC shown as 연결 안 됨; QR advice belongs to the renewed link only. */
    fun offlineText(pc: Pc): String {
        val asleep = "${Korean.iGa(pc.name)} 절전 중이거나 꺼져 있습니다."
        return when {
            Wake.possible(pc) -> "$asleep '절전 해제'를 꾹 누르면 깨울 수 있습니다."
            pc.wake == Wake.WIRELESS -> "$asleep 와이파이로 연결된 PC는 폰으로 깨울 수 없습니다. PC에서 키보드나 전원 버튼을 눌러 깨워 주세요."
            pc.wake == Wake.UNARMED -> "$asleep 폰으로 깨우려면 PC 미터기의 ⚙ 설정 → 폰 리모컨에서 랜카드 깨우기 허용을 눌러 주세요."
            else -> "${pc.name}에 연결할 수 없습니다. ${Korean.iGa(pc.name)} 켜져 있고 같은 와이파이에 연결돼 있는지, 미터기의 폰 리모컨이 켜져 있는지 확인하세요."
        }
    }

    /** A meter older than 다시 시작·컴 종료 answers them with 404. */
    fun updateMeterText(name: String) =
        "${name}의 미터기가 다시 시작·컴 종료를 모르는 이전 버전입니다. PC 미터기의 ⚙ 설정 → 업데이트 확인으로 최신 버전을 받아 주세요."
}

enum class Tone { Neutral, Good, Bad }

data class Message(val text: String, val tone: Tone)

sealed interface UpdateState {
    data object Idle : UpdateState
    data object Checking : UpdateState
    data object UpToDate : UpdateState
    data object CheckFailed : UpdateState
    data class Available(val info: UpdateInfo) : UpdateState
    data class Downloading(val info: UpdateInfo, val percent: Int) : UpdateState
    data class Ready(val info: UpdateInfo, val apk: File) : UpdateState
    data class Failed(val info: UpdateInfo) : UpdateState
}

class AppViewModel(application: Application) : AndroidViewModel(application) {
    private val prefs = application.getSharedPreferences("remote", Context.MODE_PRIVATE)

    private val _pcs = MutableStateFlow(PcList.fromJson(prefs.getString(KEY_PCS, null)))
    val pcs: StateFlow<List<Pc>> = _pcs.asStateFlow()

    private val _selectedId = MutableStateFlow(prefs.getString(KEY_SELECTED, null))
    val selectedId: StateFlow<String?> = _selectedId.asStateFlow()

    private val _links = MutableStateFlow<Map<String, Link>>(emptyMap())
    val links: StateFlow<Map<String, Link>> = _links.asStateFlow()

    /** PCs whose last background poll went unanswered while they were shown as 연결됨. */
    private val missedOnce = java.util.Collections.synchronizedSet(mutableSetOf<String>())

    /** PCs whose "다시 확인" check is running. */
    private val _rechecking = MutableStateFlow<Set<String>>(emptySet())
    val rechecking: StateFlow<Set<String>> = _rechecking.asStateFlow()

    /** PCs a wake is running for (the magic packets and the wait for the PC's answer), with the seconds since it began. */
    private val wakeRuns = WakeRuns(viewModelScope)
    val waking: StateFlow<Map<String, Long>> = wakeRuns.seconds

    /** The last screen state each PC's meter reported; PCs whose meter does not report one are absent. */
    private val _screens = MutableStateFlow<Map<String, String>>(emptyMap())
    val screens: StateFlow<Map<String, String>> = _screens.asStateFlow()

    /** Counts screen actions per PC, so a status answer requested before one cannot undo the switched button. */
    private val screenActions = java.util.concurrent.ConcurrentHashMap<String, Int>()

    /** When each PC accepted a sleep (System.nanoTime), while it may still answer on its way to sleep. */
    private val sleptAt = java.util.concurrent.ConcurrentHashMap<String, Long>()

    /** The one-line result under the buttons (and under the add button on the PC list). */
    private val _message = MutableStateFlow<Message?>(null)
    val message: StateFlow<Message?> = _message.asStateFlow()

    private val _update = MutableStateFlow<UpdateState>(UpdateState.Idle)
    val update: StateFlow<UpdateState> = _update.asStateFlow()

    /** "나중에" hides the banner until the next app start or a manual check. */
    private val _updateDismissed = MutableStateFlow(false)
    val updateDismissed: StateFlow<Boolean> = _updateDismissed.asStateFlow()

    /** False while Android 17+ blocks home-network connections because nearby devices access is not allowed. */
    private val _localNetworkAllowed = MutableStateFlow(true)  // gates only the home address, see Addresses.order
    val localNetworkAllowed: StateFlow<Boolean> = _localNetworkAllowed.asStateFlow()

    private var updateJob: Job? = null

    /** The verified update the installer was already opened for by itself; kept here so a recreated activity does not reopen it. */
    var autoInstalled: UpdateInfo? = null

    init {
        checkForUpdate(manual = false)
    }

    fun setLocalNetworkAllowed(allowed: Boolean) {
        val changed = _localNetworkAllowed.value != allowed
        _localNetworkAllowed.value = allowed
        if (allowed && changed) viewModelScope.launch { checkAll() }
    }

    fun select(id: String) {
        _selectedId.value = id
        prefs.edit().putString(KEY_SELECTED, id).apply()
    }

    fun clearMessage() {
        _message.value = null
    }

    fun say(text: String, tone: Tone) {
        _message.value = Message(text, tone)
    }

    // ---- Pairing and the PC list ----

    /** Registers the PC of a scanned pairing link; true when it was one. */
    fun pair(text: String): Boolean {
        when (val parsed = Pairing.parse(text)) {
            is PairParse.Ok -> {
                val result = PcList.pair(_pcs.value, parsed.info)
                save(result.list)
                select(parsed.info.id)
                _links.update { it + (parsed.info.id to Link.Checking) }
                say(if (result.added) "새 PC를 등록했습니다." else "이미 등록된 PC라 주소만 고쳤습니다.", Tone.Good)
                viewModelScope.launch { check(result.list.first { it.id == parsed.info.id }) }
                return true
            }
            PairParse.NotPairing -> say("PC 등록 QR이 아닙니다. PC 미터기의 ⚙ 설정 → 폰 리모컨에 있는 PC 등록 QR을 찍어 주세요.", Tone.Bad)
            PairParse.UnsupportedVersion -> say("이 앱이 모르는 형식의 QR입니다. PC의 미터기를 최신 버전으로 업데이트한 뒤 QR을 다시 찍어 주세요.", Tone.Bad)
            PairParse.Invalid -> say("PC 등록 QR을 읽지 못했습니다. 미터기에서 QR을 다시 띄워 찍어 주세요.", Tone.Bad)
        }
        return false
    }

    fun rename(id: String, name: String) = save(PcList.rename(_pcs.value, id, name))

    fun move(id: String, delta: Int) = save(PcList.move(_pcs.value, id, delta))

    fun remove(id: String) {
        save(PcList.remove(_pcs.value, id))
        _links.update { it - id }
        _screens.update { it - id }
        missedOnce -= id
        if (_selectedId.value == id) _pcs.value.firstOrNull()?.let { select(it.id) }
    }

    private fun save(list: List<Pc>) {
        _pcs.value = list
        prefs.edit().putString(KEY_PCS, PcList.toJson(list)).apply()
    }

    // ---- Status ----

    /** Checks every PC every few seconds; the caller runs it only while the app is in the foreground. */
    suspend fun pollWhileVisible() {
        while (true) {
            checkAll()
            delay(POLL_INTERVAL_MS)
        }
    }

    private suspend fun checkAll() = coroutineScope {
        _pcs.value.map { async { check(it, fromPoll = true) } }.awaitAll()
    }

    fun recheck(id: String) {
        val pc = _pcs.value.firstOrNull { it.id == id } ?: return
        if (id in _rechecking.value) return
        _rechecking.update { it + id }
        viewModelScope.launch {
            try {
                check(pc)
            } finally {
                _rechecking.update { it - id }
            }
        }
    }

    private suspend fun check(pc: Pc, fromPoll: Boolean = false) {
        val homeAllowed = _localNetworkAllowed.value
        if (Addresses.homeBlocked(pc, homeAllowed)) return
        val screenAction = screenActions[pc.id]
        val result = RemoteClient.status(pc, homeAllowed)
        // A re-scan or removal while the request was out makes its answer stale.
        val current = _pcs.value.firstOrNull { it.id == pc.id } ?: return
        if (current.host != pc.host || current.port != pc.port || current.token != pc.token) return
        if (result is RemoteResult.Ok && asleepSoon(pc.id)) return
        if (result is RemoteResult.Ok && screenActions[pc.id] == screenAction) rememberScreen(pc.id, result.screen)
        val link = LinkRules.afterStatus(pc.id, result, _links.value[pc.id], fromPoll, pc.id in missedOnce)
        if (link == null) {
            missedOnce += pc.id
            return
        }
        missedOnce -= pc.id
        _links.update { it + (pc.id to link) }
        if (link == Link.Online && result is RemoteResult.Ok) {
            val updated = PcList.applyMeterStatus(_pcs.value, pc.id, result)
            if (updated != _pcs.value) save(updated)
        }
    }

    /** A PC answers for a few seconds after it accepted a sleep, until Windows has put it to sleep; those answers are not 연결됨. */
    private fun asleepSoon(id: String): Boolean {
        val at = sleptAt[id] ?: return false
        if (System.nanoTime() - at < SLEEP_SETTLE_NS) return true
        sleptAt.remove(id, at)
        return false
    }

    private fun rememberScreen(id: String, screen: String?) =
        _screens.update { if (screen == null) it - id else it + (id to screen) }

    // ---- Screen off / on, sleep ----

    /** Sends the action and reports the result line; returns true only when the meter accepted it, once it answered or the request failed. */
    suspend fun send(pc: Pc, action: RemoteAction): Boolean =
        viewModelScope.async {
            val result = RemoteClient.send(pc, action, _localNetworkAllowed.value)
            val current = _pcs.value.firstOrNull { it.id == pc.id } ?: pc
            val name = current.name
            when (result) {
                is RemoteResult.Ok -> {
                    missedOnce -= pc.id
                    when (action) {
                        RemoteAction.ScreenOff, RemoteAction.ScreenOn -> {
                            _links.update { it + (pc.id to Link.Online) }
                            screenActions.merge(pc.id, 1, Int::plus)
                            // Only a meter that reports its screen gets the 화면 켜기 button; the others stay 화면 끄기.
                            if (pc.id in _screens.value) rememberScreen(pc.id, if (action == RemoteAction.ScreenOff) "off" else "on")
                        }
                        RemoteAction.Sleep, RemoteAction.Restart, RemoteAction.Shutdown -> {
                            sleptAt[pc.id] = System.nanoTime()
                            _links.update { it + (pc.id to Link.Offline) }
                        }
                    }
                    say(
                        when (action) {
                            RemoteAction.ScreenOff -> "$name 화면을 껐습니다."
                            RemoteAction.ScreenOn -> "$name 화면을 켰습니다."
                            RemoteAction.Sleep -> if (Wake.possible(current)) {
                                "${Korean.iGa(name)} 절전에 들어갑니다. 다시 켜려면 '절전 해제'를 꾹 누르세요."
                            } else {
                                "${Korean.iGa(name)} 절전에 들어갑니다. 다시 켜려면 PC에서 키보드나 전원 버튼을 눌러 깨우세요."
                            }
                            RemoteAction.Restart -> "${Korean.iGa(name)} 다시 시작합니다. 저장하지 않은 작업이 있으면 PC에서 확인할 때까지 기다릴 수 있습니다."
                            RemoteAction.Shutdown -> "${Korean.iGa(name)} 종료됩니다. 저장하지 않은 작업이 있으면 PC에서 확인할 때까지 기다릴 수 있습니다."
                        },
                        Tone.Good,
                    )
                }
                RemoteResult.LinkChanged -> {
                    _links.update { it + (pc.id to Link.LinkChanged) }
                    say("${name}의 연결 정보가 바뀌었습니다. PC 미터기에서 PC 등록 QR을 다시 찍어 주세요.", Tone.Bad)
                }
                is RemoteResult.Refused ->
                    say("${Korean.iGa(name)} 요청을 받지 않았습니다(HTTP ${result.code}). PC의 미터기를 최신 버전으로 업데이트해 주세요.", Tone.Bad)
                is RemoteResult.ClockSkew -> {
                    _links.update { it + (pc.id to Link.ClockSkew) }
                    say(clockSkewText(name), Tone.Bad)
                }
                RemoteResult.Replay -> say("${name}에서 요청이 중복으로 거절됐습니다. 한 번 더 눌러 주세요.", Tone.Bad)
                RemoteResult.Unsupported -> say(Buttons.updateMeterText(name), Tone.Bad)
                RemoteResult.Unreachable -> {
                    _links.update { it + (pc.id to Link.Offline) }
                    say("${name}에 연결하지 못했습니다. 폰이 집 와이파이(또는 밖에서 쓰도록 설정한 인터넷)에 연결돼 있는지, PC와 미터기가 켜져 있는지 확인하세요.", Tone.Bad)
                }
            }
            result is RemoteResult.Ok
        }.await()

    // ---- Wake ----

    /**
     * Sends the magic packet to the home network and the outside address (3 times, 1 s apart), checks the PC's status every 2 s
     * for up to 90 s, and tells the woken meter with POST wake. True when the PC answered. Runs on in the view model
     * when the button leaves the screen, so the result line still arrives.
     */
    suspend fun wake(pc: Pc): Boolean {
        val start = pcById(pc.id) ?: return false
        val packet = WakeOnLan.packet(start.mac)
        if (packet == null) {
            say("${start.name}의 MAC 주소를 모릅니다. PC가 켜져 있을 때 한 번 연결돼야 깨울 수 있습니다.", Tone.Bad)
            return false
        }
        return wakeRuns.run(pc.id) { progress -> runWake(pc.id, packet, progress) }
    }

    /** The tap on the waking slot: stops the packets and the status checks at once; nothing is sent to the PC. */
    fun cancelWake(id: String) {
        if (wakeRuns.cancel(id)) say("깨우기를 취소했습니다.", Tone.Neutral)
    }

    private fun pcById(id: String) = _pcs.value.firstOrNull { it.id == id }

    private suspend fun runWake(id: String, packet: ByteArray, progress: (Long) -> Unit): Boolean {
        val start = pcById(id) ?: return false
        sleptAt.remove(id)
        val begun = System.nanoTime()
        fun seconds() = (System.nanoTime() - begun) / 1_000_000_000
        say("${Korean.eulReul(start.name)} 깨우는 중입니다.", Tone.Neutral)
        val outcome = coroutineScope {
            val sender = launch {
                repeat(WakeOnLan.SEND_COUNT) { round ->
                    if (round > 0) delay(WakeOnLan.SEND_INTERVAL_MS)
                    pcById(id)?.let { WakeOnLan.send(packet, WakeOnLan.targets(it)) }
                }
            }
            val clock = launch {
                while (true) {
                    delay(1000)
                    progress(seconds())
                }
            }
            var answer: RemoteResult? = null
            while (true) {
                val current = pcById(id) ?: break
                val result = RemoteClient.status(current, _localNetworkAllowed.value)
                if (LinkRules.isAwake(id, result)) {
                    answer = result
                    break
                }
                if (seconds() >= WAKE_WAIT_SECONDS) break
                delay(WAKE_POLL_MS)
            }
            sender.cancel()
            clock.cancel()
            answer
        }
        val current = pcById(id) ?: return false
        when (outcome) {
            is RemoteResult.Ok -> {
                missedOnce -= id
                _links.update { it + (id to Link.Online) }
                rememberScreen(id, outcome.screen)
                val updated = PcList.applyMeterStatus(_pcs.value, id, outcome)
                if (updated != _pcs.value) save(updated)
                val woken = pcById(id) ?: return true
                val informed = woken.api < 2 || RemoteClient.wake(woken, _localNetworkAllowed.value) is RemoteResult.Ok
                say(
                    "${Korean.iGa(woken.name)} 깨어났습니다." + if (informed) "" else " (깨어난 PC에 알리는 요청은 전달되지 않았습니다.)",
                    Tone.Good,
                )
                return true
            }
            is RemoteResult.ClockSkew -> {
                _links.update { it + (id to Link.ClockSkew) }
                say(clockSkewText(current.name), Tone.Bad)
            }
            RemoteResult.LinkChanged -> {
                _links.update { it + (id to Link.LinkChanged) }
                say("${current.name}의 연결 정보가 바뀌었습니다. PC 미터기에서 PC 등록 QR을 다시 찍어 주세요.", Tone.Bad)
            }
            else -> say(
                "${Korean.iGa(current.name)} ${WAKE_WAIT_SECONDS}초 안에 깨어나지 않았습니다. PC가 유선 랜으로 연결돼 있는지, 랜카드의 '이 장치로 컴퓨터의 대기 모드를 해제할 수 있음'이 켜져 있는지 확인하세요.",
                Tone.Bad,
            )
        }
        return false
    }

    // ---- App update ----

    fun checkForUpdate(manual: Boolean) {
        if (updateJob?.isActive == true) return
        if (manual) _updateDismissed.value = false
        updateJob = viewModelScope.launch {
            _update.value = UpdateState.Checking
            _update.value = try {
                val info = UpdateClient.fetchManifest(BuildConfig.UPDATE_BASE_URL)
                when {
                    info == null -> UpdateState.CheckFailed.also { Log.w(TAG, "update check: no usable release manifest") }
                    Updates.isNewer(info, BuildConfig.VERSION_CODE) -> UpdateState.Available(info)
                    else -> UpdateState.UpToDate
                }
            } catch (e: IOException) {
                Log.w(TAG, "update check failed", e)
                UpdateState.CheckFailed
            }
        }
    }

    fun dismissUpdate() {
        _updateDismissed.value = true
    }

    /**
     * Downloads the APK and accepts it only when its SHA-256, package and version match the release manifest.
     * The manifest is read again first so a retry after a failed check uses the release as it is now.
     */
    fun downloadUpdate() {
        val known = when (val state = _update.value) {
            is UpdateState.Available -> state.info
            is UpdateState.Failed -> state.info
            else -> return
        }
        if (updateJob?.isActive == true) return
        updateJob = viewModelScope.launch {
            val app = getApplication<Application>()
            val apk = File(File(app.cacheDir, "updates"), Updates.APK_FILE)
            apk.delete()
            _update.value = UpdateState.Downloading(known, 0)
            val info = try {
                UpdateClient.fetchManifest(BuildConfig.UPDATE_BASE_URL)
            } catch (e: IOException) {
                Log.w(TAG, "update: release manifest unreadable", e)
                null
            }
            if (info == null || !Updates.isNewer(info, BuildConfig.VERSION_CODE)) {
                Log.w(TAG, "update: release manifest is $info")
                _update.value = if (info == null) UpdateState.Failed(known) else UpdateState.UpToDate
                return@launch
            }
            val verified = try {
                UpdateClient.download(BuildConfig.UPDATE_BASE_URL, apk) { percent -> _update.value = UpdateState.Downloading(info, percent) }
                withContext(Dispatchers.IO) {
                    when {
                        !Updates.matches(apk, info) -> false.also { Log.w(TAG, "update ${info.versionName}: SHA-256 does not match the manifest") }
                        !isThisAppAt(app, apk, info.versionCode) -> false.also { Log.w(TAG, "update ${info.versionName}: not this app at versionCode ${info.versionCode}") }
                        else -> true
                    }
                }
            } catch (e: IOException) {
                Log.w(TAG, "update ${info.versionName}: download failed", e)
                false
            }
            if (verified) {
                _update.value = UpdateState.Ready(info, apk)
            } else {
                apk.delete()
                _update.value = UpdateState.Failed(info)
            }
        }
    }

    private fun isThisAppAt(context: Context, apk: File, versionCode: Int): Boolean {
        val archive = if (Build.VERSION.SDK_INT >= 33) {
            context.packageManager.getPackageArchiveInfo(apk.path, PackageManager.PackageInfoFlags.of(0))
        } else {
            @Suppress("DEPRECATION")
            context.packageManager.getPackageArchiveInfo(apk.path, 0)
        } ?: return false
        @Suppress("DEPRECATION")
        val code = if (Build.VERSION.SDK_INT >= 28) archive.longVersionCode else archive.versionCode.toLong()
        return archive.packageName == context.packageName && code == versionCode.toLong()
    }

    /** The verified APK, re-hashed right before it is handed to the installer; null when it no longer matches. */
    suspend fun verifiedApk(): File? {
        val ready = _update.value as? UpdateState.Ready ?: return null
        if (withContext(Dispatchers.IO) { Updates.matches(ready.apk, ready.info) }) return ready.apk
        ready.apk.delete()
        _update.value = UpdateState.Failed(ready.info)
        return null
    }

    companion object {
        private const val TAG = "CodexRemote"
        private const val KEY_PCS = "pcs"
        private const val KEY_SELECTED = "selected"
        private const val POLL_INTERVAL_MS = 4000L
        private const val WAKE_POLL_MS = 2000L
        private const val WAKE_WAIT_SECONDS = 90L
        private const val SLEEP_SETTLE_NS = 15_000_000_000L
    }
}
