package org.oxygenforge.phonelink.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.IBinder
import org.oxygenforge.phonelink.DeviceInfoCollector
import org.oxygenforge.phonelink.InputInjector
import org.oxygenforge.phonelink.KeyAction
import org.oxygenforge.phonelink.ServerOptions
import org.oxygenforge.phonelink.SessionServer
import org.oxygenforge.phonelink.TouchAction
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Foreground service that owns the MediaProjection session and serves the PhoneLink protocol on
 * 127.0.0.1, reached from the PC through `adb forward tcp:27183 tcp:27183`.
 *
 * The projection is created only after the user approves the system consent dialog, and the
 * notification stays visible for as long as the screen is being shared.
 */
class CaptureService : Service() {

    private val running = AtomicBoolean(false)
    private var worker: Thread? = null
    private var serverSocket: ServerSocket? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        createChannel()
        val notification = buildNotification("Waiting for the PC to connect…")
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }

        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }

        val resultCode = intent?.getIntExtra(EXTRA_RESULT_CODE, 0) ?: 0
        @Suppress("DEPRECATION")
        val resultData: Intent? = intent?.getParcelableExtra(EXTRA_RESULT_DATA)
        if (resultData == null) {
            notify("Screen capture was not approved.")
            stopSelf()
            return START_NOT_STICKY
        }

        if (running.compareAndSet(false, true)) {
            worker = Thread({ runServer(resultCode, resultData) }, "phonelink-server").also { it.start() }
        }
        return START_NOT_STICKY
    }

    private fun runServer(resultCode: Int, resultData: Intent) {
        try {
            val manager = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            val projection = manager.getMediaProjection(resultCode, resultData)
            if (projection == null) {
                log("The system refused the screen capture token.")
                notify("Screen capture was refused.")
                return
            }

            val options = ServerOptions()
            val geometry = DisplayProbe.geometry(this)
            val (width, height) = DeviceInfoCollector.scaledSize(geometry.width, geometry.height, options.maxSize)
            val source = AppProjectionSource(projection, geometry, width, height) { log(it) }

            val injector: InputInjector = PhoneLinkAccessibilityService.instance?.let { service ->
                log("Input injection: AccessibilityService")
                AccessibilityInputInjector(service)
            } ?: run {
                log("Accessibility service is not enabled; the stream will be view-only.")
                NoOpInputInjector
            }

            val bound = try {
                ServerSocket(options.port, 4, InetAddress.getByName("127.0.0.1"))
            } catch (e: java.net.BindException) {
                log("Port ${options.port} is already in use: a previous server is still running.")
                log("Stop it on the phone, then start capture again.")
                notify("Port ${options.port} is busy — stop the previous server first.")
                return
            }

            bound.use { server ->
                serverSocket = server
                log("Listening on 127.0.0.1:${options.port} (use: adb forward tcp:${options.port} tcp:${options.port})")
                notify("Waiting for the PC to connect…")
                val socket = server.accept()
                log("PC connected from ${socket.inetAddress.hostAddress}")
                notify("Streaming to the PC")
                SessionServer(options, source, injector, geometry) { log(it) }.serve(socket)
                socket.close()
            }
        } catch (t: Throwable) {
            log("Capture service stopped: ${t.message ?: t.javaClass.simpleName}")
            notify("Capture stopped: ${t.message ?: "unknown error"}")
        } finally {
            running.set(false)
            stopSelf()
        }
    }

    private fun log(message: String) {
        android.util.Log.i(TAG, message)
        notify(message)
    }

    override fun onDestroy() {
        try { serverSocket?.close() } catch (_: Throwable) {}
        worker?.interrupt()
        worker = null
        super.onDestroy()
    }

    private fun createChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val manager = getSystemService(NotificationManager::class.java)
        if (manager.getNotificationChannel(CHANNEL_ID) != null) return
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_ID, "PhoneLink capture", NotificationManager.IMPORTANCE_LOW),
        )
    }

    private fun buildNotification(text: String): Notification {
        val builder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            Notification.Builder(this, CHANNEL_ID)
        } else {
            @Suppress("DEPRECATION")
            Notification.Builder(this)
        }
        return builder
            .setContentTitle("OxygenForge PhoneLink")
            .setContentText(text)
            .setSmallIcon(android.R.drawable.ic_menu_camera)
            .setOngoing(true)
            .build()
    }

    private fun notify(text: String) {
        try {
            getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(text))
        } catch (_: Throwable) {
        }
    }

    private object NoOpInputInjector : InputInjector {
        override val label = "none (accessibility disabled)"
        override fun touch(action: TouchAction, x: Int, y: Int, pressure: Int) = Unit
        override fun key(action: KeyAction, keyCode: Int, metaState: Int, repeat: Int) = Unit
        override fun text(text: String) = Unit
        override fun scroll(x: Int, y: Int, hScroll: Float, vScroll: Float) = Unit
        override fun release() = Unit
    }

    companion object {
        private const val TAG = "PhoneLinkCapture"
        private const val CHANNEL_ID = "phonelink_capture"
        private const val NOTIFICATION_ID = 4711

        const val ACTION_STOP = "org.oxygenforge.phonelink.app.STOP"
        const val EXTRA_RESULT_CODE = "resultCode"
        const val EXTRA_RESULT_DATA = "resultData"
    }
}
