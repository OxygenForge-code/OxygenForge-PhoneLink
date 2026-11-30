package org.oxygenforge.phonelink.server

import android.content.Context
import android.os.Handler
import android.os.HandlerThread
import org.oxygenforge.phonelink.DeviceInfoCollector
import org.oxygenforge.phonelink.ServerOptions
import org.oxygenforge.phonelink.SessionServer
import org.oxygenforge.phonelink.ShellInputInjector
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.CountDownLatch

/**
 * Entry point for the ADB-trusted server, launched as:
 *
 *   adb shell CLASSPATH=/data/local/tmp/oxygenforge/server.dex \
 *       app_process / org.oxygenforge.phonelink.server.Server --port=27183 ...
 *
 * One process serves exactly one PC session, then exits. A fresh process per session keeps
 * the MediaProjection and encoder lifecycle simple and avoids leaking hardware encoders.
 */
object Server {

    @JvmStatic
    fun main(args: Array<String>) {
        val options = ServerOptions.parse(args)
        val latch = CountDownLatch(1)

        // MediaCodec callbacks and MediaProjection both need a Looper on the calling thread.
        val thread = HandlerThread("phonelink-main").also { it.start() }
        val handler = Handler(thread.looper)

        handler.post {
            try {
                run(options)
            } catch (t: Throwable) {
                println("FATAL: " + (t.message ?: t.javaClass.name))
                t.printStackTrace(System.out)
            } finally {
                latch.countDown()
            }
        }

        latch.await()
        thread.quitSafely()
        System.out.flush()
        Runtime.getRuntime().halt(0)
    }

    private fun run(options: ServerOptions) {
        val context = systemContext() ?: throw IllegalStateException(
            "Could not obtain a system Context in this app_process process. " +
                "Use the installed companion app and press Start capture instead " +
                "(see docs/limitations.md).",
        )

        val geometry = DeviceInfoCollector.geometry(context, options.displayId)
        val (captureWidth, captureHeight) = DeviceInfoCollector.scaledSize(geometry.width, geometry.height, options.maxSize)

        println("PhoneLink server starting: port=" + options.port + " codec=" + options.codec +
            " bitrate=" + options.bitrateBps + " maxSize=" + options.maxSize +
            " display=" + geometry.width + "x" + geometry.height + " capture=" + captureWidth + "x" + captureHeight)

        val log: (String) -> Unit = { message ->
            println(message)
            android.util.Log.i("PhoneLink", message)
        }

        val source = ShellProjectionSource(context, geometry, captureWidth, captureHeight, log)
        val injector = ShellInputInjector(log)

        ServerSocket(options.port, 4, InetAddress.getByName("127.0.0.1")).use { server ->
            println("Listening on 127.0.0.1:" + options.port + " (adb forward only)")
            val socket = server.accept()
            println("Client connected from " + socket.inetAddress.hostAddress)
            val session = SessionServer(options, source, injector, geometry, log)
            session.serve(socket)
            try { socket.close() } catch (_: Throwable) {}
        }
        println("Server exiting")
    }

    /**
     * A Context for MediaProjection and DisplayManager.
     *
     * `getSystemContext()` is an *instance* method, and a bare `app_process` has no
     * ActivityThread at all, so the instance has to be created first with the hidden
     * `ActivityThread.systemMain()`. That is the same bootstrap other app_process tools use; it
     * does not require root and does not change this process's privileges.
     */
    private fun systemContext(): Context? = try {
        val threadClass = Class.forName("android.app.ActivityThread")
        fun method(name: String) = threadClass.getDeclaredMethod(name).apply { isAccessible = true }

        var thread = method("currentActivityThread").invoke(null)
        if (thread == null) {
            println("No ActivityThread in this process, calling ActivityThread.systemMain()")
            thread = method("systemMain").invoke(null)
        }
        if (thread == null) {
            println("ActivityThread.systemMain() returned null")
            null
        } else {
            val context = method("getSystemContext").invoke(thread) as? Context
            println(
                if (context == null) "getSystemContext() returned null"
                else "System context obtained (package " + context.packageName + ")"
            )
            context
        }
    } catch (e: Throwable) {
        val cause = if (e is java.lang.reflect.InvocationTargetException) e.targetException else e
        println("getSystemContext failed: " + cause.javaClass.name + ": " + (cause.message ?: "no message"))
        null
    }
}
