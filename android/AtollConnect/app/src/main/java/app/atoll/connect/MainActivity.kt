package app.atoll.connect

import android.app.Activity
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import com.google.android.gms.mlkit.vision.codescanner.GmsBarcodeScanning
import com.google.android.gms.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.barcode.common.Barcode
import org.json.JSONObject
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.IOException
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.Future
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

class MainActivity : Activity() {
    private val worker: ExecutorService = Executors.newSingleThreadExecutor()
    private val stopRequested = AtomicBoolean(false)

    private lateinit var statusText: TextView
    private lateinit var detailText: TextView
    private lateinit var scanButton: Button
    private lateinit var disconnectButton: Button

    @Volatile private var activeSocket: SSLSocket? = null
    @Volatile private var connected = false
    private var sessionJob: Future<*>? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.statusBarColor = Color.rgb(17, 19, 24)
        window.navigationBarColor = Color.rgb(17, 19, 24)
        setContentView(createContent())
    }

    private fun createContent(): View {
        val page = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(24), dp(28), dp(24), dp(24))
            setBackgroundColor(Color.rgb(17, 19, 24))
        }
        val scroll = ScrollView(this)
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
        }
        scroll.addView(content, ScrollView.LayoutParams(
            ScrollView.LayoutParams.MATCH_PARENT,
            ScrollView.LayoutParams.WRAP_CONTENT
        ))

        content.addView(TextView(this).apply {
            text = "ATOLL CONNECT"
            textSize = 12f
            setTextColor(Color.rgb(174, 178, 190))
            letterSpacing = 0.16f
            gravity = Gravity.CENTER
        }, matchWidthWrap())

        content.addView(TextView(this).apply {
            text = "Підключення до ПК"
            textSize = 28f
            setTextColor(Color.WHITE)
            gravity = Gravity.CENTER
            setPadding(0, dp(12), 0, dp(10))
        }, matchWidthWrap())

        statusText = TextView(this).apply {
            text = "Скануй QR-код у вікні Atoll Connect на комп’ютері"
            textSize = 15f
            setTextColor(Color.rgb(191, 196, 208))
            gravity = Gravity.CENTER
            setPadding(dp(8), dp(4), dp(8), dp(8))
        }
        content.addView(statusText, matchWidthWrap())

        detailText = TextView(this).apply {
            text = "Телефон і комп’ютер мають бути в одній локальній мережі."
            textSize = 13f
            setTextColor(Color.rgb(139, 145, 160))
            gravity = Gravity.CENTER
            setPadding(dp(8), dp(6), dp(8), dp(22))
        }
        content.addView(detailText, matchWidthWrap())

        scanButton = Button(this).apply {
            text = "Сканувати QR-код"
            isAllCaps = false
            setTextColor(Color.WHITE)
            setBackgroundColor(Color.rgb(174, 78, 122))
            setOnClickListener { scanQr() }
        }
        content.addView(scanButton, matchWidthWrap())

        disconnectButton = Button(this).apply {
            text = "Відключити"
            isAllCaps = false
            visibility = View.GONE
            setOnClickListener { disconnectByUser() }
        }
        content.addView(disconnectButton, matchWidthWrap())

        content.addView(TextView(this).apply {
            text = "З’єднання захищене TLS. Підключення приймається лише після підтвердження у Windows."
            textSize = 12f
            setTextColor(Color.rgb(112, 119, 134))
            gravity = Gravity.CENTER
            setPadding(dp(8), dp(30), dp(8), dp(8))
        }, matchWidthWrap())

        page.addView(scroll, LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f
        ))
        return page
    }

    private fun scanQr() {
        if (connected) return
        val options = GmsBarcodeScannerOptions.Builder()
            .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
            .enableAutoZoom()
            .build()

        scanButton.isEnabled = false
        statusText.text = "Відкриваю сканер…"
        GmsBarcodeScanning.getClient(this, options)
            .startScan()
            .addOnSuccessListener { barcode ->
                val value = barcode.rawValue
                if (value.isNullOrBlank()) showScanError("QR-код не містить даних Atoll Connect")
                else connectFromQr(value)
            }
            .addOnCanceledListener {
                statusText.text = "Сканування скасовано"
                scanButton.isEnabled = true
            }
            .addOnFailureListener { error ->
                showScanError("Сканер недоступний: ${error.localizedMessage ?: "перевір Google Play services"}")
            }
    }

    private fun connectFromQr(rawValue: String) {
        try {
            val uri = Uri.parse(rawValue)
            require(uri.scheme == "atollconnect" && uri.host == "pair") { "Це не QR-код Atoll Connect" }
            val host = uri.getQueryParameter("host") ?: error("У QR немає адреси ПК")
            val port = (uri.getQueryParameter("port") ?: "47831").toInt()
            val code = uri.getQueryParameter("code") ?: error("У QR немає коду")
            val fingerprint = uri.getQueryParameter("fp")?.uppercase()
                ?: error("У QR немає відбитка сертифіката")

            require(isPrivateLanAddress(host)) { "QR має містити адресу ПК у локальній мережі" }
            require(port in 1..65535 && code.matches(Regex("[0-9]{6}"))) { "Некоректні параметри QR" }
            require(fingerprint.matches(Regex("[A-F0-9]{64}"))) { "Некоректний TLS fingerprint" }

            stopRequested.set(false)
            scanButton.isEnabled = false
            statusText.text = "З’єднуюся з $host…"
            detailText.text = "Після запиту підтверди підключення у вікні Atoll на ПК."
            sessionJob = worker.submit { openSecureSession(host, port, code, fingerprint) }
        } catch (error: Exception) {
            showScanError(error.message ?: "Не вдалося прочитати QR-код")
        }
    }

    private fun openSecureSession(host: String, port: Int, code: String, fingerprint: String) {
        var socket: SSLSocket? = null
        var failure: String? = null
        try {
            val context = createPinnedTlsContext(fingerprint)
            val raw = Socket()
            raw.connect(InetSocketAddress(host, port), 10_000)
            socket = context.socketFactory.createSocket(raw, host, port, true) as SSLSocket
            socket.soTimeout = 45_000
            socket.startHandshake()
            activeSocket = socket

            val reader = BufferedReader(InputStreamReader(socket.inputStream, StandardCharsets.UTF_8))
            val writer = BufferedWriter(OutputStreamWriter(socket.outputStream, StandardCharsets.UTF_8))
            val request = JSONObject()
                .put("type", "pair")
                .put("code", code)
                .put("deviceName", Build.MODEL ?: "Android")

            writer.write(request.toString())
            writer.newLine()
            writer.flush()

            val replyLine = reader.readLine() ?: throw IOException("Atoll закрив з’єднання")
            val reply = JSONObject(replyLine)
            if (reply.optString("type") != "paired") {
                val reason = when (reply.optString("reason")) {
                    "invalid_code" -> "Код застарів. Онови QR-код у Atoll."
                    "not_approved" -> "Підключення не підтверджено на ПК."
                    else -> "Запит на підключення відхилено."
                }
                throw IOException(reason)
            }

            val token = reply.getString("token")
            connected = true
            runOnUiThread {
                statusText.text = "Підключено до Atoll"
                statusText.setTextColor(Color.rgb(143, 218, 169))
                detailText.text = "Захищений сеанс активний. Закрий вікно Connect на ПК або натисни «Відключити», щоб завершити."
                scanButton.visibility = View.GONE
                disconnectButton.visibility = View.VISIBLE
            }

            while (!stopRequested.get()) {
                Thread.sleep(15_000)
                if (stopRequested.get()) break
                writer.write(JSONObject().put("type", "ping").put("token", token).toString())
                writer.newLine()
                writer.flush()

                val pongLine = reader.readLine() ?: throw IOException("ПК відключився")
                if (JSONObject(pongLine).optString("type") != "pong")
                    throw IOException("Втрачено підтвердження з’єднання")
                runOnUiThread { detailText.text = "Захищений сеанс активний · зв’язок перевірено" }
            }

            try {
                writer.write(JSONObject().put("type", "disconnect").toString())
                writer.newLine()
                writer.flush()
            } catch (_: Exception) { }
        } catch (error: Exception) {
            if (!stopRequested.get()) failure = error.message ?: "Не вдалося підключитися"
        } finally {
            connected = false
            try { socket?.close() } catch (_: Exception) { }
            activeSocket = null
            if (!stopRequested.get()) {
                runOnUiThread {
                    if (failure != null) showScanError(failure!!)
                    else {
                        statusText.text = "З’єднання завершено"
                        statusText.setTextColor(Color.rgb(191, 196, 208))
                        detailText.text = "Можеш знову сканувати QR-код у вікні Atoll."
                        scanButton.visibility = View.VISIBLE
                        scanButton.isEnabled = true
                        disconnectButton.visibility = View.GONE
                    }
                }
            }
        }
    }

    private fun createPinnedTlsContext(expectedFingerprint: String): SSLContext {
        val expected = expectedFingerprint.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        val manager = object : X509TrustManager {
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
            override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) {
                throw CertificateException("Client certificates are not used")
            }
            override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
                if (chain.isEmpty()) throw CertificateException("Missing server certificate")
                val actual = MessageDigest.getInstance("SHA-256").digest(chain[0].encoded)
                if (!MessageDigest.isEqual(actual, expected))
                    throw CertificateException("TLS certificate fingerprint does not match the QR code")
            }
        }
        return SSLContext.getInstance("TLS").apply { init(null, arrayOf(manager), SecureRandom()) }
    }

    private fun isPrivateLanAddress(host: String): Boolean {
        val address = InetAddress.getByName(host)
        if (address !is Inet4Address) return false
        val parts = host.split(".").mapNotNull { it.toIntOrNull() }
        if (parts.size != 4 || parts.any { it !in 0..255 }) return false
        return parts[0] == 10 ||
            (parts[0] == 192 && parts[1] == 168) ||
            (parts[0] == 172 && parts[1] in 16..31) ||
            (parts[0] == 169 && parts[1] == 254)
    }

    private fun disconnectByUser() {
        stopRequested.set(true)
        sessionJob?.cancel(true)
        try { activeSocket?.close() } catch (_: Exception) { }
        connected = false
        statusText.text = "Відключено"
        statusText.setTextColor(Color.rgb(191, 196, 208))
        detailText.text = "Для нового сеансу проскануй QR-код у вікні Atoll."
        scanButton.visibility = View.VISIBLE
        scanButton.isEnabled = true
        disconnectButton.visibility = View.GONE
    }

    private fun showScanError(message: String) {
        statusText.text = message
        statusText.setTextColor(Color.rgb(238, 155, 155))
        detailText.text = "Переконайся, що обидва пристрої в одній Wi-Fi/LAN мережі та Atoll Connect відкритий на ПК."
        scanButton.visibility = View.VISIBLE
        scanButton.isEnabled = true
        disconnectButton.visibility = View.GONE
    }

    private fun matchWidthWrap() = LinearLayout.LayoutParams(
        LinearLayout.LayoutParams.MATCH_PARENT,
        LinearLayout.LayoutParams.WRAP_CONTENT
    ).apply { bottomMargin = dp(10) }

    private fun dp(value: Int): Int = (value * resources.displayMetrics.density).toInt()

    override fun onDestroy() {
        stopRequested.set(true)
        sessionJob?.cancel(true)
        try { activeSocket?.close() } catch (_: Exception) { }
        worker.shutdownNow()
        super.onDestroy()
    }
}
