package io.github.sixzman8.codexremote.ui

import android.content.Context
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.roundToInt

private const val HOLD_MS = 600
private const val DRAIN_MS = HOLD_MS / 4
private const val RESET_AFTER_SEND_MS = 1500L

private val TOUCH_SLOP = 20.dp
private const val TICK_MS = 12L
private const val TICK_AMPLITUDE = 40

private enum class Phase { Idle, Holding, Draining, Sending, Done }

/** The 0.6 s hold is a safety delay, so it ignores "remove animations" / animator duration scale (0 would fire at once). */
private object RealTime : MotionDurationScale {
    override val scaleFactor = 1f
}

/**
 * The big hold-to-run button of the old Chrome remote: holding fills the gauge from the bottom over 0.6 s,
 * letting go (or sliding off) drains it, and a full gauge vibrates and runs [onFire].
 */
@Composable
fun HoldButton(
    icon: ImageVector,
    title: String,
    tone: Color,
    soft: Color,
    enabled: Boolean,
    onFire: suspend () -> Boolean,
    modifier: Modifier = Modifier,
    disabledHint: String = "연결되면 누를 수 있습니다",
    sendingHint: String = "보내는 중…",
    doneHint: String = "전송 완료",
    /** While set, one tap runs it instead of the hold (cancelling a running wake). */
    onTap: (() -> Unit)? = null,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val progress = remember { Animatable(0f) }
    var phase by remember { mutableStateOf(Phase.Idle) }
    var active by remember { mutableStateOf(false) }
    val currentEnabled by rememberUpdatedState(enabled)
    val currentOnFire by rememberUpdatedState(onFire)
    val currentOnTap by rememberUpdatedState(onTap)
    val shape = RoundedCornerShape(24.dp)
    val hint = when {
        phase == Phase.Done -> doneHint
        !enabled && phase != Phase.Sending -> disabledHint
        phase == Phase.Holding -> "계속 누르세요"
        phase == Phase.Sending -> sendingHint
        else -> "꾹 누르기"
    }

    Column(
        modifier = modifier
            .clip(shape)
            .background(Palette.Card)
            .drawBehind {
                val p = progress.value
                if (p > 0f) {
                    val top = size.height * (1f - p)
                    drawRect(soft, topLeft = Offset(0f, top), size = Size(size.width, size.height - top))
                    drawRect(tone, topLeft = Offset(0f, top), size = Size(size.width, minOf(3.dp.toPx(), size.height - top)))
                }
                val stroke = 1.dp.toPx()
                val color = if (active) tone else Palette.Line
                val radius = 24.dp.toPx() - stroke / 2
                drawRoundRect(
                    color = color,
                    topLeft = Offset(stroke / 2, stroke / 2),
                    size = Size(size.width - stroke, size.height - stroke),
                    cornerRadius = CornerRadius(radius, radius),
                    style = Stroke(
                        width = stroke,
                        pathEffect = if (enabled || active || onTap != null) null else PathEffect.dashPathEffect(floatArrayOf(3.dp.toPx(), 3.dp.toPx())),
                    ),
                )
            }
            .semantics {
                role = Role.Button
                contentDescription = title
                stateDescription = hint
                onTap?.let { tap -> onClick { tap(); true } }
            }
            .pointerInput(Unit) {
                awaitEachGesture {
                    val slop = TOUCH_SLOP.toPx()
                    val down = awaitFirstDown(requireUnconsumed = false)
                    val tap = currentOnTap
                    if (tap != null) {
                        down.consume()
                        while (true) {
                            // As in the hold below: a sideways swipe the page row takes is not a tap.
                            val change = awaitPointerEvent(PointerEventPass.Final).changes.firstOrNull { it.id == down.id } ?: return@awaitEachGesture
                            if (change.previousPressed && change.isConsumed) return@awaitEachGesture
                            val p = change.position
                            if (p.x < -slop || p.y < -slop || p.x > size.width + slop || p.y > size.height + slop) return@awaitEachGesture
                            if (!change.pressed) break
                        }
                        tick(context)
                        tap()
                        return@awaitEachGesture
                    }
                    if (!currentEnabled || (phase != Phase.Idle && phase != Phase.Draining)) return@awaitEachGesture
                    down.consume()
                    phase = Phase.Holding
                    active = true
                    tick(context)
                    val holdJob = scope.launch(RealTime) {
                        val from = progress.value
                        progress.animateTo(1f, tween(((1f - from) * HOLD_MS).roundToInt(), easing = LinearEasing))
                        phase = Phase.Sending
                        vibrate(context)
                        try {
                            if (currentOnFire()) {
                                phase = Phase.Done
                                delay(RESET_AFTER_SEND_MS)
                            }
                        } finally {
                            progress.snapTo(0f)
                            phase = Phase.Idle
                            active = false
                        }
                    }
                    while (true) {
                        // Moves are left unconsumed and read after the parents: a sideways swipe the page row takes ends the hold.
                        val event = awaitPointerEvent(PointerEventPass.Final)
                        val change = event.changes.firstOrNull { it.id == down.id } ?: break
                        // The first Final event is the down this button consumed itself; only a later consumed move is the pager's.
                        if (!change.pressed || (change.previousPressed && change.isConsumed)) break
                        val p = change.position
                        if (p.x < -slop || p.y < -slop || p.x > size.width + slop || p.y > size.height + slop) break
                    }
                    if (phase == Phase.Holding) {
                        holdJob.cancel()
                        phase = Phase.Draining
                        scope.launch(RealTime) {
                            val from = progress.value
                            progress.animateTo(0f, tween((from * DRAIN_MS).roundToInt(), easing = LinearEasing))
                            if (phase == Phase.Draining) {
                                phase = Phase.Idle
                                active = false
                            }
                        }
                    }
                }
            },
        verticalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterVertically),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        val dim = if (enabled || onTap != null || phase == Phase.Sending || phase == Phase.Done) 1f else 0.35f
        Icon(icon, contentDescription = null, tint = tone, modifier = Modifier.size(58.dp).alpha(dim))
        Text(title, color = Palette.Text, fontSize = 30.sp, fontWeight = FontWeight.Bold, modifier = Modifier.alpha(dim))
        Text(hint, color = if (active) Palette.Text else Palette.Muted, fontSize = 15.sp)
    }
}

private fun vibrate(context: Context) = vibrator(context)?.vibrate(VibrationEffect.createOneShot(40, VibrationEffect.DEFAULT_AMPLITUDE))

/** A weak 12 ms tick that tells the finger the hold has started. */
private fun tick(context: Context) = vibrator(context)?.vibrate(VibrationEffect.createOneShot(TICK_MS, TICK_AMPLITUDE))

private fun vibrator(context: Context): Vibrator? =
    if (Build.VERSION.SDK_INT >= 31) {
        context.getSystemService(VibratorManager::class.java)?.defaultVibrator
    } else {
        @Suppress("DEPRECATION")
        context.getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator
    }
