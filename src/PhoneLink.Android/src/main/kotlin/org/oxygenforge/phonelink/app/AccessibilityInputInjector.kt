package org.oxygenforge.phonelink.app

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.os.Build
import android.os.Bundle
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import org.oxygenforge.phonelink.InputInjector
import org.oxygenforge.phonelink.KeyAction
import org.oxygenforge.phonelink.TouchAction

/**
 * Input injection through the Accessibility API. This is the only non-ADB way a normal app may
 * synthesise touches and text, and it needs the user to enable the service explicitly.
 *
 * Known limit: Android has no "continuous pointer" accessibility API. A drag is therefore
 * replayed as a single gesture when the button is released, so dragging is slightly delayed
 * compared with the ADB-trusted mode which injects real MotionEvents.
 */
class AccessibilityInputInjector(private val service: AccessibilityService) : InputInjector {

    override val label: String = "AccessibilityService gestures"

    private val path = Path()
    private var downX = 0f
    private var downY = 0f
    private var pressed = false

    override fun touch(action: TouchAction, x: Int, y: Int, pressure: Int) {
        when (action) {
            TouchAction.DOWN -> {
                pressed = true
                downX = x.toFloat()
                downY = y.toFloat()
                path.reset()
                path.moveTo(downX, downY)
            }
            TouchAction.MOVE, TouchAction.HOVER_MOVE -> {
                if (pressed) path.lineTo(x.toFloat(), y.toFloat())
            }
            TouchAction.UP -> {
                if (!pressed) return
                pressed = false
                path.lineTo(x.toFloat(), y.toFloat())
                dispatch(path)
            }
            TouchAction.CANCEL -> {
                pressed = false
                path.reset()
            }
        }
    }

    private fun dispatch(gesturePath: Path) {
        val duration = 40L
        val description = GestureDescription.Builder()
            .addStroke(GestureDescription.StrokeDescription(gesturePath, 0, duration))
            .build()
        service.dispatchGesture(description, null, null)
    }

    override fun key(action: KeyAction, keyCode: Int, metaState: Int, repeat: Int) {
        if (action != KeyAction.DOWN) return
        when (keyCode) {
            android.view.KeyEvent.KEYCODE_BACK -> service.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK)
            android.view.KeyEvent.KEYCODE_HOME -> service.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)
            android.view.KeyEvent.KEYCODE_APP_SWITCH -> service.performGlobalAction(AccessibilityService.GLOBAL_ACTION_RECENTS)
            android.view.KeyEvent.KEYCODE_DEL -> editFocusedText { it.dropLast(1) }
            android.view.KeyEvent.KEYCODE_ENTER -> editFocusedText { "$it\n" }
            else -> {
                // Other keys have no accessibility equivalent; text arrives via the text channel.
            }
        }
    }

    override fun text(text: String) = editFocusedText { it + text }

    override fun scroll(x: Int, y: Int, hScroll: Float, vScroll: Float) {
        // Two-finger scroll cannot be synthesised; approximate with a vertical swipe.
        val distance = (-vScroll * 120f).coerceIn(-1200f, 1200f)
        if (distance == 0f) return
        val path = Path()
        path.moveTo(x.toFloat(), y.toFloat())
        path.lineTo(x.toFloat(), y + distance)
        dispatch(path)
    }

    override fun release() {
        pressed = false
        path.reset()
    }

    private fun editFocusedText(transform: (String) -> String) {
        val root = service.rootInActiveWindow ?: return
        val focused = root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT) ?: return
        if (!focused.isEditable) return

        val current = focused.text?.toString() ?: ""
        val updated = transform(current)
        val arguments = Bundle().apply {
            putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, updated)
        }
        focused.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, arguments)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) focused.refresh()
    }
}

/**
 * Hosts the single AccessibilityService instance so the capture service can inject input.
 */
class PhoneLinkAccessibilityService : AccessibilityService() {

    override fun onServiceConnected() {
        super.onServiceConnected()
        instance = this
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        // No event processing: this service only injects input.
    }

    override fun onInterrupt() {
        // Nothing to interrupt.
    }

    override fun onDestroy() {
        if (instance === this) instance = null
        super.onDestroy()
    }

    companion object {
        @Volatile
        var instance: PhoneLinkAccessibilityService? = null
            private set

        fun isConnected(): Boolean = instance != null

        /**
         * Whether the platform has this service switched on. Reading the secure setting is
         * authoritative: the live instance is null until the system binds the service, which can
         * happen well after the user flipped the toggle (or immediately after a force-stop).
         */
        fun isEnabled(context: android.content.Context): Boolean {
            if (instance != null) return true
            val cr = context.contentResolver
            val enabled = android.provider.Settings.Secure.getInt(
                cr, android.provider.Settings.Secure.ACCESSIBILITY_ENABLED, 0,
            ) == 1
            if (!enabled) return false
            val services = android.provider.Settings.Secure.getString(
                cr, android.provider.Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES,
            ).orEmpty()
            val component = context.packageName + "/" + PhoneLinkAccessibilityService::class.java.name
            return services.split(':').any { it.equals(component, ignoreCase = true) }
        }
    }
}
