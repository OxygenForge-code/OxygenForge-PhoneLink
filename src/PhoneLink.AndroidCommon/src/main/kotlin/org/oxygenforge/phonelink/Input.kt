package org.oxygenforge.phonelink

import android.os.SystemClock
import android.view.InputDevice
import android.view.KeyCharacterMap
import android.view.KeyEvent
import android.view.MotionEvent

/** Injects input into the Android input pipeline. */
interface InputInjector {
    val label: String
    fun touch(action: TouchAction, x: Int, y: Int, pressure: Int)
    fun key(action: KeyAction, keyCode: Int, metaState: Int, repeat: Int)
    fun text(text: String)
    fun scroll(x: Int, y: Int, hScroll: Float, vScroll: Float)
    fun release()
}

/**
 * Injects events through the hidden InputManager.injectInputEvent path, which is available to
 * the ADB shell UID (the same privilege `adb shell input` uses). No root required.
 */
class ShellInputInjector(private val log: (String) -> Unit) : InputInjector {

    private val inputManager: Any?
    private val injectMethod: java.lang.reflect.Method?
    private var downTime = 0L
    private var fallback = false

    override val label: String
        get() = if (fallback) "input command (slow fallback)" else "InputManager.injectInputEvent"

    init {
        var manager: Any? = null
        var method: java.lang.reflect.Method? = null
        try {
            val cls = Class.forName("android.hardware.input.InputManager")
            val instanceMethod = cls.getMethod("getInstance")
            instanceMethod.isAccessible = true
            manager = instanceMethod.invoke(null)
            method = cls.getMethod("injectInputEvent", android.view.InputEvent::class.java, Int::class.javaPrimitiveType)
            method.isAccessible = true
            log("Input injection: InputManager.injectInputEvent ready")
        } catch (e: Throwable) {
            log("InputManager reflection unavailable (" + e.javaClass.simpleName + ": " + e.message +
                "); falling back to the 'input' shell command")
            manager = null
            method = null
            fallback = true
        }
        inputManager = manager
        injectMethod = method
    }

    private fun inject(event: android.view.InputEvent): Boolean {
        val manager = inputManager
        val method = injectMethod
        if (manager == null || method == null) return false
        return try {
            // 0 == INJECT_INPUT_EVENT_MODE_ASYNC
            method.invoke(manager, event, 0) as? Boolean ?: false
        } catch (e: Throwable) {
            log("inject failed: " + e.message)
            false
        }
    }

    override fun touch(action: TouchAction, x: Int, y: Int, pressure: Int) {
        if (fallback) {
            shellTouch(action, x, y)
            return
        }
        val now = SystemClock.uptimeMillis()
        val motionAction = when (action) {
            TouchAction.DOWN -> {
                downTime = now
                MotionEvent.ACTION_DOWN
            }
            TouchAction.UP -> MotionEvent.ACTION_UP
            TouchAction.MOVE -> MotionEvent.ACTION_MOVE
            TouchAction.CANCEL -> MotionEvent.ACTION_CANCEL
            TouchAction.HOVER_MOVE -> MotionEvent.ACTION_HOVER_MOVE
        }

        val event = MotionEvent.obtain(downTime, now, motionAction, x.toFloat(), y.toFloat(), 0)
        try {
            event.source = InputDevice.SOURCE_TOUCHSCREEN
            if (!inject(event)) shellTouch(action, x, y)
        } finally {
            event.recycle()
        }
    }

    override fun key(action: KeyAction, keyCode: Int, metaState: Int, repeat: Int) {
        if (fallback) {
            shellKey(action, keyCode)
            return
        }
        val now = SystemClock.uptimeMillis()
        val androidAction = if (action == KeyAction.DOWN) KeyEvent.ACTION_DOWN else KeyEvent.ACTION_UP
        val event = KeyEvent(now, now, androidAction, keyCode, repeat, metaState)
        event.setSource(InputDevice.SOURCE_KEYBOARD)
        if (!inject(event)) shellKey(action, keyCode)
    }

    override fun text(text: String) {
        if (fallback) {
            shellText(text)
            return
        }
        try {
            val map = KeyCharacterMap.load(KeyCharacterMap.VIRTUAL_KEYBOARD)
            val events = map.getEvents(text.toCharArray())
            if (events == null || events.isEmpty()) {
                shellText(text)
                return
            }
            for (event in events) {
                event.setSource(InputDevice.SOURCE_KEYBOARD)
                inject(event)
            }
        } catch (e: Throwable) {
            log("text injection failed: " + e.message)
            shellText(text)
        }
    }

    override fun scroll(x: Int, y: Int, hScroll: Float, vScroll: Float) {
        if (fallback) return
        val now = SystemClock.uptimeMillis()
        val properties = arrayOf(MotionEvent.PointerProperties().apply {
            id = 0
            toolType = MotionEvent.TOOL_TYPE_FINGER
        })
        val coords = arrayOf(MotionEvent.PointerCoords().apply {
            this.x = x.toFloat()
            this.y = y.toFloat()
            pressure = 1f
            size = 1f
            setAxisValue(MotionEvent.AXIS_HSCROLL, hScroll)
            setAxisValue(MotionEvent.AXIS_VSCROLL, vScroll)
        })
        val event = MotionEvent.obtain(
            downTime, now, MotionEvent.ACTION_SCROLL, 1, properties, coords,
            0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0,
        )
        try {
            inject(event)
        } finally {
            event.recycle()
        }
    }

    override fun release() {}

    private fun shellTouch(action: TouchAction, x: Int, y: Int) {
        if (action != TouchAction.DOWN) return
        exec("input", "tap", x.toString(), y.toString())
    }

    private fun shellKey(action: KeyAction, keyCode: Int) {
        if (action != KeyAction.DOWN) return
        exec("input", "keyevent", keyCode.toString())
    }

    private fun shellText(text: String) {
        exec("input", "text", text.replace(" ", "%s"))
    }

    private fun exec(vararg command: String) {
        try {
            ProcessBuilder(*command).redirectErrorStream(true).start()
        } catch (e: Exception) {
            log("shell input failed: " + e.message)
        }
    }
}
