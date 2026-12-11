package com.atoll.connect

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.media.RingtoneManager
import android.media.Ringtone
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.InputStream
import java.security.MessageDigest
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLSocket
import kotlin.concurrent.thread

object AtollSocketClient {
    @Volatile private var socket: SSLSocket? = null
    @Volatile private var appContext: Context? = null
    private val responses = LinkedBlockingQueue<JSONObject>()
    private val outputLock = Any()
    private val transferLock = Any()
    @Volatile private var reader: Thread? = null
    @Volatile private var ringtone: Ringtone? = null

    fun attach(value: SSLSocket, context: Context) {
        detach()
        socket = value
        appContext = context.applicationContext
        reader = thread(name = "AtollConnect-reader", isDaemon = true) { readLoop(value) }
    }

    fun detach() {
        try { socket?.close() } catch (_: Exception) {}
        socket = null
        appContext = null
        reader = null
        responses.clear()
        stopRing()
    }

    fun sendJson(message: JSONObject) {
        val active = socket ?: return
        synchronized(outputLock) {
            active.outputStream.write((message.toString() + "\n").toByteArray(Charsets.UTF_8))
            active.outputStream.flush()
        }
    }

    fun sendClipboard(text: String) = sendJson(JSONObject().put("type", "clipboard").put("text", text))

    fun sendNotification(app: String, title: String, body: String) {
        sendJson(JSONObject().put("type", "notification").put("app", app).put("title", title).put("body", body))
    }

    fun sendFile(uri: Uri, context: Context, cacheDir: File) {
        val active = socket ?: throw IllegalStateException("Телефон не підключений")
        synchronized(transferLock) {
            val temp = File(cacheDir, "atoll-upload-${System.currentTimeMillis()}.tmp")
            try {
                context.contentResolver.openInputStream(uri).use { input ->
                    requireNotNull(input) { "Не вдалося відкрити файл" }
                    temp.outputStream().use { output -> input.copyTo(output) }
                }
                val digest = MessageDigest.getInstance("SHA-256")
                FileInputStream(temp).use { input ->
                    val buffer = ByteArray(128 * 1024)
                    while (true) { val count = input.read(buffer); if (count < 0) break; digest.update(buffer, 0, count) }
                }
                val name = uri.lastPathSegment?.substringAfterLast('/')?.take(120) ?: temp.name
                synchronized(outputLock) {
                    active.outputStream.write((JSONObject().put("type", "file").put("name", name)
                        .put("size", temp.length()).put("sha256", digest.digest().joinToString("") { "%02X".format(it) }).toString() + "\n").toByteArray(Charsets.UTF_8))
                    active.outputStream.flush()
                    val ready = waitForResponse("ready", 30)
                    if (ready.optString("type") != "ready") throw IllegalStateException(ready.optString("message", "ПК не прийняв файл"))
                    FileInputStream(temp).use { input -> input.copyTo(active.outputStream, 128 * 1024) }
                    active.outputStream.flush()
                    val done = waitForResponse("complete", 300)
                    if (done.optString("type") != "complete") throw IllegalStateException(done.optString("message", "Передача не завершилася"))
                }
            } finally { temp.delete() }
        }
    }

    private fun waitForResponse(expected: String, seconds: Long): JSONObject {
        val deadline = System.currentTimeMillis() + seconds * 1000
        while (System.currentTimeMillis() < deadline) {
            val message = responses.poll(1, TimeUnit.SECONDS) ?: continue
            val type = message.optString("type")
            if (type == "error") throw IllegalStateException(message.optString("message", "Помилка протоколу"))
            if (type == expected) return message
        }
        throw java.net.SocketTimeoutException("Час очікування відповіді вичерпано")
    }

    private fun readLoop(active: SSLSocket) {
        try {
            while (!active.isClosed) {
                val message = JSONObject(readLine(active.inputStream))
                when (message.optString("type")) {
                    "ready", "complete", "error" -> responses.offer(message)
                    "incomingFile" -> receiveIncomingFile(active, message)
                    "clipboard" -> {
                        val text = message.optString("text")
                        val clipboard = appContext?.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                        clipboard?.setPrimaryClip(ClipData.newPlainText("Atoll", text))
                    }
                    "ring" -> startRing()
                    "pong" -> Unit
                }
            }
        } catch (_: Exception) {
            socket = null
        }
    }

    private fun receiveIncomingFile(active: SSLSocket, message: JSONObject) {
        val name = File(message.optString("name", "received.bin")).name
        val size = message.optLong("size", -1)
        val expected = message.optString("sha256").uppercase()
        if (size < 0 || size > 1024L * 1024 * 1024 || expected.length != 64) {
            sendJson(JSONObject().put("type", "error").put("message", "Invalid file metadata"))
            return
        }
        val context = appContext ?: return
        val temp = File(context.cacheDir, "atoll-download-${System.currentTimeMillis()}.tmp")
        try {
            sendJson(JSONObject().put("type", "ready"))
            val digest = MessageDigest.getInstance("SHA-256")
            FileInputStreamPlaceholder(active, temp, size, digest)
            val actual = digest.digest().joinToString("") { "%02X".format(it) }
            if (actual != expected) throw IllegalStateException("SHA-256 mismatch")
            val folder = context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: context.filesDir
            val destination = File(folder, "${System.currentTimeMillis()}-$name")
            if (!temp.renameTo(destination)) temp.copyTo(destination, overwrite = true).also { temp.delete() }
            sendJson(JSONObject().put("type", "complete").put("name", name).put("size", size).put("sha256", actual))
        } catch (e: Exception) {
            temp.delete()
            sendJson(JSONObject().put("type", "error").put("message", e.message ?: "Receive failed"))
        }
    }

    private fun FileInputStreamPlaceholder(active: SSLSocket, target: File, size: Long, digest: MessageDigest) {
        target.outputStream().use { output ->
            val buffer = ByteArray(128 * 1024)
            var remaining = size
            while (remaining > 0) {
                val count = active.inputStream.read(buffer, 0, minOf(buffer.size.toLong(), remaining).toInt())
                if (count < 0) throw java.io.EOFException("File ended early")
                output.write(buffer, 0, count)
                digest.update(buffer, 0, count)
                remaining -= count
            }
        }
    }

    private fun startRing() {
        val context = appContext ?: return
        try {
            stopRing()
            val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)
            ringtone = RingtoneManager.getRingtone(context, uri)?.also { it.play() }
            android.os.Handler(android.os.Looper.getMainLooper()).postDelayed({ stopRing() }, 10_000)
        } catch (_: Exception) {}
    }

    private fun stopRing() {
        try { ringtone?.stop() } catch (_: Exception) {}
        ringtone = null
    }

    private fun readLine(input: InputStream): String {
        val bytes = ArrayList<Byte>()
        while (bytes.size < 16 * 1024) {
            val value = input.read()
            if (value < 0) throw java.io.EOFException()
            if (value == 10) return bytes.toByteArray().toString(Charsets.UTF_8).trimEnd('\r')
            bytes.add(value.toByte())
        }
        throw IllegalStateException("Protocol line too long")
    }
}
