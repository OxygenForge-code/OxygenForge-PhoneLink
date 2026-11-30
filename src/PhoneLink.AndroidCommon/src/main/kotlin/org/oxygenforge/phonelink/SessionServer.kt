package org.oxygenforge.phonelink

import android.content.Context
import android.hardware.display.DisplayManager
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.view.Display
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicBoolean

data class ServerOptions(
    val port: Int = 27183,
    val codec: VideoCodec = VideoCodec.H264,
    val bitrateBps: Int = 8_000_000,
    val maxSize: Int = 1600,
    val maxFps: Int = 60,
    val displayId: Int = 0,
    val verbose: Boolean = true,
) {
    companion object {
        fun parse(args: Array<String>): ServerOptions {
            var options = ServerOptions()
            for (arg in args) {
                val parts = arg.split('=', limit = 2)
                if (parts.size != 2) continue
                val value = parts[1]
                options = when (parts[0].trimStart('-')) {
                    "port" -> options.copy(port = value.toIntOrNull() ?: options.port)
                    "codec" -> options.copy(codec = if (value.equals("h265", true) || value == "1") VideoCodec.H265 else VideoCodec.H264)
                    "bitrate" -> options.copy(bitrateBps = value.toIntOrNull() ?: options.bitrateBps)
                    "max-size" -> options.copy(maxSize = value.toIntOrNull() ?: options.maxSize)
                    "max-fps" -> options.copy(maxFps = value.toIntOrNull() ?: options.maxFps)
                    "display" -> options.copy(displayId = value.toIntOrNull() ?: 0)
                    "log" -> options.copy(verbose = value != "info")
                    else -> options
                }
            }
            return options
        }
    }
}

/** Physical display geometry, used for input coordinate mapping on the PC side. */
data class DisplayGeometry(
    val width: Int,
    val height: Int,
    val densityDpi: Int,
    val rotationDegrees: Int,
    val layerStack: Int = 0,
)

object DeviceInfoCollector {
    fun geometry(context: Context, displayId: Int): DisplayGeometry {
        val manager = context.getSystemService(Context.DISPLAY_SERVICE) as DisplayManager
        val display = if (displayId == 0) manager.getDisplay(Display.DEFAULT_DISPLAY) else manager.getDisplay(displayId)
        val metrics = android.util.DisplayMetrics()
        @Suppress("DEPRECATION")
        display.getRealMetrics(metrics)
        return DisplayGeometry(metrics.widthPixels, metrics.heightPixels, metrics.densityDpi, 0)
    }

    fun describe(width: Int, height: Int, densityDpi: Int, options: ServerOptions, displayId: Int): DeviceInfoMessage =
        DeviceInfoMessage(
            protocolVersion = Protocol.VERSION,
            width = width,
            height = height,
            densityDpi = densityDpi,
            codec = options.codec,
            maxFps = options.maxFps,
            bitrateBps = options.bitrateBps,
            displayId = displayId,
            model = Build.MODEL ?: "Android",
            androidRelease = Build.VERSION.RELEASE ?: "?",
            sdkInt = Build.VERSION.SDK_INT,
            deviceName = Build.DEVICE ?: "android",
        )

    /** Scales a display size so its longest edge is at most maxSize, keeping the aspect ratio even. */
    fun scaledSize(width: Int, height: Int, maxSize: Int): Pair<Int, Int> {
        if (maxSize <= 0) return width to height
        val longest = maxOf(width, height)
        if (longest <= maxSize) return width to height
        val factor = maxSize.toDouble() / longest
        // Even dimensions keep every hardware encoder happy.
        val w = (width * factor).toInt() and 0x7FFFFFFE
        val h = (height * factor).toInt() and 0x7FFFFFFE
        return w.coerceAtLeast(2) to h.coerceAtLeast(2)
    }
}

/**
 * One client connection: handshake, device info, video egress and input ingress.
 * The encoder writes video from its own callback thread; this thread reads input.
 */
class SessionServer(
    private val options: ServerOptions,
    private val source: ProjectionSource,
    private val injector: InputInjector,
    private val geometry: DisplayGeometry,
    private val log: (String) -> Unit,
) {
    private val closing = AtomicBoolean(false)
    private lateinit var encoder: ScreenEncoder
    private lateinit var writer: FrameWriter
    private var statsThread: HandlerThread? = null

    fun serve(socket: Socket) {
        socket.tcpNoDelay = true
        val input = BufferedInputStream(socket.getInputStream(), 64 * 1024)
        val output = BufferedOutputStream(socket.getOutputStream(), 256 * 1024)
        writer = FrameWriter(output)

        val handshake = Frames.read(input) ?: run {
            log("client closed before handshake")
            return
        }
        if (handshake.type != MessageType.HANDSHAKE) {
            writer.write(MessageType.ERROR, ErrorMessage.encode(1, "expected HANDSHAKE, got " + handshake.type))
            return
        }
        val (version, _, _) = HandshakeMessage.decode(handshake.payload)
        if (version != Protocol.VERSION) {
            writer.write(
                MessageType.ERROR,
                ErrorMessage.encode(2, "protocol version mismatch: client=" + version + " server=" + Protocol.VERSION),
            )
            log("handshake rejected: version " + version)
            return
        }

        writer.write(MessageType.HANDSHAKE_ACK, HandshakeAckMessage.encode(Protocol.VERSION, true, source.label))

        val info = DeviceInfoCollector.describe(geometry.width, geometry.height, geometry.densityDpi, options, options.displayId)
        writer.write(MessageType.DEVICE_INFO, info.encode())
        log("handshake complete; device=" + info.model + " android=" + info.androidRelease)

        encoder = ScreenEncoder(source, EncoderConfig(options.codec, source.width, source.height, options.bitrateBps, options.maxFps), writer, log)
        try {
            encoder.start()
        } catch (e: Throwable) {
            writer.write(MessageType.ERROR, ErrorMessage.encode(3, "encoder start failed: " + (e.message ?: e.javaClass.simpleName)))
            log("encoder start failed: " + e)
            return
        }

        startStatsLoop()

        try {
            inputLoop(input)
        } catch (e: Throwable) {
            log("input loop ended: " + (e.message ?: e.javaClass.simpleName))
        } finally {
            shutdown()
        }
    }

    private fun startStatsLoop() {
        val thread = HandlerThread("phonelink-stats").also { it.start() }
        statsThread = thread
        val handler = Handler(thread.looper)
        val tick = object : Runnable {
            override fun run() {
                if (closing.get()) return
                val (fps, bytes, dropped) = encoder.currentStats()
                // Also on stdout: this is the one line that tells capture/encode apart from the
                // Windows side when no picture appears.
                println("stats: fps=" + fps + " bytes=" + bytes + " dropped=" + dropped)
                try {
                    writer.write(MessageType.STATS, StatsMessage.encode(fps, 0, bytes, dropped.toInt()))
                } catch (_: Exception) {
                    return
                }
                handler.postDelayed(this, 1000)
            }
        }
        handler.postDelayed(tick, 1000)
    }

    private fun inputLoop(input: BufferedInputStream) {
        while (!closing.get()) {
            val frame = Frames.read(input) ?: break
            when (frame.type) {
                MessageType.TOUCH_INPUT -> {
                    val touch = TouchInputMessage.decode(frame.payload)
                    injector.touch(touch.action, touch.x, touch.y, touch.pressure)
                }
                MessageType.KEY_INPUT -> {
                    val key = KeyInputMessage.decode(frame.payload)
                    injector.key(key.action, key.keyCode, key.metaState, key.repeat)
                }
                MessageType.TEXT_INPUT -> injector.text(TextInputMessage.decode(frame.payload))
                MessageType.SCROLL_INPUT -> {
                    val scroll = ScrollInputMessage.decode(frame.payload)
                    injector.scroll(scroll.x, scroll.y, scroll.hScroll, scroll.vScroll)
                }
                MessageType.CONTROL -> handleControl(ControlMessage.decode(frame.payload))
                else -> log("ignoring message " + frame.type)
            }
        }
        log("client input stream closed")
    }

    private fun handleControl(control: ControlMessage) {
        when (control.command) {
            ControlCommand.SHUTDOWN -> {
                log("shutdown requested by client")
                closing.set(true)
            }
            ControlCommand.REQUEST_KEY_FRAME -> encoder.requestKeyFrame()
            ControlCommand.BACK -> injector.key(KeyAction.DOWN, android.view.KeyEvent.KEYCODE_BACK, 0, 0)
            ControlCommand.HOME -> injector.key(KeyAction.DOWN, android.view.KeyEvent.KEYCODE_HOME, 0, 0)
            ControlCommand.APP_SWITCH -> injector.key(KeyAction.DOWN, android.view.KeyEvent.KEYCODE_APP_SWITCH, 0, 0)
            ControlCommand.SCREEN_OFF -> log("screen off is not implemented in this build")
            ControlCommand.SCREEN_ON -> log("screen on is not implemented in this build")
            ControlCommand.ROTATE_DEVICE -> log("rotation requires restarting the stream in this build")
            ControlCommand.SET_CLIPBOARD -> log("clipboard sync is not implemented in this build")
            ControlCommand.SET_POWER_MODE -> log("power mode control is not implemented in this build")
        }
    }

    private fun shutdown() {
        if (!closing.compareAndSet(false, true)) return
        try { encoder.stop() } catch (_: Exception) {}
        try { source.release() } catch (_: Exception) {}
        try { injector.release() } catch (_: Exception) {}
        statsThread?.quitSafely()
        statsThread = null
        log("session shut down")
    }
}
