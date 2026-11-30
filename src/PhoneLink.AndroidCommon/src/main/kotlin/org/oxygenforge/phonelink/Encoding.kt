package org.oxygenforge.phonelink

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.view.Surface
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

data class EncoderConfig(
    val codec: VideoCodec,
    val width: Int,
    val height: Int,
    val bitrateBps: Int,
    val maxFps: Int,
    val iFrameIntervalSeconds: Int = 1,
)

/** Where the screen image comes from. Implemented once per projection flavour. */
interface ProjectionSource {
    val width: Int
    val height: Int
    val densityDpi: Int
    val label: String

    /** Binds the encoder input surface to the virtual display. */
    fun attachSurface(surface: Surface)

    fun requestKeyFrame()

    fun release()
}

/**
 * Surface-input H.264/H.265 encoder. The phone's hardware encoder reads frames directly from
 * the virtual display surface, so no pixel ever passes through the app's heap.
 */
class ScreenEncoder(
    private val source: ProjectionSource,
    private val config: EncoderConfig,
    private val writer: FrameWriter,
    private val log: (String) -> Unit,
) {
    private var codec: MediaCodec? = null
    private var inputSurface: Surface? = null
    private var handlerThread: HandlerThread? = null

    private val running = AtomicBoolean(false)
    private val totalBytes = AtomicLong(0)
    private val frameCount = AtomicLong(0)
    private val lastPresentUs = AtomicLong(0)
    private val instantFps = AtomicLong(0)
    private val dropped = AtomicLong(0)

    val encoderName: String get() = codecName

    private var codecName: String = "unknown"

    fun start() {
        val mime = if (config.codec == VideoCodec.H265) MediaFormat.MIMETYPE_VIDEO_HEVC else MediaFormat.MIMETYPE_VIDEO_AVC
        codecName = selectEncoder(mime)

        val format = MediaFormat.createVideoFormat(mime, config.width, config.height).apply {
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            setInteger(MediaFormat.KEY_BIT_RATE, config.bitrateBps)
            setInteger(MediaFormat.KEY_FRAME_RATE, config.maxFps)
            setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, config.iFrameIntervalSeconds)
            trySetInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR)
            trySetInteger(MediaFormat.KEY_PRIORITY, 0)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                trySetInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
            }
        }

        val encoder = MediaCodec.createByCodecName(codecName)
        encoder.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        val surface = encoder.createInputSurface()
        inputSurface = surface
        codec = encoder

        val thread = HandlerThread("phonelink-encoder").also { it.start() }
        handlerThread = thread

        encoder.setCallback(object : MediaCodec.Callback() {
            override fun onInputBufferAvailable(mc: MediaCodec, index: Int) {
                // Surface input: the producer fills buffers, nothing to queue here.
            }

            override fun onOutputBufferAvailable(mc: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
                try {
                    if (info.size > 0) publish(mc, index, info)
                } catch (e: Exception) {
                    dropped.incrementAndGet()
                    log("encoder publish error: " + e.message)
                } finally {
                    try {
                        mc.releaseOutputBuffer(index, false)
                    } catch (_: Exception) {
                    }
                }
            }

            override fun onError(mc: MediaCodec, e: MediaCodec.CodecException) {
                log("encoder error: " + e.diagnosticInfo)
            }

            override fun onOutputFormatChanged(mc: MediaCodec, format: MediaFormat) {
                log("encoder output format: " + format)
            }
        }, Handler(thread.looper))

        encoder.start()
        running.set(true)

        source.attachSurface(surface)
        log("Video encoder: $codecName (${if (config.codec == VideoCodec.H265) "H.265" else "H.264"}), " +
            "${config.width}x${config.height} @ ${config.maxFps}fps, ${config.bitrateBps / 1_000_000} Mbps")
    }

    private fun publish(mc: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
        val buffer = mc.getOutputBuffer(index) ?: return
        buffer.position(info.offset)
        buffer.limit(info.offset + info.size)
        val data = ByteArray(info.size)
        buffer.get(data)

        val isConfig = info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0
        val isKey = info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
        val flags = when {
            isConfig -> FrameFlags.CODEC_CONFIG
            isKey -> FrameFlags.KEY_FRAME
            else -> FrameFlags.NONE
        }

        val payload = PayloadWriter(data.size + 16)
            .i64(info.presentationTimeUs)
            .u32(flags)
            .u32(data.size)
            .raw(data)
            .toByteArray()

        writer.write(MessageType.VIDEO_PACKET, flags, payload)

        totalBytes.addAndGet(info.size.toLong())
        if (!isConfig) {
            frameCount.incrementAndGet()
            val previous = lastPresentUs.getAndSet(info.presentationTimeUs)
            if (previous > 0 && info.presentationTimeUs > previous) {
                val deltaUs = info.presentationTimeUs - previous
                if (deltaUs > 0) instantFps.set(1_000_000L / deltaUs)
            }
        }
    }

    fun requestKeyFrame() {
        val mc = codec ?: return
        try {
            mc.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) })
        } catch (e: Exception) {
            log("requestKeyFrame failed: " + e.message)
        }
    }

    fun stop() {
        if (!running.compareAndSet(true, false)) return
        try { codec?.stop() } catch (_: Exception) {}
        try { codec?.release() } catch (_: Exception) {}
        codec = null
        try { inputSurface?.release() } catch (_: Exception) {}
        inputSurface = null
        handlerThread?.quitSafely()
        handlerThread = null
    }

    fun currentStats(): Triple<Int, Long, Long> =
        Triple(instantFps.get().toInt().coerceIn(0, 240), totalBytes.get(), dropped.get())

    private fun selectEncoder(mime: String): String {
        val list = MediaCodecList(MediaCodecList.REGULAR_CODECS)
        var fallback: String? = null
        for (info in list.codecInfos) {
            if (!info.isEncoder) continue
            if (!info.supportedTypes.any { it.equals(mime, ignoreCase = true) }) continue
            val hardware = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) info.isHardwareAccelerated else true
            if (hardware) return info.name
            if (fallback == null) fallback = info.name
        }
        return fallback ?: throw IllegalStateException("No $mime encoder on this device")
    }

    private fun MediaFormat.trySetInteger(key: String, value: Int) {
        try {
            setInteger(key, value)
        } catch (_: Exception) {
            // Not every device supports every tuning key; the encoder still works without it.
        }
    }
}
