package org.oxygenforge.phonelink.server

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
        val geometry = DisplayProbe.read(options.displayId)
        val (captureWidth, captureHeight) = DeviceInfoCollector.scaledSize(geometry.width, geometry.height, options.maxSize)

        println("PhoneLink server starting: port=" + options.port + " codec=" + options.codec +
            " bitrate=" + options.bitrateBps + " maxSize=" + options.maxSize +
            " display=" + geometry.width + "x" + geometry.height + " capture=" + captureWidth + "x" + captureHeight +
            " layerStack=" + geometry.layerStack)

        val log: (String) -> Unit = { message ->
            println(message)
            android.util.Log.i("PhoneLink", message)
        }

        val source = ShellProjectionSource(geometry, captureWidth, captureHeight, log)
        val injector = ShellInputInjector(log)

        val serverSocket = try {
            ServerSocket(options.port, 4, InetAddress.getByName("127.0.0.1"))
        } catch (e: java.net.BindException) {
            println("FATAL: port ${options.port} is already in use — another PhoneLink server is still running.")
            println("       Stop it on the phone (or run: adb shell pkill -f oxygenforge-server) and try again.")
            android.util.Log.e("PhoneLink", "bind failed", e)
            return
        }

        serverSocket.use { server ->
            println("Listening on 127.0.0.1:" + options.port + " (adb forward only)")
            val socket = server.accept()
            println("Client connected from " + socket.inetAddress.hostAddress)
            val session = SessionServer(options, source, injector, geometry, log)
            session.serve(socket)
            try { socket.close() } catch (_: Throwable) {}
        }
        println("Server exiting")
    }

}
