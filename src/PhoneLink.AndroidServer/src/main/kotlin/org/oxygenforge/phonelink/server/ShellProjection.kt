package org.oxygenforge.phonelink.server

import android.graphics.Rect
import android.os.IBinder
import android.view.Surface
import org.oxygenforge.phonelink.DisplayGeometry
import org.oxygenforge.phonelink.ProjectionSource

/**
 * Screen capture with the privileges ADB already grants to the shell user.
 *
 * The display is mirrored by attaching the physical display's layer stack to a Surface through
 * `SurfaceControl`, the mechanism scrcpy uses and the one `adb shell screenrecord` relies on.
 * No consent dialog, no MediaProjection, no Context.
 *
 * MediaProjection cannot work here: `IMediaProjectionManager.createProjection` requires the
 * signature permission `MANAGE_MEDIA_PROJECTION`, which the shell UID does not hold, so the system
 * refuses the projection no matter what the user allows. Apps holding that permission (the
 * installed companion app, via the consent dialog) take the other path.
 */
class ShellProjectionSource(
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

    override val label: String = "ADB shell display mirroring (SurfaceControl, no consent dialog)"

    private var displayToken: IBinder? = null

    override fun attachSurface(surface: Surface) {
        release()

        val token = SurfaceControlApi.createDisplay("OxygenForge PhoneLink", false)
        displayToken = token

        // Source rect is the physical display, destination rect the encoded size, so the
        // SurfaceFlinger scaler downsizes instead of the encoder.
        val source = Rect(0, 0, geometry.width, geometry.height)
        val destination = Rect(0, 0, width, height)

        SurfaceControlApi.openTransaction()
        try {
            SurfaceControlApi.setDisplaySurface(token, surface)
            SurfaceControlApi.setDisplayProjection(token, 0, source, destination)
            SurfaceControlApi.setDisplayLayerStack(token, geometry.layerStack)
        } finally {
            SurfaceControlApi.closeTransaction()
        }

        log(
            "Mirroring display " + geometry.width + "x" + geometry.height +
                " (layerStack " + geometry.layerStack + ") into " + width + "x" + height +
                " @" + densityDpi + "dpi",
        )
    }

    override fun requestKeyFrame() {
        // Key frames are requested through the encoder, not the display.
    }

    override fun release() {
        val token = displayToken ?: return
        displayToken = null
        try {
            SurfaceControlApi.destroyDisplay(token)
        } catch (e: Throwable) {
            log("destroyDisplay failed: " + (e.message ?: e.javaClass.simpleName))
        }
    }
}
