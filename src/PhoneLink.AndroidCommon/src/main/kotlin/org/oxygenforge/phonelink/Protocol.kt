package org.oxygenforge.phonelink

import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Wire protocol v1. This file must stay byte-for-byte compatible with
 * src/PhoneLink.Protocol in the Windows application; tests/protocol_vectors.txt
 * pins the layout for both sides.
 */
object Protocol {
    const val MAGIC: Int = 0x504C
    const val VERSION: Int = 1
    const val HEADER_SIZE: Int = 8
    const val MAX_PAYLOAD: Int = 32 * 1024 * 1024
}

enum class MessageType(val code: Int) {
    DEVICE_INFO(0x01),
    VIDEO_PACKET(0x02),
    AUDIO_PACKET(0x03),
    TOUCH_INPUT(0x10),
    KEY_INPUT(0x11),
    TEXT_INPUT(0x12),
    SCROLL_INPUT(0x13),
    CONTROL(0x14),
    LOG(0x20),
    STATS(0x21),
    HANDSHAKE(0x30),
    HANDSHAKE_ACK(0x31),
    ERROR(0x7F);

    companion object {
        fun fromCode(code: Int): MessageType? = entries.firstOrNull { it.code == code }
    }
}

object FrameFlags {
    const val NONE = 0
    const val KEY_FRAME = 1
    const val CODEC_CONFIG = 2
    const val END_OF_STREAM = 4
}

enum class TouchAction(val value: Int) { DOWN(0), UP(1), MOVE(2), CANCEL(3), HOVER_MOVE(4) }

enum class KeyAction(val value: Int) { DOWN(0), UP(1) }

enum class ControlCommand(val value: Int) {
    SHUTDOWN(0),
    REQUEST_KEY_FRAME(1),
    ROTATE_DEVICE(2),
    SCREEN_OFF(3),
    SCREEN_ON(4),
    BACK(5),
    HOME(6),
    APP_SWITCH(7),
    SET_CLIPBOARD(8),
    SET_POWER_MODE(9);

    companion object {
        fun fromValue(value: Int): ControlCommand? = entries.firstOrNull { it.value == value }
    }
}

enum class VideoCodec(val value: Int) { H264(0), H265(1) }

/** Little-endian payload writer. */
class PayloadWriter(initialCapacity: Int = 256) {
    private var buffer: ByteBuffer = ByteBuffer.allocate(initialCapacity).order(ByteOrder.LITTLE_ENDIAN)

    private fun ensure(extra: Int) {
        if (buffer.remaining() < extra) {
            val needed = buffer.position() + extra
            var capacity = buffer.capacity() * 2
            while (capacity < needed) capacity *= 2
            val grown = ByteBuffer.allocate(capacity).order(ByteOrder.LITTLE_ENDIAN)
            buffer.flip()
            grown.put(buffer)
            buffer = grown
        }
    }

    fun u8(value: Int): PayloadWriter = apply { ensure(1); buffer.put(value.toByte()) }
    fun u16(value: Int): PayloadWriter = apply { ensure(2); buffer.putShort(value.toShort()) }
    fun i32(value: Int): PayloadWriter = apply { ensure(4); buffer.putInt(value) }
    fun u32(value: Int): PayloadWriter = apply { ensure(4); buffer.putInt(value) }
    fun i64(value: Long): PayloadWriter = apply { ensure(8); buffer.putLong(value) }
    fun f32(value: Float): PayloadWriter = apply { ensure(4); buffer.putFloat(value) }
    fun raw(bytes: ByteArray): PayloadWriter = apply { ensure(bytes.size); buffer.put(bytes) }

    fun string(value: String): PayloadWriter {
        val bytes = value.toByteArray(Charsets.UTF_8)
        require(bytes.size <= 0xFFFF) { "string too long" }
        u16(bytes.size)
        return raw(bytes)
    }

    fun size(): Int = buffer.position()

    fun toByteArray(): ByteArray {
        val out = ByteArray(buffer.position())
        val duplicate = buffer.duplicate().order(ByteOrder.LITTLE_ENDIAN)
        duplicate.flip()
        duplicate.get(out)
        return out
    }
}

/** Little-endian payload reader over a slice of an existing buffer. */
class PayloadReader(private val data: ByteArray, offset: Int = 0, length: Int = data.size - offset) {
    private val buffer: ByteBuffer = ByteBuffer.wrap(data, offset, length).order(ByteOrder.LITTLE_ENDIAN)
    val remaining: Int get() = buffer.remaining()

    fun u8(): Int = buffer.get().toInt() and 0xFF
    fun boolean(): Boolean = u8() != 0
    fun u16(): Int = buffer.short.toInt() and 0xFFFF
    fun i32(): Int = buffer.int
    fun u32(): Int = buffer.int
    fun i64(): Long = buffer.long
    fun f32(): Float = buffer.float

    fun raw(count: Int): ByteArray {
        val out = ByteArray(count)
        buffer.get(out)
        return out
    }

    fun string(): String {
        val length = u16()
        if (length == 0) return ""
        return String(raw(length), Charsets.UTF_8)
    }
}

class ProtocolException(message: String) : Exception(message)

/** Frame framing: u16 magic | u8 type | u8 flags | u32 payloadLength. */
object Frames {
    class Frame(val type: MessageType, val flags: Int, val payload: ByteArray)

    fun encode(type: MessageType, flags: Int, payload: ByteArray): ByteArray {
        val out = ByteArray(Protocol.HEADER_SIZE + payload.size)
        val bb = ByteBuffer.wrap(out).order(ByteOrder.LITTLE_ENDIAN)
        bb.putShort(Protocol.MAGIC.toShort())
        bb.put(type.code.toByte())
        bb.put(flags.toByte())
        bb.putInt(payload.size)
        bb.put(payload)
        return out
    }

    fun encode(type: MessageType, payload: ByteArray): ByteArray = encode(type, FrameFlags.NONE, payload)

    /** Reads one frame; returns null on clean EOF. */
    fun read(input: InputStream): Frame? {
        val header = ByteArray(Protocol.HEADER_SIZE)
        val read = readFully(input, header)
        if (read == 0) return null
        if (read < Protocol.HEADER_SIZE) throw ProtocolException("truncated header ($read bytes)")

        val bb = ByteBuffer.wrap(header).order(ByteOrder.LITTLE_ENDIAN)
        val magic = bb.short.toInt() and 0xFFFF
        if (magic != Protocol.MAGIC) throw ProtocolException("bad magic 0x" + Integer.toHexString(magic))
        val typeCode = bb.get().toInt() and 0xFF
        val flags = bb.get().toInt() and 0xFF
        val length = bb.int
        if (length < 0 || length > Protocol.MAX_PAYLOAD) throw ProtocolException("payload too large: " + length)

        val type = MessageType.fromCode(typeCode) ?: throw ProtocolException("unknown type 0x" + Integer.toHexString(typeCode))
        val payload = ByteArray(length)
        if (length > 0) {
            val got = readFully(input, payload)
            if (got < length) throw ProtocolException("truncated payload ($got of $length)")
        }
        return Frame(type, flags, payload)
    }

    private fun readFully(input: InputStream, buffer: ByteArray): Int {
        var total = 0
        while (total < buffer.size) {
            val n = try {
                input.read(buffer, total, buffer.size - total)
            } catch (e: EOFException) {
                -1
            }
            if (n < 0) break
            total += n
        }
        return total
    }
}

// ---------------------------------------------------------------------------
// Messages
// ---------------------------------------------------------------------------

data class DeviceInfoMessage(
    val protocolVersion: Int,
    val width: Int,
    val height: Int,
    val densityDpi: Int,
    val codec: VideoCodec,
    val maxFps: Int,
    val bitrateBps: Int,
    val displayId: Int,
    val model: String,
    val androidRelease: String,
    val sdkInt: Int,
    val deviceName: String,
) {
    fun encode(): ByteArray = PayloadWriter(256)
        .u32(protocolVersion).i32(width).i32(height).i32(densityDpi)
        .u8(codec.value).i32(maxFps).u32(bitrateBps).i32(displayId)
        .string(model).string(androidRelease).i32(sdkInt).string(deviceName)
        .toByteArray()

    companion object {
        fun decode(payload: ByteArray): DeviceInfoMessage {
            val r = PayloadReader(payload)
            val protocolVersion = r.u32()
            val width = r.i32()
            val height = r.i32()
            val densityDpi = r.i32()
            val codecCode = r.u8()
            val codec = VideoCodec.entries.firstOrNull { it.value == codecCode } ?: VideoCodec.H264
            val maxFps = r.i32()
            val bitrate = r.u32()
            val displayId = r.i32()
            val model = r.string()
            val release = r.string()
            val sdkInt = r.i32()
            val deviceName = r.string()
            return DeviceInfoMessage(
                protocolVersion, width, height, densityDpi, codec, maxFps, bitrate, displayId,
                model, release, sdkInt, deviceName,
            )
        }
    }
}

object HandshakeMessage {
    fun decode(payload: ByteArray): Triple<Int, Boolean, Boolean> {
        val r = PayloadReader(payload)
        return Triple(r.u32(), r.boolean(), r.boolean())
    }
}

object HandshakeAckMessage {
    fun encode(version: Int, accepted: Boolean, message: String): ByteArray =
        PayloadWriter(64).u32(version).u8(if (accepted) 1 else 0).u8(0).string(message).toByteArray()
}

object ErrorMessage {
    fun encode(code: Int, message: String): ByteArray =
        PayloadWriter(64).i32(code).string(message).toByteArray()
}

object LogMessage {
    fun encode(text: String): ByteArray = PayloadWriter(64).string(text).toByteArray()
}

data class TouchInputMessage(
    val action: TouchAction,
    val pointerId: Int,
    val buttons: Int,
    val x: Int,
    val y: Int,
    val pressure: Int,
) {
    companion object {
        fun decode(payload: ByteArray): TouchInputMessage {
            val r = PayloadReader(payload)
            val actionCode = r.u8()
            val action = TouchAction.entries.firstOrNull { it.value == actionCode }
                ?: throw ProtocolException("bad touch action " + actionCode)
            val pointerId = r.u8()
            val buttons = r.u16()
            val x = r.i32()
            val y = r.i32()
            val pressure = r.u16()
            return TouchInputMessage(action, pointerId, buttons, x, y, pressure)
        }
    }
}

data class KeyInputMessage(
    val action: KeyAction,
    val keyCode: Int,
    val metaState: Int,
    val repeat: Int,
) {
    companion object {
        fun decode(payload: ByteArray): KeyInputMessage {
            val r = PayloadReader(payload)
            val actionCode = r.u8()
            val action = KeyAction.entries.firstOrNull { it.value == actionCode }
                ?: throw ProtocolException("bad key action " + actionCode)
            val repeat = r.u8()
            val meta = r.u16()
            val keyCode = r.i32()
            return KeyInputMessage(action, keyCode, meta, repeat)
        }
    }
}

object TextInputMessage {
    fun decode(payload: ByteArray): String = PayloadReader(payload).string()
}

data class ScrollInputMessage(val x: Int, val y: Int, val hScroll: Float, val vScroll: Float) {
    companion object {
        fun decode(payload: ByteArray): ScrollInputMessage {
            val r = PayloadReader(payload)
            return ScrollInputMessage(r.i32(), r.i32(), r.f32(), r.f32())
        }
    }
}

data class ControlMessage(val command: ControlCommand, val text: String?) {
    companion object {
        fun decode(payload: ByteArray): ControlMessage {
            val r = PayloadReader(payload)
            val command = ControlCommand.fromValue(r.u8()) ?: throw ProtocolException("bad control command")
            val hasText = r.boolean()
            val text = r.string()
            return ControlMessage(command, if (hasText) text else null)
        }
    }
}

object StatsMessage {
    fun encode(fps: Int, encodeTimeUs: Int, totalBytes: Long, dropped: Int): ByteArray =
        PayloadWriter(32).u16(fps).u16(0).i32(encodeTimeUs).i64(totalBytes).i32(dropped).toByteArray()
}

/** Writes frames to the socket; synchronized because encoder and control threads share it. */
class FrameWriter(private val output: OutputStream) {
    private val lock = Any()

    fun write(type: MessageType, flags: Int, payload: ByteArray) {
        val encoded = Frames.encode(type, flags, payload)
        synchronized(lock) {
            output.write(encoded)
            output.flush()
        }
    }

    fun write(type: MessageType, payload: ByteArray) = write(type, FrameFlags.NONE, payload)

    fun log(text: String) {
        try {
            write(MessageType.LOG, LogMessage.encode(text))
        } catch (_: Exception) {
            // A closed socket must not crash the encoder callback.
        }
    }
}
