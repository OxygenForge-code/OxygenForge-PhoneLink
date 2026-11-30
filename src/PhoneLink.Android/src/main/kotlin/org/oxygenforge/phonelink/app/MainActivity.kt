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

/**
 * Launcher screen for the consented companion app. It explains what is needed, requests the
 * MediaProjection consent dialog and starts the capture service.
 */
class MainActivity : Activity() {

    private lateinit var status: TextView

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
        refreshStatus()
    }

    private fun refreshStatus() {
        val accessibility = if (PhoneLinkAccessibilityService.isEnabled())
            "Accessibility: enabled (touch and text injection available)"
        else
            "Accessibility: not enabled (stream is view-only until you enable it)"
        val api = "Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})"
        status.text = "$api\n$accessibility"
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
    }
}
