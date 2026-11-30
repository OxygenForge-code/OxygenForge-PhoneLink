package org.oxygenforge.phonelink

/**
 * Command strings executed with shell UID through Shizuku.
 *
 * Kept free of Android imports so the exact strings can be verified on a desktop JVM with
 * `scripts/verify-shizuku-commands.sh`; a wrong flag or a missing quote would otherwise only
 * show up on a phone.
 */
object ShizukuCommand {

    const val SERVER_CLASS = "org.oxygenforge.phonelink.server.Server"
    const val SERVER_NICE_NAME = "oxygenforge-server"

    /** Wraps a value so `sh -c` sees it as one literal argument. */
    fun quote(value: String): String = "'" + value.replace("'", "'\\''") + "'"

    /**
     * Starts the ADB-trusted server as shell UID. [classpath] is normally the companion APK's own
     * path, which contains the server classes, so nothing has to be pushed to the device.
     */
    fun server(
        classpath: String,
        options: ServerOptions,
        niceName: String = SERVER_NICE_NAME,
        keepPid: Int = -1,
    ): String {
        val codec = if (options.codec == VideoCodec.H265) "h265" else "h264"
        val arguments = listOf(
            "--port=${options.port}",
            "--codec=$codec",
            "--bitrate=${options.bitrateBps}",
            "--max-size=${options.maxSize}",
            "--max-fps=${options.maxFps}",
            "--display=${options.displayId}",
        )
        // A previous run can leave a server holding the port, and then the new one dies with
        // EADDRINUSE before it can report anything useful. Kill the leftovers first. The match is
        // "oxygenforge" rather than the nice-name alone, because a server started by an older build
        // has the class name truncated to "org.oxygenforge" in `ps` — the same NAME as this app.
        // keepPid spares the companion app itself; `ps -A` shows NAME only, so the `sh -c` wrapper
        // running this never matches.
        val cleanup = "for p in \$(ps -A 2>/dev/null | grep -F oxygenforge | grep -v grep | awk '{print \$2}'); " +
            "do if [ \"\$p\" != \"${keepPid}\" ]; then kill -9 \$p 2>/dev/null; fi; done; sleep 0.3; "

        return cleanup +
            "CLASSPATH=${quote(classpath)} app_process /system/bin --nice-name=$niceName " +
            "$SERVER_CLASS ${arguments.joinToString(" ")}"
    }

    fun accessibilityComponent(packageName: String): String =
        "$packageName/$packageName.PhoneLinkAccessibilityService"

    /**
     * Adds or removes [component] in the colon separated list Android keeps in
     * `settings secure enabled_accessibility_services`, leaving other services untouched.
     * `settings get` reports the literal string "null" when the setting is unset.
     */
    fun mergeAccessibilityServices(current: String?, component: String, enable: Boolean): String {
        val kept = (current ?: "")
            .split(':')
            .map { it.trim() }
            .filter { it.isNotEmpty() && it != "null" && it != component }
        return if (enable) (kept + component).joinToString(":") else kept.joinToString(":")
    }

    fun enableAccessibility(component: String, current: String?): String {
        val merged = mergeAccessibilityServices(current, component, enable = true)
        return "settings put secure enabled_accessibility_services ${quote(merged)}"
    }

    fun disableAccessibility(component: String, current: String?): String {
        val merged = mergeAccessibilityServices(current, component, enable = false)
        return if (merged.isEmpty()) {
            "settings delete secure enabled_accessibility_services"
        } else {
            "settings put secure enabled_accessibility_services ${quote(merged)}"
        }
    }

    fun accessibilityEnabled(enabled: Boolean): String =
        "settings put secure accessibility_enabled ${if (enabled) 1 else 0}"

    fun readAccessibilityServices(): String =
        "settings get secure enabled_accessibility_services"
}
