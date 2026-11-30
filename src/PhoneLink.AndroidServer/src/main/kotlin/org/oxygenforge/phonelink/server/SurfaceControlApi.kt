package org.oxygenforge.phonelink.server

import android.graphics.Rect
import android.os.IBinder
import android.view.Surface

/**
 * The hidden `android.view.SurfaceControl` calls used to mirror a physical display into a Surface.
 *
 * A virtual display created this way mirrors the display's layer stack directly, which is how
 * scrcpy captures without MediaProjection. It matters here: `IMediaProjectionManager.createProjection`
 * requires the signature permission `MANAGE_MEDIA_PROJECTION`, which the shell UID does not hold, so
 * the projection route is refused no matter what the user allows. These calls need only the access
 * the shell user already has (`adb shell screenrecord` uses the same layer).
 */
internal object SurfaceControlApi {

    private val surfaceControl: Class<*> = Class.forName("android.view.SurfaceControl")

    fun createDisplay(name: String, secure: Boolean): IBinder =
        surfaceControl.getMethod("createDisplay", String::class.java, Boolean::class.javaPrimitiveType)
            .invoke(null, name, secure) as IBinder

    fun destroyDisplay(token: IBinder) {
        surfaceControl.getMethod("destroyDisplay", IBinder::class.java).invoke(null, token)
    }

    fun openTransaction() {
        surfaceControl.getMethod("openTransaction").invoke(null)
    }

    fun closeTransaction() {
        surfaceControl.getMethod("closeTransaction").invoke(null)
    }

    fun setDisplaySurface(token: IBinder, surface: Surface) {
        surfaceControl.getMethod("setDisplaySurface", IBinder::class.java, Surface::class.java)
            .invoke(null, token, surface)
    }

    fun setDisplayProjection(token: IBinder, orientation: Int, layerStackRect: Rect, displayRect: Rect) {
        surfaceControl
            .getMethod("setDisplayProjection", IBinder::class.java, Int::class.javaPrimitiveType, Rect::class.java, Rect::class.java)
            .invoke(null, token, orientation, layerStackRect, displayRect)
    }

    fun setDisplayLayerStack(token: IBinder, layerStack: Int) {
        surfaceControl
            .getMethod("setDisplayLayerStack", IBinder::class.java, Int::class.javaPrimitiveType)
            .invoke(null, token, layerStack)
    }
}
