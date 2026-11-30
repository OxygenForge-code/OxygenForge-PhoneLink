package org.oxygenforge.phonelink.server

import android.content.Context
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.projection.MediaProjection
import android.os.IBinder
import android.os.Process
import android.view.Surface
import org.oxygenforge.phonelink.DisplayGeometry
import org.oxygenforge.phonelink.ProjectionSource

/**
 * Screen capture using the privileges ADB already grants to the shell user.
 *
 * The MediaProjection consent dialog is normally shown by a foreground Activity. A process
 * started through `adb shell app_process` runs as the shell UID, which the platform already
 * allows to create a screen projection directly through the media_projection system service.
 * This is the same trust boundary as `adb shell screencap`, it is not root, and it does not
 * weaken any protection for other apps. Users who prefer an explicit consent dialog per
 * session can use the installed companion app instead (src/PhoneLink.Android).
 */
class ShellProjectionSource(
    private val context: Context,
    private val geometry: DisplayGeometry,
    override val width: Int,
    override val height: Int,
    private val log: (String) -> Unit,
) : ProjectionSource {

    override val densityDpi: Int = if (geometry.width > 0) {
        (geometry.densityDpi.toLong() * width / geometry.width).toInt().coerceAtLeast(120)
    } else {
        geometry.densityDpi
    }

    override val label: String = "ADB shell MediaProjection (no consent dialog, shell UID)"

    private var projection: MediaProjection? = null
    private var virtualDisplay: VirtualDisplay? = null

    private val projectionCallback = object : MediaProjection.Callback() {
        override fun onStop() {
            log("media projection stopped by the system")
        }
    }

    private val displayCallback = object : VirtualDisplay.Callback() {
        override fun onPaused() = log("virtual display paused")
        override fun onResumed() = log("virtual display resumed")
        override fun onStopped() = log("virtual display stopped")
    }

    override fun attachSurface(surface: Surface) {
        val mediaProjection = createProjection()
        projection = mediaProjection
        try {
            mediaProjection.registerCallback(projectionCallback, null)
        } catch (e: Throwable) {
            log("registerCallback failed: " + e.message)
        }

        val flags = DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR
        virtualDisplay = mediaProjection.createVirtualDisplay(
            "OxygenForge PhoneLink",
            width,
            height,
            densityDpi,
            flags,
            surface,
            displayCallback,
            null,
        )
        log("Virtual display created: " + width + "x" + height + " @" + densityDpi + "dpi (mirroring default display)")
    }

    override fun requestKeyFrame() {
        // Key frames are requested through the encoder, not the projection.
    }

    override fun release() {
        try { virtualDisplay?.release() } catch (_: Throwable) {}
        virtualDisplay = null
        try { projection?.unregisterCallback(projectionCallback) } catch (_: Throwable) {}
        try { projection?.stop() } catch (_: Throwable) {}
        projection = null
    }

    private fun createProjection(): MediaProjection {
        val binder = mediaProjectionServiceBinder()
        val manager = mediaProjectionManagerProxy(binder)
        val created = createProjectionObject(manager)

        val mediaProjectionClass = Class.forName("android.media.projection.MediaProjection")
        for (constructor in mediaProjectionClass.declaredConstructors) {
            val types = constructor.parameterTypes
            try {
                constructor.isAccessible = true
                val instance = when {
                    types.size == 2 && types[0] == Context::class.java -> constructor.newInstance(context, created)
                    types.size == 1 && types[0] == IBinder::class.java -> constructor.newInstance(created)
                    types.size == 1 -> constructor.newInstance(created)
                    else -> null
                }
                if (instance is MediaProjection) {
                    log("MediaProjection constructed via " + types.joinToString(",") { it.simpleName })
                    return instance
                }
            } catch (e: Throwable) {
                log("constructor " + types.joinToString(",") { it.simpleName } + " failed: " + e.message)
            }
        }
        throw IllegalStateException(
            "Cannot construct MediaProjection on this Android version. " +
                "Use the installed companion app instead (consent dialog mode).",
        )
    }

    private fun mediaProjectionServiceBinder(): IBinder {
        val serviceManager = Class.forName("android.os.ServiceManager")
        val getService = serviceManager.getMethod("getService", String::class.java)
        val binder = getService.invoke(null, "media_projection") as? IBinder
            ?: throw IllegalStateException("media_projection system service is not available")
        return binder
    }

    private fun mediaProjectionManagerProxy(binder: IBinder): Any {
        val stubClass = Class.forName("android.media.projection.IMediaProjectionManager\$Stub")
        val asInterface = stubClass.getMethod("asInterface", IBinder::class.java)
        return asInterface.invoke(null, binder)
            ?: throw IllegalStateException("IMediaProjectionManager.asInterface returned null")
    }

    private fun createProjectionObject(manager: Any): Any {
        val uid = Process.myUid()
        val packageName = "com.android.shell"
        val typeScreenCapture = 0

        // Signature differs across releases: 3 args on 10..13, 4 args (permanentGrant) on 14+.
        val candidates = manager.javaClass.methods
            .filter { it.name == "createProjection" }
            .sortedBy { it.parameterTypes.size }

        var lastError: Throwable? = null
        for (method in candidates) {
            val types = method.parameterTypes
            try {
                method.isAccessible = true
                val args = when (types.size) {
                    3 -> arrayOf<Any?>(uid, packageName, typeScreenCapture)
                    4 -> arrayOf<Any?>(uid, packageName, typeScreenCapture, false)
                    else -> continue
                }
                val result = method.invoke(manager, *args)
                if (result != null) {
                    log("createProjection(" + types.joinToString(",") { it.simpleName } + ") succeeded")
                    return result
                }
            } catch (e: Throwable) {
                lastError = e
                log("createProjection variant failed: " + (e.cause?.message ?: e.message))
            }
        }
        throw IllegalStateException(
            "Screen projection was refused by the system" +
                (lastError?.message?.let { ": $it" } ?: "") +
                ". Confirm USB debugging is enabled and the device is unlocked.",
            lastError,
        )
    }
}
