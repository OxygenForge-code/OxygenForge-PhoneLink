package org.oxygenforge.phonelink.app

import android.content.Context
import android.content.pm.PackageManager
import org.oxygenforge.phonelink.ServerOptions
import org.oxygenforge.phonelink.ShizukuCommand
import rikka.shizuku.Shizuku
import rikka.shizuku.ShizukuRemoteProcess
import java.util.concurrent.TimeUnit

enum class ShizukuState {
    /** The Shizuku app is not installed. */
    Missing,

    /** Installed, but its service is not running (the user has to start Shizuku). */
    Stopped,

    /** Running, but this app has not been granted access yet. */
    Denied,

    Ready,
}

data class ShellResult(val exitCode: Int, val output: String) {
    val ok: Boolean get() = exitCode == 0
}

/**
 * Everything that needs shell UID, driven through Shizuku.
 *
 * Shizuku keeps a process running as the shell user and lends it to apps the user approves, so
 * `settings put secure …` and `app_process` work without a PC attached. The same operations are
 * performed from the desktop over `adb shell` when a PC is connected; both paths are equivalent,
 * this one just does not need the cable.
 */
object ShizukuBridge {

    const val SHIZUKU_PACKAGE = "moe.shizuku.privileged.api"
    private const val COMMAND_TIMEOUT_SECONDS = 25L

    @Volatile
    private var serverProcess: ShizukuRemoteProcess? = null

    /**
     * The live binder decides, not the package lookup: with Sui (a Magisk module) there is no
     * Shizuku package at all, and the package can be hidden from us. The lookup only distinguishes
     * "installed but stopped" from "not installed" when the binder is dead.
     */
    fun state(context: Context): ShizukuState {
        if (binderAlive()) return if (permissionGranted()) ShizukuState.Ready else ShizukuState.Denied
        return if (isInstalled(context)) ShizukuState.Stopped else ShizukuState.Missing
    }

    fun binderAlive(): Boolean = try {
        Shizuku.pingBinder()
    } catch (_: Throwable) {
        false
    }

    private fun permissionGranted(): Boolean = try {
        Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED
    } catch (_: Throwable) {
        false
    }

    /** One line per fact, including the exception text, so a failure explains itself. */
    fun diagnostics(context: Context): List<String> {
        val lines = mutableListOf<String>()
        val alive = try {
            Shizuku.pingBinder()
        } catch (t: Throwable) {
            lines += "pingBinder: threw " + (t.message ?: t.javaClass.simpleName)
            false
        }
        if (alive) lines += "pingBinder: alive"

        lines += "Shizuku package: " + if (isInstalled(context)) "found" else "not visible to us"
        if (alive) {
            lines += "self permission: " + when (runCatching { Shizuku.checkSelfPermission() }.getOrNull()) {
                PackageManager.PERMISSION_GRANTED -> "granted"
                PackageManager.PERMISSION_DENIED -> "denied"
                null -> "could not read"
                else -> "unknown"
            }
            lines += "Shizuku version: " + runCatching { Shizuku.getVersion() }.getOrDefault(-1)
            lines += "uid: " + runCatching { Shizuku.getUid() }.getOrDefault(-1)
        }
        lines += "state: " + state(context).name
        return lines
    }

    fun isInstalled(context: Context): Boolean = try {
        context.packageManager.getPackageInfo(SHIZUKU_PACKAGE, 0)
        true
    } catch (_: PackageManager.NameNotFoundException) {
        false
    }

    /** Shows the Shizuku consent dialog; the answer arrives in [Shizuku.OnRequestPermissionResultListener]. */
    fun requestPermission(requestCode: Int) {
        Shizuku.requestPermission(requestCode)
    }

    /** Runs a command and waits for it, collecting stdout and stderr. */
    fun exec(command: String): ShellResult {
        val process = Shizuku.newProcess(arrayOf("sh", "-c", command), null, null)
        return try {
            val stdout = process.inputStream.bufferedReader().use { it.readText() }
            val stderr = process.errorStream.bufferedReader().use { it.readText() }
            val finished = process.waitForTimeout(COMMAND_TIMEOUT_SECONDS, TimeUnit.SECONDS)
            if (!finished) process.destroy()
            val exit = if (finished) process.exitValue() else -1
            ShellResult(exit, (stdout + stderr).trim())
        } finally {
            try {
                process.destroy()
            } catch (_: Throwable) {
            }
        }
    }

    fun isServerRunning(): Boolean {
        val process = serverProcess ?: return false
        val alive = try {
            process.alive()
        } catch (_: Throwable) {
            false
        }
        if (!alive) serverProcess = null
        return alive
    }

    /**
     * Starts the server detached and streams its output to [onLine]. Returns false when a server
     * is already running, so a second press cannot leak a second encoder.
     */
    fun startServer(classpath: String, options: ServerOptions, onLine: (String) -> Unit): Boolean {
        if (isServerRunning()) return false

        val command = ShizukuCommand.server(classpath, options, keepPid = android.os.Process.myPid())
        onLine("Starting as shell UID: $command")
        val process = Shizuku.newProcess(arrayOf("sh", "-c", command), null, null)
        serverProcess = process

        Thread({
            try {
                process.inputStream.bufferedReader().forEachLine { onLine(it) }
            } catch (_: Throwable) {
            }
            onLine("Server process ended")
            serverProcess = null
        }, "shizuku-server-log").apply { isDaemon = true }.start()
        return true
    }

    fun stopServer(): Boolean {
        val process = serverProcess ?: return false
        serverProcess = null
        return try {
            process.destroy()
            true
        } catch (_: Throwable) {
            false
        }
    }

    /** Enables this app's accessibility service without touching any other installed service. */
    fun enableAccessibility(packageName: String): ShellResult {
        val component = ShizukuCommand.accessibilityComponent(packageName)
        val current = exec(ShizukuCommand.readAccessibilityServices())
        if (!current.ok) return current
        val list = current.output.trim().takeIf { it != "null" }
        val enable = exec(ShizukuCommand.enableAccessibility(component, list))
        if (!enable.ok) return enable
        return exec(ShizukuCommand.accessibilityEnabled(true))
    }

    fun disableAccessibility(packageName: String): ShellResult {
        val component = ShizukuCommand.accessibilityComponent(packageName)
        val current = exec(ShizukuCommand.readAccessibilityServices())
        if (!current.ok) return current
        val list = current.output.trim().takeIf { it != "null" }
        return exec(ShizukuCommand.disableAccessibility(component, list))
    }
}
