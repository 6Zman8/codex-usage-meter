package io.github.sixzman8.codexremote.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.onLongClick
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.sixzman8.codexremote.Addresses
import io.github.sixzman8.codexremote.AppViewModel
import io.github.sixzman8.codexremote.BuildConfig
import io.github.sixzman8.codexremote.Buttons
import io.github.sixzman8.codexremote.Korean
import io.github.sixzman8.codexremote.LeftButton
import io.github.sixzman8.codexremote.Link
import io.github.sixzman8.codexremote.Message
import io.github.sixzman8.codexremote.Pc
import io.github.sixzman8.codexremote.PcList
import io.github.sixzman8.codexremote.RemoteAction
import io.github.sixzman8.codexremote.RightButton
import io.github.sixzman8.codexremote.ShutDown
import io.github.sixzman8.codexremote.Tone
import io.github.sixzman8.codexremote.UpdateState
import io.github.sixzman8.codexremote.clockSkewText
import kotlinx.coroutines.async
import kotlinx.coroutines.launch

/** What only the activity can do: the QR scanner, the nearby devices permission, and the system installer. */
class AppActions(
    val scanQr: () -> Unit,
    val requestLocalNetwork: () -> Unit,
    val openAppSettings: () -> Unit,
    val install: () -> Unit,
)

private enum class Screen { Main, Manage }

@Composable
fun RemoteApp(vm: AppViewModel, actions: AppActions) {
    val pcs by vm.pcs.collectAsStateWithLifecycle()
    val selectedId by vm.selectedId.collectAsStateWithLifecycle()
    val links by vm.links.collectAsStateWithLifecycle()
    val rechecking by vm.rechecking.collectAsStateWithLifecycle()
    val waking by vm.waking.collectAsStateWithLifecycle()
    val shutDown by vm.shutDown.collectAsStateWithLifecycle()
    val screens by vm.screens.collectAsStateWithLifecycle()
    val message by vm.message.collectAsStateWithLifecycle()
    val update by vm.update.collectAsStateWithLifecycle()
    val updateDismissed by vm.updateDismissed.collectAsStateWithLifecycle()
    val localNetworkAllowed by vm.localNetworkAllowed.collectAsStateWithLifecycle()
    var screen by rememberSaveable { mutableStateOf(Screen.Main) }

    BackHandler(enabled = screen == Screen.Manage) {
        screen = Screen.Main
        vm.clearMessage()
    }

    val banner: @Composable () -> Unit = {
        UpdateBanner(update, updateDismissed, onUpdate = vm::downloadUpdate, onLater = vm::dismissUpdate, onInstall = actions.install)
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Palette.Bg)
            .windowInsetsPadding(WindowInsets.safeDrawing)
            .padding(start = 14.dp, end = 14.dp, top = 18.dp, bottom = 16.dp),
    ) {
        val selected = pcs.firstOrNull { it.id == selectedId } ?: pcs.firstOrNull()
        when {
            screen == Screen.Manage -> ManageScreen(
                pcs = pcs,
                links = links,
                localNetworkAllowed = localNetworkAllowed,
                message = message,
                update = update,
                onBack = {
                    screen = Screen.Main
                    vm.clearMessage()
                },
                onScan = actions.scanQr,
                onRename = vm::rename,
                onMove = vm::move,
                onDelete = vm::remove,
                onCheckUpdate = { vm.checkForUpdate(manual = true) },
                onDownloadUpdate = vm::downloadUpdate,
                onInstall = actions.install,
            )
            selected == null -> EmptyScreen(message = message, banner = banner, onScan = actions.scanQr)
            else -> MainScreen(
                pcs = pcs,
                selected = selected,
                links = links,
                rechecking = selected.id in rechecking,
                wakingSeconds = waking[selected.id],
                shutDown = selected.id in shutDown,
                screen = screens[selected.id],
                localNetworkAllowed = localNetworkAllowed,
                message = message,
                banner = banner,
                onSelect = vm::select,
                onManage = {
                    screen = Screen.Manage
                    vm.clearMessage()
                },
                onRecheck = vm::recheck,
                onScan = actions.scanQr,
                onAllow = actions.requestLocalNetwork,
                onOpenSettings = actions.openAppSettings,
                onSend = vm::send,
                onWake = vm::wake,
                onCancelWake = vm::cancelWake,
            )
        }
    }
}

// ---- A · first run ----

@Composable
private fun EmptyScreen(message: Message?, banner: @Composable () -> Unit, onScan: () -> Unit) {
    Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        TopBar("PC 리모컨")
        banner()
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = maxHeight)
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 8.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp, Alignment.CenterVertically),
            ) {
                Text("아직 등록한 PC가 없습니다", color = Palette.Text, fontSize = 22.sp, fontWeight = FontWeight.Bold, lineHeight = 1.35.em)
                Column {
                    Step(1, "PC 미터기에서 ", "⚙ 설정 → 폰 리모컨", "을 켭니다.")
                    Step(2, "아래 버튼을 누르고 PC 화면의 ", "PC 등록 QR", "을 찍습니다.")
                }
                PlainButton("QR 찍어서 PC 추가", onScan, Modifier.fillMaxWidth(), primary = true)
                Text(
                    "처음 한 번 '근처 기기(같은 와이파이) 접근'을 물으면 허용을 눌러 주세요.",
                    color = Palette.Muted,
                    fontSize = 13.sp,
                    lineHeight = 1.5.em,
                    modifier = Modifier.padding(start = 4.dp, end = 4.dp, top = 2.dp),
                )
                if (message != null) StatusLine(message.text, message.tone)
            }
        }
    }
}

@Composable
private fun Step(number: Int, before: String, bold: String, after: String) {
    Row {
        Text("$number.", color = Palette.Muted, fontSize = 14.5.sp, lineHeight = 1.6.em, modifier = Modifier.width(20.dp))
        Text(
            buildAnnotatedString {
                append(before)
                withStyle(SpanStyle(fontWeight = FontWeight.Bold)) { append(bold) }
                append(after)
            },
            color = Palette.Muted,
            fontSize = 14.5.sp,
            lineHeight = 1.6.em,
        )
    }
}

// ---- B, C, D · the remote ----

@Composable
private fun MainScreen(
    pcs: List<Pc>,
    selected: Pc,
    links: Map<String, Link>,
    rechecking: Boolean,
    wakingSeconds: Long?,
    shutDown: Boolean,
    screen: String?,
    localNetworkAllowed: Boolean,
    message: Message?,
    banner: @Composable () -> Unit,
    onSelect: (String) -> Unit,
    onManage: () -> Unit,
    onRecheck: (String) -> Unit,
    onScan: () -> Unit,
    onAllow: () -> Unit,
    onOpenSettings: () -> Unit,
    onSend: suspend (Pc, RemoteAction) -> Boolean,
    onWake: suspend (Pc) -> Boolean,
    onCancelWake: (String) -> Unit,
) {
    val homeBlocked = Addresses.homeBlocked(selected, localNetworkAllowed)
    val link = shownLink(selected, links, localNetworkAllowed)
    val reachable = link == Link.Online || link == Link.Checking
    val waking = wakingSeconds != null
    val left = Buttons.left(link, screen)
    val right = Buttons.right(link, selected, waking)
    val powerOnOnly = ShutDown.onlyPowerOn(shutDown, link, waking)
    Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        TopBar("PC 리모컨", trailing = { IconSquareButton(Icons.Menu, "PC 관리", onManage) })
        banner()
        PcTabs(pcs, selected.id, links, localNetworkAllowed, onSelect)
        val recheckButton: @Composable androidx.compose.foundation.layout.RowScope.() -> Unit = {
            PlainButton(if (rechecking) "확인 중…" else "다시 확인", { onRecheck(selected.id) }, enabled = !rechecking)
        }
        val recheckButtons: @Composable androidx.compose.foundation.layout.RowScope.() -> Unit = {
            recheckButton()
            PlainButton("QR 다시 찍기", onScan)
        }
        when {
            homeBlocked -> Notice("같은 와이파이의 PC에 연결하려면 '근처 기기' 접근을 허용해야 합니다.", bad = true) {
                PlainButton("허용하기", onAllow, primary = true)
                PlainButton("설정 열기", onOpenSettings)
            }
            link == Link.LinkChanged -> Notice(
                "${selected.name}의 연결 정보가 바뀌었습니다. PC 미터기의 ⚙ 설정 → 폰 리모컨에서 PC 등록 QR을 다시 찍어 주세요.",
                bad = true,
                buttons = recheckButtons,
            )
            link == Link.ClockSkew -> Notice(clockSkewText(selected.name), bad = true, buttons = recheckButton)
            link == Link.Offline -> Notice(if (shutDown) ShutDown.offlineText(selected) else Buttons.offlineText(selected), bad = true, buttons = recheckButton)
        }
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            // A new PC, a toggled button or the switch to and from 켜기 gets a fresh hold (and the first page), so a hold never
            // carries over to another PC or action.
            androidx.compose.runtime.key(selected.id, powerOnOnly) {
                // A swipe shows 다시 시작 and 컴 종료 in the same two slots; the row goes back to the first page after each
                // action and on every return to the foreground, so they never sit where 화면 끄기 and 절전 are expected.
                val pages = rememberPagerState { 2 }
                val pageScope = rememberCoroutineScope()
                LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { pageScope.launch { pages.scrollToPage(0) } }
                // Runs in this screen's scope, not the button's: a swipe disposes the button, and the row must still come back when the action ends.
                val runAction: suspend (suspend () -> Boolean) -> Boolean = { action ->
                    pageScope.async {
                        try {
                            action()
                        } finally {
                            pageScope.launch { pages.animateScrollToPage(0) }
                        }
                    }.await()
                }
                val leftButton: @Composable (Modifier) -> Unit = { m ->
                    androidx.compose.runtime.key(left) {
                        when (left) {
                            LeftButton.ScreenOff ->
                                HoldButton(Icons.Monitor, "화면 끄기", Palette.Off, Palette.OffSoft, reachable, { runAction { onSend(selected, RemoteAction.ScreenOff) } }, m)
                            LeftButton.ScreenOn ->
                                HoldButton(Icons.Monitor, "화면 켜기", Palette.Off, Palette.OffSoft, reachable, { runAction { onSend(selected, RemoteAction.ScreenOn) } }, m)
                        }
                    }
                }
                val rightButton: @Composable (Modifier) -> Unit = { m ->
                    androidx.compose.runtime.key(right) {
                        when (right) {
                            RightButton.Sleep ->
                                HoldButton(Icons.Moon, "절전", Palette.Sleep, Palette.SleepSoft, reachable, { runAction { onSend(selected, RemoteAction.Sleep) } }, m)
                            RightButton.Wake -> {
                                val progress = "깨우는 중… ${wakingSeconds ?: 0}초 · 눌러서 취소"
                                HoldButton(
                                    Icons.Power, "절전 해제", Palette.Good, Palette.WakeSoft, !waking, { runAction { onWake(selected) } }, m,
                                    disabledHint = progress, sendingHint = progress, doneHint = "깨어났습니다",
                                    onTap = if (waking) ({ onCancelWake(selected.id) }) else null,
                                )
                            }
                        }
                    }
                }
                val restartButton: @Composable (Modifier) -> Unit = { m ->
                    HoldButton(Icons.Restart, "다시 시작", Palette.Off, Palette.OffSoft, reachable, { runAction { onSend(selected, RemoteAction.Restart) } }, m)
                }
                val shutdownButton: @Composable (Modifier) -> Unit = { m ->
                    HoldButton(Icons.Power, "컴 종료", Palette.Bad, Palette.BadSoft, reachable, { runAction { onSend(selected, RemoteAction.Shutdown) } }, m)
                }
                val wide = maxWidth > maxHeight
                if (powerOnOnly) {
                    val progress = "켜는 중… ${wakingSeconds ?: 0}초 · 눌러서 취소"
                    HoldButton(
                        Icons.Power, "켜기", Palette.Good, Palette.WakeSoft, ShutDown.canPowerOn(selected, waking), { onWake(selected) },
                        Modifier.fillMaxSize(),
                        disabledHint = if (waking) progress else "PC의 전원 버튼으로 켜 주세요", sendingHint = progress, doneHint = "켜졌습니다",
                        onTap = if (waking) ({ onCancelWake(selected.id) }) else null,
                    )
                } else {
                    HorizontalPager(pages, Modifier.fillMaxSize(), pageSpacing = 12.dp) { page ->
                        val first = if (page == 0) leftButton else restartButton
                        val second = if (page == 0) rightButton else shutdownButton
                        if (wide) {
                            Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                first(Modifier.weight(1f).fillMaxHeight())
                                second(Modifier.weight(1f).fillMaxHeight())
                            }
                        } else {
                            Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                                first(Modifier.weight(1f).fillMaxWidth())
                                second(Modifier.weight(1f).fillMaxWidth())
                            }
                        }
                    }
                }
            }
        }
        StatusLine(message?.text, message?.tone ?: Tone.Neutral)
    }
}

@Composable
private fun PcTabs(pcs: List<Pc>, selectedId: String, links: Map<String, Link>, localNetworkAllowed: Boolean, onSelect: (String) -> Unit) {
    val scroll = pcs.size > 3
    Row(
        modifier = Modifier.fillMaxWidth().then(if (scroll) Modifier.horizontalScroll(rememberScrollState()) else Modifier),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        pcs.forEach { pc ->
            val link = shownLink(pc, links, localNetworkAllowed)
            PcTab(pc, pc.id == selectedId, link, { onSelect(pc.id) }, if (scroll) Modifier.width(132.dp) else Modifier.weight(1f))
        }
    }
}

@Composable
private fun PcTab(pc: Pc, selected: Boolean, link: Link, onClick: () -> Unit, modifier: Modifier) {
    val shape = RoundedCornerShape(16.dp)
    val color = if (selected) Palette.Text else Palette.Muted
    Column(
        modifier = modifier
            .defaultMinSize(minHeight = 52.dp)
            .clip(shape)
            .background(if (selected) Palette.TabSelected else Palette.Card)
            .border(1.dp, if (selected) Palette.Text else Palette.Line, shape)
            .selectable(selected = selected, role = Role.Tab, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 6.dp),
        verticalArrangement = Arrangement.Center,
    ) {
        Text(pc.name, color = color, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            Box(Modifier.size(7.dp).clip(CircleShape).background(dotColor(link)))
            Text(linkText(link), color = color, fontSize = 12.sp, maxLines = 1)
        }
    }
}

/** A PC that only the missing nearby devices permission keeps from being reached shows as offline. */
private fun shownLink(pc: Pc, links: Map<String, Link>, localNetworkAllowed: Boolean): Link =
    if (Addresses.homeBlocked(pc, localNetworkAllowed)) Link.Offline else links[pc.id] ?: Link.Checking

private fun dotColor(link: Link): Color = when (link) {
    Link.Online -> Palette.Good
    Link.Checking -> Palette.Muted
    Link.Offline, Link.LinkChanged, Link.ClockSkew -> Palette.Bad
}

private fun linkText(link: Link) = when (link) {
    Link.Online -> "연결됨"
    Link.Checking -> "확인 중"
    Link.Offline, Link.LinkChanged, Link.ClockSkew -> "연결 안 됨"
}

// ---- F · update banner ----

@Composable
private fun UpdateBanner(state: UpdateState, dismissed: Boolean, onUpdate: () -> Unit, onLater: () -> Unit, onInstall: () -> Unit) {
    when (state) {
        is UpdateState.Available -> if (!dismissed) Notice("새 버전 ${Korean.iGa(state.info.versionName)} 나왔습니다.", bad = false) {
            PlainButton("업데이트", onUpdate, primary = true)
            PlainButton("나중에", onLater)
        }
        is UpdateState.Downloading -> Notice("새 버전 ${Korean.eulReul(state.info.versionName)} 받는 중입니다… ${state.percent}%", bad = false)
        is UpdateState.Ready -> if (!dismissed) Notice("새 버전 ${Korean.eulReul(state.info.versionName)} 받았습니다. 설치 화면에서 '업데이트'를 눌러 주세요.", bad = false) {
            PlainButton("설치", onInstall, primary = true)
            PlainButton("나중에", onLater)
        }
        is UpdateState.Failed -> if (!dismissed) Notice("새 버전을 받지 못했거나 파일 확인에 실패해 설치하지 않았습니다. 잠시 뒤 다시 시도해 주세요.", bad = true) {
            PlainButton("다시 시도", onUpdate)
            PlainButton("나중에", onLater)
        }
        else -> Unit
    }
}

// ---- E · PC list and app info ----

@Composable
private fun ManageScreen(
    pcs: List<Pc>,
    links: Map<String, Link>,
    localNetworkAllowed: Boolean,
    message: Message?,
    update: UpdateState,
    onBack: () -> Unit,
    onScan: () -> Unit,
    onRename: (String, String) -> Unit,
    onMove: (String, Int) -> Unit,
    onDelete: (String) -> Unit,
    onCheckUpdate: () -> Unit,
    onDownloadUpdate: () -> Unit,
    onInstall: () -> Unit,
) {
    var renaming by remember { mutableStateOf<Pc?>(null) }
    var deleting by remember { mutableStateOf<Pc?>(null) }
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        TopBar("PC 관리", leading = { IconSquareButton(Icons.Back, "뒤로", onBack) })
        if (pcs.isNotEmpty()) {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                pcs.forEachIndexed { index, pc ->
                    val link = shownLink(pc, links, localNetworkAllowed)
                    PcItem(
                        pc = pc,
                        detail = "${pc.host} · ${linkText(link)}",
                        canMoveUp = index > 0,
                        canMoveDown = index < pcs.lastIndex,
                        onRename = { renaming = pc },
                        onMove = { onMove(pc.id, it) },
                        onDelete = { deleting = pc },
                    )
                }
            }
        }
        PlainButton("QR 찍어서 PC 추가", onScan, Modifier.fillMaxWidth(), primary = true)
        if (message != null) StatusLine(message.text, message.tone)
        Text(
            "PC 오른쪽 ⋮ 버튼(또는 길게 누르기)에서 순서 바꾸기·삭제를 할 수 있습니다. 같은 PC의 QR을 다시 찍으면 새로 추가되지 않고 주소만 고쳐집니다.",
            color = Palette.Muted,
            fontSize = 13.sp,
            lineHeight = 1.5.em,
            modifier = Modifier.padding(start = 4.dp, end = 4.dp, top = 2.dp),
        )
        Text("앱 정보", color = Palette.Muted, fontSize = 13.sp, modifier = Modifier.padding(start = 4.dp, end = 4.dp, top = 6.dp))
        val (detail, button) = when (update) {
            UpdateState.Idle, UpdateState.Checking -> "확인 중…" to null
            UpdateState.UpToDate -> "최신 버전입니다" to ("업데이트 확인" to onCheckUpdate)
            UpdateState.CheckFailed -> "업데이트를 확인하지 못했습니다" to ("업데이트 확인" to onCheckUpdate)
            is UpdateState.Available -> "새 버전 ${Korean.iGa(update.info.versionName)} 나왔습니다" to ("업데이트" to onDownloadUpdate)
            is UpdateState.Downloading -> "새 버전을 받는 중… ${update.percent}%" to null
            is UpdateState.Ready -> "새 버전을 받았습니다" to ("설치" to onInstall)
            is UpdateState.Failed -> "새 버전을 받지 못했습니다" to ("다시 시도" to onDownloadUpdate)
        }
        Item(title = "버전 ${BuildConfig.VERSION_NAME}", detail = detail) {
            PlainButton(button?.first ?: "업데이트 확인", button?.second ?: {}, enabled = button != null)
        }
    }

    renaming?.let { pc ->
        RenameDialog(pc, onDismiss = { renaming = null }, onSave = {
            onRename(pc.id, it)
            renaming = null
        })
    }
    deleting?.let { pc ->
        AlertDialog(
            onDismissRequest = { deleting = null },
            title = { Text("PC 삭제") },
            text = { Text("${Korean.eulReul(pc.name)} 목록에서 지울까요? 다시 쓰려면 PC 등록 QR을 다시 찍으면 됩니다.") },
            confirmButton = {
                TextButton(onClick = {
                    onDelete(pc.id)
                    deleting = null
                }) { Text("삭제", color = Palette.Bad) }
            },
            dismissButton = { TextButton(onClick = { deleting = null }) { Text("취소", color = Palette.Text) } },
            containerColor = Palette.Card,
            titleContentColor = Palette.Text,
            textContentColor = Palette.Muted,
        )
    }
}

@Composable
private fun PcItem(
    pc: Pc,
    detail: String,
    canMoveUp: Boolean,
    canMoveDown: Boolean,
    onRename: () -> Unit,
    onMove: (Int) -> Unit,
    onDelete: () -> Unit,
) {
    var menu by remember { mutableStateOf(false) }
    Item(
        title = pc.name,
        detail = detail,
        modifier = Modifier
            .pointerInput(Unit) { detectTapGestures(onLongPress = { menu = true }) }
            .semantics { onLongClick(label = "순서 바꾸기·삭제") { menu = true; true } },
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            PlainButton("이름 바꾸기", onRename)
            Box {
                Box(
                    modifier = Modifier
                        .size(40.dp)
                        .clip(CircleShape)
                        .clickable(role = Role.Button, onClickLabel = "더보기") { menu = true },
                    contentAlignment = Alignment.Center,
                ) {
                    Text("⋮", color = Palette.Muted, fontSize = 22.sp, fontWeight = FontWeight.Bold)
                }
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }, containerColor = Palette.Button) {
                    if (canMoveUp) DropdownMenuItem(text = { Text("위로 옮기기", color = Palette.Text) }, onClick = { menu = false; onMove(-1) })
                    if (canMoveDown) DropdownMenuItem(text = { Text("아래로 옮기기", color = Palette.Text) }, onClick = { menu = false; onMove(1) })
                    DropdownMenuItem(text = { Text("삭제", color = Palette.Bad) }, onClick = { menu = false; onDelete() })
                }
            }
        }
    }
}

/** The mockup's `.item` card: a title, a small detail line and the trailing controls on the right. */
@Composable
private fun Item(title: String, detail: String, modifier: Modifier = Modifier, button: @Composable () -> Unit) {
    val shape = RoundedCornerShape(18.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(Palette.Card)
            .border(1.dp, Palette.Line, shape)
            .padding(start = 14.dp, top = 12.dp, end = 12.dp, bottom = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, color = Palette.Text, fontSize = 16.sp, fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(detail, color = Palette.Muted, fontSize = 12.5.sp)
        }
        button()
    }
}

@Composable
private fun RenameDialog(pc: Pc, onDismiss: () -> Unit, onSave: (String) -> Unit) {
    var text by remember { mutableStateOf(pc.name) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("이름 바꾸기") },
        text = {
            OutlinedTextField(
                value = text,
                onValueChange = { text = it.take(PcList.MAX_NAME_LENGTH) },
                singleLine = true,
                label = { Text("앱에 보일 이름") },
            )
        },
        confirmButton = { TextButton(onClick = { onSave(text) }, enabled = text.isNotBlank()) { Text("저장") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("취소") } },
        containerColor = Palette.Card,
        titleContentColor = Palette.Text,
        textContentColor = Palette.Text,
    )
}
