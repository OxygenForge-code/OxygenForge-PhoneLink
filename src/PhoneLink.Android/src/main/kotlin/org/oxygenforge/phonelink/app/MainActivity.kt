package org.oxygenforge.phonelink.app

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.Gravity
import android.view.ViewGroup
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import org.oxygenforge.phonelink.ServerOptions
import rikka.shizuku.Shizuku

/**
 * Launcher screen for the consented companion app. It explains what is needed, requests the
 * MediaProjection consent dialog and starts the capture service.
 */
class MainActivity : Activity() {

    private lateinit var status: TextView
    private lateinit var shizukuStatus: TextView
    private lateinit var shizukuLog: TextView

    private val permissionListener = Shizuku.OnRequestPermissionResultListener { requestCode, grantResult ->
        if (requestCode == REQUEST_SHIZUKU) {
            appendShizukuLog(
                if (grantResult == PackageManager.PERMISSION_GRANTED) "Shizuku access granted."
                else "Shizuku access denied."
            )
            refreshStatus()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(48, 72, 48, 48)
            setBackgroundColor(Color.parseColor("#0B1220"))
        }

        root.addView(TextView(this).apply {
            text = "OxygenForge PhoneLink"
            textSize = 24f
            setTextColor(Color.parseColor("#E6EDF7"))
        })
        root.addView(TextView(this).apply {
            text = "Screen and control for this phone, from your PC.\n\n" +
                "1. Start the capture service (Android asks for screen sharing permission).\n" +
                "2. Enable the PhoneLink accessibility service so the PC can tap and type.\n" +
                "3. On the PC run:  adb forward tcp:27183 tcp:27183"
            textSize = 14f
            setTextColor(Color.parseColor("#8FA3BF"))
            setPadding(0, 24, 0, 32)
        })

        root.addView(button("Start capture", "#22D3EE") { requestCapture() })
        root.addView(button("Stop capture", "#22314D") {
            startService(Intent(this, CaptureService::class.java).setAction(CaptureService.ACTION_STOP))
        })
        root.addView(button("Accessibility settings", "#22314D") {
            startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
        })

        root.addView(section("Shizuku (optional)").apply { setPadding(0, 32, 0, 0) })
        root.addView(TextView(this).apply {
            text = "Android blocks the Accessibility toggle for apps installed outside a store. " +
                "With Shizuku running you can grant it here, and start the phone-side server as " +
                "the shell user without using the PC."
            textSize = 13f
            setTextColor(Color.parseColor("#8FA3BF"))
            setPadding(0, 8, 0, 8)
        })

        shizukuStatus = TextView(this).apply {
            textSize = 13f
            setTextColor(Color.parseColor("#8FA3BF"))
            setPadding(0, 8, 0, 8)
        }
        root.addView(shizukuStatus)

        root.addView(button("Grant Shizuku access", "#22D3EE") { requestShizuku() })
        root.addView(button("Start server as shell", "#22314D") { startShellServer() })
        root.addView(button("Stop shell server", "#22314D") { stopShellServer() })
        root.addView(button("Enable accessibility via Shizuku", "#22314D") { enableAccessibility() })
        root.addView(button("Shizuku diagnostics", "#22314D") { showDiagnostics() })

        shizukuLog = TextView(this).apply {
            textSize = 12f
            setTextColor(Color.parseColor("#5EEAD4"))
            setPadding(0, 16, 0, 0)
        }
        root.addView(shizukuLog)

        status = TextView(this).apply {
            textSize = 13f
            setTextColor(Color.parseColor("#8FA3BF"))
            setPadding(0, 32, 0, 0)
        }
        root.addView(status)

        setContentView(ScrollView(this).apply { addView(root) })
        requestNotificationPermissionIfNeeded()
    }

    override fun onResume() {
        super.onResume()
        try {
            Shizuku.addRequestPermissionResultListener(permissionListener)
        } catch (_: Throwable) {
            // Shizuku is not installed; there is nothing to listen to.
        }
        refreshStatus()
    }

    override fun onPause() {
        try {
            Shizuku.removeRequestPermissionResultListener(permissionListener)
        } catch (_: Throwable) {
        }
        super.onPause()
    }

    private fun refreshStatus() {
        val accessibility = when {
            PhoneLinkAccessibilityService.isConnected() ->
                "Accessibility: enabled and connected (touch and text injection available)"
            PhoneLinkAccessibilityService.isEnabled(this) ->
                "Accessibility: enabled in settings, not bound yet - reopen this screen or restart the app"
            else -> "Accessibility: not enabled (stream is view-only until you enable it)"
        }
        val api = "Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})"
        status.text = "$api\n$accessibility"
        shizukuStatus.text = "Shizuku: " + describe(ShizukuBridge.state(this))
    }

    private fun describe(state: ShizukuState): String = when (state) {
        ShizukuState.Missing -> "not installed, or hidden from this app (optional section)"
        ShizukuState.Stopped -> "installed, but its service is not running"
        ShizukuState.Denied -> "running, access not granted yet"
        ShizukuState.Ready ->
            "ready" + if (ShizukuBridge.isServerRunning()) ", shell server running" else ""
    }

    private fun showDiagnostics() {
        ShizukuBridge.diagnostics(this).forEach { appendShizukuLog(it) }
    }

    private fun requestShizuku() {
        when (ShizukuBridge.state(this)) {
            ShizukuState.Missing ->
                appendShizukuLog(
                    "No Shizuku service reached this app. If Shizuku is installed and running, " +
                        "press Shizuku diagnostics; otherwise install it and start it once over adb " +
                        "(see docs/shizuku.md)."
                )
            ShizukuState.Stopped ->
                appendShizukuLog(
                    "Shizuku is installed but its service is not running. Open the Shizuku app and " +
                        "press Start, or run: adb shell sh " +
                        "/sdcard/Android/data/moe.shizuku.privileged.api/start.sh"
                )
            ShizukuState.Denied -> try {
                ShizukuBridge.requestPermission(REQUEST_SHIZUKU)
                appendShizukuLog("Waiting for the Shizuku consent dialog...")
            } catch (t: Throwable) {
                appendShizukuLog("Could not request access: " + (t.message ?: t.javaClass.simpleName))
            }
            ShizukuState.Ready -> appendShizukuLog("Shizuku access is already granted.")
        }
    }

    private fun startShellServer() {
        if (ShizukuBridge.state(this) != ShizukuState.Ready) {
            appendShizukuLog("Grant Shizuku access first.")
            return
        }
        try {
            val started = ShizukuBridge.startServer(packageCodePath, ServerOptions()) { line ->
                runOnUiThread { appendShizukuLog(line) }
            }
            appendShizukuLog(
                if (started) "Server started as shell UID. Press Start stream on the PC."
                else "A shell server is already running. Stop it first."
            )
        } catch (t: Throwable) {
            appendShizukuLog("Could not start the server: " + (t.message ?: t.javaClass.simpleName))
        }
        refreshStatus()
    }

    private fun stopShellServer() {
        appendShizukuLog(
            if (ShizukuBridge.stopServer()) "Shell server stopped." else "No shell server is running."
        )
        refreshStatus()
    }

    private fun enableAccessibility() {
        if (ShizukuBridge.state(this) != ShizukuState.Ready) {
            appendShizukuLog("Grant Shizuku access first.")
            return
        }
        try {
            val result = ShizukuBridge.enableAccessibility(packageName)
            appendShizukuLog(
                if (result.ok) "Accessibility enabled."
                else "Failed (exit ${result.exitCode}): ${result.output}"
            )
        } catch (t: Throwable) {
            appendShizukuLog("Could not enable accessibility: " + (t.message ?: t.javaClass.simpleName))
        }
        refreshStatus()
    }

    private fun appendShizukuLog(line: String) {
        val current = shizukuLog.text?.toString().orEmpty()
        val next = if (current.isEmpty()) line else current + "\n" + line
        shizukuLog.text = if (next.length > 4000) next.takeLast(4000) else next
    }

    private fun section(title: String): TextView = TextView(this).apply {
        text = title
        textSize = 16f
        setTextColor(Color.parseColor("#E6EDF7"))
    }

    private fun requestCapture() {
        val manager = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
        @Suppress("DEPRECATION")
        startActivityForResult(manager.createScreenCaptureIntent(), REQUEST_CAPTURE)
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode != REQUEST_CAPTURE) return
        if (resultCode != RESULT_OK || data == null) {
            status.text = "Screen capture was not approved."
            return
        }

        val intent = Intent(this, CaptureService::class.java).apply {
            putExtra(CaptureService.EXTRA_RESULT_CODE, resultCode)
            putExtra(CaptureService.EXTRA_RESULT_DATA, data)
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) startForegroundService(intent) else startService(intent)
        status.text = "Capture service started. Waiting for the PC to connect on 127.0.0.1:27183."
    }

    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return
        if (checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED) return
        requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST_NOTIFICATIONS)
    }

    private fun button(label: String, background: String, onClick: () -> Unit): Button =
        Button(this).apply {
            text = label
            setTextColor(Color.parseColor("#06121F"))
            setBackgroundColor(Color.parseColor(background))
            setOnClickListener { onClick() }
            layoutParams = LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
            ).apply { setMargins(0, 8, 0, 8) }
            gravity = Gravity.CENTER
        }

    private companion object {
        const val REQUEST_CAPTURE = 1001
        const val REQUEST_NOTIFICATIONS = 1002
        const val REQUEST_SHIZUKU = 1003
    }
}
