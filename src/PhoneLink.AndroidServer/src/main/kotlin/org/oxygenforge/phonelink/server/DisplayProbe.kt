package org.oxygenforge.phonelink.server

import org.oxygenforge.phonelink.DisplayGeometry

/**
 * Reads display geometry through the hidden `DisplayManagerGlobal`, which needs no Context.
 *
 * A bare `app_process` has no ActivityThread and therefore no system Context, so the public
 * `DisplayManager` (which is obtained from a Context) is not available to the server.
 */
internal object DisplayProbe {

    fun read(displayId: Int): DisplayGeometry {
        val globalClass = Class.forName("android.hardware.display.DisplayManagerGlobal")
        val global = globalClass.getDeclaredMethod("getInstance").invoke(null)
        val info = globalClass.getMethod("getDisplayInfo", Int::class.javaPrimitiveType)
            .invoke(global, displayId)
            ?: throw IllegalStateException(
                "Display $displayId not found. Use --display=0 for the main screen.",
            )

        fun intField(name: String): Int = info.javaClass.getDeclaredField(name).apply { isAccessible = true }
            .getInt(info)

        // logicalWidth/logicalHeight already account for rotation.
        return DisplayGeometry(
            width = intField("logicalWidth"),
            height = intField("logicalHeight"),
            densityDpi = intField("logicalDensityDpi"),
            rotationDegrees = intField("rotation") * 90,
            layerStack = intField("layerStack"),
        )
    }
}
