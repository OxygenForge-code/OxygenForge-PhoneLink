import org.oxygenforge.phonelink.DeviceInfoMessage
import org.oxygenforge.phonelink.Frames
import org.oxygenforge.phonelink.MessageType
import org.oxygenforge.phonelink.Protocol
import org.oxygenforge.phonelink.TouchAction
import org.oxygenforge.phonelink.TouchInputMessage
import org.oxygenforge.phonelink.KeyInputMessage
import org.oxygenforge.phonelink.KeyAction
import org.oxygenforge.phonelink.ScrollInputMessage
import org.oxygenforge.phonelink.TextInputMessage
import org.oxygenforge.phonelink.ControlMessage
import org.oxygenforge.phonelink.ControlCommand
import java.io.ByteArrayInputStream
import java.io.File
import kotlin.system.exitProcess

/**
 * Cross-language conformance check: every frame produced by the Windows client
 * (tests/fixtures/protocol_vectors.txt) must parse here and re-encode to identical bytes.
 */
object ProtocolCheck {
    private var failures = 0

    @JvmStatic
    fun main(args: Array<String>) {
        val path = args.firstOrNull() ?: "../fixtures/protocol_vectors.txt"
        val file = File(path)
        if (!file.exists()) {
            println("FAIL: vector file not found: " + file.absolutePath)
            exitProcess(2)
        }

        var checked = 0
        for (rawLine in file.readLines()) {
            val line = rawLine.trim()
            if (line.isEmpty() || line.startsWith("#")) continue
            val space = line.indexOf(' ')
            if (space <= 0) continue
            val name = line.substring(0, space)
            val hex = line.substring(space + 1).trim()
            val bytes = hexToBytes(hex)

            val frame = Frames.read(ByteArrayInputStream(bytes))
            if (frame == null) {
                fail(name, "decoded to null")
                continue
            }
            val reencoded = Frames.encode(frame.type, frame.flags, frame.payload)
            if (!reencoded.contentEquals(bytes)) {
                fail(name, "re-encode mismatch\n  expected " + toHex(bytes) + "\n  actual   " + toHex(reencoded))
                continue
            }
            verifySemantics(name, frame.type, frame.payload)
            checked++
        }

        println("Protocol check: $checked vectors verified, $failures failures")
        exitProcess(if (failures == 0) 0 else 1)
    }

    private fun verifySemantics(name: String, type: MessageType, payload: ByteArray) {
        try {
            when (name) {
                "device_info" -> {
                    val info = DeviceInfoMessage.decode(payload)
                    expect(name, "width", 1080, info.width)
                    expect(name, "height", 2400, info.height)
                    expect(name, "density", 450, info.densityDpi)
                    expect(name, "model", "SM-M526BR", info.model)
                    expect(name, "release", "13", info.androidRelease)
                    expect(name, "sdk", 33, info.sdkInt)
                    expect(name, "fps", 60, info.maxFps)
                    expect(name, "bitrate", 8_000_000, info.bitrateBps)
                }
                "touch_down" -> {
                    val t = TouchInputMessage.decode(payload)
                    if (t.action != TouchAction.DOWN) fail(name, "action " + t.action)
                    expect(name, "x", 540, t.x)
                    expect(name, "y", 1200, t.y)
                    expect(name, "buttons", 1, t.buttons)
                }
                "touch_move" -> {
                    val t = TouchInputMessage.decode(payload)
                    if (t.action != TouchAction.MOVE) fail(name, "action " + t.action)
                    expect(name, "x", 541, t.x)
                }
                "touch_up" -> {
                    val t = TouchInputMessage.decode(payload)
                    if (t.action != TouchAction.UP) fail(name, "action " + t.action)
                }
                "key_down" -> {
                    val k = KeyInputMessage.decode(payload)
                    if (k.action != KeyAction.DOWN) fail(name, "action " + k.action)
                    expect(name, "keyCode", 66, k.keyCode)
                }
                "key_up" -> {
                    val k = KeyInputMessage.decode(payload)
                    if (k.action != KeyAction.UP) fail(name, "action " + k.action)
                }
                "text_input" -> expect(name, "text", "hello world", TextInputMessage.decode(payload))
                "text_unicode" -> expect(name, "text", "héllo wörld ✓", TextInputMessage.decode(payload))
                "scroll" -> {
                    val s = ScrollInputMessage.decode(payload)
                    expect(name, "x", 100, s.x)
                    expect(name, "y", 200, s.y)
                    if (kotlin.math.abs(s.vScroll - 3.25f) > 1e-6) fail(name, "vScroll " + s.vScroll)
                    if (kotlin.math.abs(s.hScroll + 0.5f) > 1e-6) fail(name, "hScroll " + s.hScroll)
                }
                "control_shutdown" -> {
                    val c = ControlMessage.decode(payload)
                    if (c.command != ControlCommand.SHUTDOWN) fail(name, "command " + c.command)
                }
                "control_clipboard" -> {
                    val c = ControlMessage.decode(payload)
                    if (c.command != ControlCommand.SET_CLIPBOARD) fail(name, "command " + c.command)
                    expect(name, "text", "copied", c.text ?: "null")
                }
            }
        } catch (e: Exception) {
            fail(name, "semantic decode threw " + e)
        }
    }

    private fun expect(name: String, field: String, expected: Any, actual: Any) {
        if (expected != actual) fail(name, "$field expected $expected but was $actual")
    }

    private fun fail(name: String, message: String) {
        failures++
        println("FAIL [" + name + "] " + message)
    }

    private fun hexToBytes(hex: String): ByteArray {
        require(hex.length % 2 == 0) { "odd hex length" }
        val out = ByteArray(hex.length / 2)
        for (i in out.indices) {
            out[i] = ((Character.digit(hex[i * 2], 16) shl 4) or Character.digit(hex[i * 2 + 1], 16)).toByte()
        }
        return out
    }

    private fun toHex(bytes: ByteArray): String =
        bytes.joinToString("") { String.format("%02x", it) }
}
