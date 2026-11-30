import org.oxygenforge.phonelink.ServerOptions
import org.oxygenforge.phonelink.ShizukuCommand
import org.oxygenforge.phonelink.VideoCodec

/**
 * Verifies the exact command strings Shizuku will run. These are the parts that cannot be
 * checked on a phone without a phone, and a wrong flag fails silently at runtime.
 */
private var failures = 0

private fun check(name: String, condition: Boolean, detail: () -> String = { "" }) {
    if (condition) {
        println("  ok   $name")
    } else {
        failures++
        println("  FAIL $name ${detail()}")
    }
}

fun main() {
    val apk = "/data/app/~~AbCd==/org.oxygenforge.phonelink.app-XyZ==/base.apk"

    println("server command")
    val command = ShizukuCommand.server(apk, ServerOptions())
    check("quotes the classpath", command.contains("CLASSPATH='$apk'")) { command }
    check("uses app_process with a nice name",
        command.contains("app_process /system/bin --nice-name=oxygenforge-server")) { command }
    check("names the server class", command.contains(ShizukuCommand.SERVER_CLASS)) { command }

    // The leftover sweep runs before the server starts. A wrong Kotlin escape here ("$$pid" emits a
    // literal $) would make the comparison never match and kill the app itself.
    check("sweeps leftover servers first", command.startsWith("for p in \$(ps -A")) { command }
    check("spares the app by default", command.contains("[ \"\$p\" != \"-1\" ]")) { command }
    check("spares the caller's pid",
        ShizukuCommand.server(apk, ServerOptions(), keepPid = 4242).contains("[ \"\$p\" != \"4242\" ]")) {
        ShizukuCommand.server(apk, ServerOptions(), keepPid = 4242)
    }
    for (flag in listOf("--port=27183", "--codec=h264", "--bitrate=8000000",
                        "--max-size=1600", "--max-fps=60", "--display=0")) {
        check("passes $flag", command.contains(flag)) { command }
    }

    println("codec and overrides")
    val h265 = ShizukuCommand.server(apk, ServerOptions(port = 27190, codec = VideoCodec.H265, maxFps = 30))
    check("h265 maps to --codec=h265", h265.contains("--codec=h265")) { h265 }
    check("port override", h265.contains("--port=27190")) { h265 }
    check("fps override", h265.contains("--max-fps=30")) { h265 }

    println("quoting")
    check("plain value", ShizukuCommand.quote("abc") == "'abc'")
    check("embedded quote", ShizukuCommand.quote("a'b") == "'a'\\''b'") { ShizukuCommand.quote("a'b") }

    println("accessibility list")
    val component = ShizukuCommand.accessibilityComponent("org.oxygenforge.phonelink.app")
    check("component string",
        component == "org.oxygenforge.phonelink.app/org.oxygenforge.phonelink.app.PhoneLinkAccessibilityService") { component }

    val other = "com.example/.OtherService"
    check("adds to an empty list",
        ShizukuCommand.mergeAccessibilityServices(null, component, true) == component)
    check("keeps other services",
        ShizukuCommand.mergeAccessibilityServices(other, component, true) == "$other:$component")
    check("does not duplicate",
        ShizukuCommand.mergeAccessibilityServices("$other:$component", component, true) == "$other:$component")
    check("ignores the null marker",
        ShizukuCommand.mergeAccessibilityServices("null", component, true) == component)
    check("removes only ours",
        ShizukuCommand.mergeAccessibilityServices("$other:$component", component, false) == other)
    check("removing the last one empties the list",
        ShizukuCommand.mergeAccessibilityServices(component, component, false).isEmpty())

    println("settings commands")
    check("enable writes the merged list",
        ShizukuCommand.enableAccessibility(component, other) ==
            "settings put secure enabled_accessibility_services '$other:$component'")
    check("disable with others left",
        ShizukuCommand.disableAccessibility(component, "$other:$component") ==
            "settings put secure enabled_accessibility_services '$other'")
    check("disable deletes when empty",
        ShizukuCommand.disableAccessibility(component, component) ==
            "settings delete secure enabled_accessibility_services")
    check("accessibility_enabled flag", ShizukuCommand.accessibilityEnabled(true) ==
        "settings put secure accessibility_enabled 1")
    check("read command", ShizukuCommand.readAccessibilityServices() ==
        "settings get secure enabled_accessibility_services")

    println()
    if (failures > 0) {
        println("FAILED: $failures check(s)")
        kotlin.system.exitProcess(1)
    }
    println("Shizuku command check: all checks passed")
}
