package org.oxygenforge.phonelink.app

import android.content.Context
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.projection.MediaProjection
import android.os.Handler
import android.os.Looper
import android.view.Surface
import org.oxygenforge.phonelink.DisplayGeometry
import org.oxygenforge.phonelink.ProjectionSource

/**
 * Screen capture for the installed companion app. The user grants MediaProjection through the
 * system consent dialog every session; nothing here relies on ADB privileges.
 */
class AppProjectionSource(
    private val mediaProjection: MediaProjection,
    private val geometry: DisplayGeometry,
    override val width: Int,
    override val height: Int,
    private val log: (String) -> Unit,
) : ProjectionSource {

    override val densityDpi: Int =
        if (geometry.width > 0) (geometry.densityDpi.toLong() * width / geometry.width).toInt().coerceAtLeast(120)
        else geometry.densityDpi

    override val label: String = "Companion app (user-approved MediaProjection)"

    private var virtualDisplay: VirtualDisplay? = null

    // A null handler means "the calling thread's Looper". The capture service runs the server on a
    // plain Thread that never prepared one, so registerCallback used to throw
    // "Can't create handler inside thread ... that has not called Looper.prepare()".
    private val callbackHandler = Handler(Looper.getMainLooper())

    private val projectionCallback = object : MediaProjection.Callback() {
        override fun onStop() = log("media projection stopped by the system")
    }

    private val displayCallback = object : VirtualDisplay.Callback() {
        override fun onPaused() = log("virtual display paused")
        override fun onResumed() = log("virtual display resumed")
        override fun onStopped() = log("virtual display stopped")
    }

    override fun attachSurface(surface: Surface) {
        mediaProjection.registerCallback(projectionCallback, callbackHandler)
        virtualDisplay = mediaProjection.createVirtualDisplay(
            "OxygenForge PhoneLink",
            width,
            height,
            densityDpi,
            DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
            surface,
            displayCallback,
            callbackHandler,
        )
        log("virtual display ${width}x$height @${densityDpi}dpi created")
    }

    override fun requestKeyFrame() = Unit

    override fun release() {
        try { virtualDisplay?.release() } catch (_: Throwable) {}
        virtualDisplay = null
        try { mediaProjection.unregisterCallback(projectionCallback) } catch (_: Throwable) {}
        try { mediaProjection.stop() } catch (_: Throwable) {}
    }
}

/** Utility shared by the activity and the capture service. */
object DisplayProbe {
    fun geometry(context: Context): DisplayGeometry {
        val manager = context.getSystemService(Context.DISPLAY_SERVICE) as DisplayManager
        val display = manager.getDisplay(android.view.Display.DEFAULT_DISPLAY)
        val metrics = android.util.DisplayMetrics()
        @Suppress("DEPRECATION")
        display.getRealMetrics(metrics)
        return DisplayGeometry(metrics.widthPixels, metrics.heightPixels, metrics.densityDpi, 0)
    }
}
