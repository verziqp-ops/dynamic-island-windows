package com.atoll.connect

import android.Manifest
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.core.content.ContextCompat
import com.google.mlkit.vision.barcode.BarcodeScannerOptions
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.common.InputImage
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.File
import java.io.FileInputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity : AppCompatActivity() {
    private lateinit var status: TextView
    private lateinit var previewView: PreviewView
    private lateinit var cameraArea: LinearLayout
    private val cameraExecutor = Executors.newSingleThreadExecutor()
    private val worker = CoroutineScope(Dispatchers.Main)
    private val scanning = AtomicBoolean(false)
    private var connection: SSLSocket? = null
    private var pairing: JSONObject? = null
    private lateinit var sendButton: Button
    private val scanner = BarcodeScanning.getClient(
        BarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
    )

    private val requestCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) startScanner() else setStatus("Для сканування QR потрібен дозвіл на камеру.")
    }
    private val chooseFile = registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) sendSelectedFile(uri)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        buildUi()
    }

    private fun buildUi() {
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(24, 30, 24, 24)
            setBackgroundColor(0xFF15171D.toInt())
        }
        fun label(text: String, size: Float, color: Int = 0xFFF2F3F7.toInt()): TextView =
            TextView(this).apply { this.text = text; textSize = size; setTextColor(color) }
        root.addView(label("Atoll Connect", 26f))
        root.addView(label("З'єднання з Atoll на Windows", 14f, 0xFFA8ADBA.toInt()))
        status = label("Не підключено", 14f)
        status.setPadding(0, 22, 0, 18)
        root.addView(status)

        val scanButton = Button(this).apply {
            text = "Сканувати QR з Atoll"
            setOnClickListener {
                if (ContextCompat.checkSelfPermission(this@MainActivity, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) startScanner()
                else requestCamera.launch(Manifest.permission.CAMERA)
            }
        }
        root.addView(scanButton)

        cameraArea = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        previewView = PreviewView(this)
        cameraArea.addView(previewView, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 360))
        root.addView(cameraArea)

        sendButton = Button(this).apply {
            text = "Надіслати файл на ПК"
            isEnabled = false
            setOnClickListener { chooseFile.launch(arrayOf("*/*")) }
            tag = "send"
        }
        root.addView(sendButton)
        root.addView(label("Підключення працює в одній локальній мережі. Передача захищена TLS із перевіркою сертифіката та SHA-256 файлу.", 12f, 0xFF9EA6B7.toInt()).apply {
            setPadding(0, 22, 0, 0)
        })
        setContentView(root)
    }

    private fun startScanner() {
        cameraArea.visibility = View.VISIBLE
        setStatus("Наведи камеру на QR-код у вікні Atoll.")
        val providerFuture = ProcessCameraProvider.getInstance(this)
        providerFuture.addListener({
            val provider = providerFuture.get()
            val preview = Preview.Builder().build().also { it.setSurfaceProvider(previewView.surfaceProvider) }
            val analysis = ImageAnalysis.Builder()
                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                .build()
            analysis.setAnalyzer(cameraExecutor) { proxy ->
                val media = proxy.image
                if (media == null || scanning.get()) { proxy.close(); return@setAnalyzer }
                val image = InputImage.fromMediaImage(media, proxy.imageInfo.rotationDegrees)
                scanner.process(image)
                    .addOnSuccessListener { codes ->
                        val raw = codes.firstOrNull { it.rawValue?.contains("AtollConnect") == true }?.rawValue
                        if (raw != null && scanning.compareAndSet(false, true)) {
                            runOnUiThread { cameraArea.visibility = View.GONE }
                            provider.unbindAll()
                            connectFromQr(raw)
                        }
                    }
                    .addOnCompleteListener { proxy.close() }
            }
            try {
                provider.unbindAll()
                provider.bindToLifecycle(this, CameraSelector.DEFAULT_BACK_CAMERA, preview, analysis)
            } catch (e: Exception) {
                setStatus("Камеру не вдалося запустити: ${e.message}")
            }
        }, ContextCompat.getMainExecutor(this))
    }

    private fun connectFromQr(raw: String) {
        worker.launch {
            try {
                val payload = JSONObject(raw)
                require(payload.optString("app") == "AtollConnect" && payload.optInt("version") == 1) { "Непідтримуваний QR-код" }
                pairing = payload
                setStatus("Підключення до комп'ютера… Підтверди запит у Windows.")
                withContext(Dispatchers.IO) { openConnection(payload) }
                setStatus("Підключено до Atoll. Можна надсилати файли.")
                sendButton.isEnabled = true
            } catch (e: Exception) {
                scanning.set(false)
                setStatus("Не вдалося підключитися: ${e.message}")
            }
        }
    }

    private fun openConnection(payload: JSONObject) {
        val addresses = payload.getJSONArray("addresses")
        val port = payload.getInt("port")
        val expectedPin = payload.getString("certificateSha256").uppercase()
        val token = payload.getString("token")
        var lastError: Exception? = null
        for (i in 0 until addresses.length()) {
            val host = addresses.getString(i)
            try {
                val trust = object : X509TrustManager {
                    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
                    override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) {}
                    override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
                        val actual = MessageDigest.getInstance("SHA-256").digest(chain.first().encoded)
                            .joinToString("") { "%02X".format(it) }
                        if (actual != expectedPin) throw java.security.cert.CertificateException("Сертифікат Atoll не збігається")
                    }
                }
                val context = SSLContext.getInstance("TLS")
                context.init(null, arrayOf(trust), SecureRandom())
                val socket = context.socketFactory.createSocket() as SSLSocket
                socket.connect(InetSocketAddress(host, port), 7000)
                socket.soTimeout = 30_000
                socket.startHandshake()
                writeLine(socket.outputStream, JSONObject().put("type", "pair").put("token", token).put("deviceName", android.os.Build.MODEL))
                val reply = JSONObject(readLine(socket.inputStream))
                if (reply.optString("type") != "paired") throw IllegalStateException(reply.optString("message", "Запит на сполучення відхилено"))
                connection = socket
                return
            } catch (e: Exception) { lastError = e }
        }
        throw lastError ?: IllegalStateException("Не знайдено комп'ютер у локальній мережі")
    }

    private fun sendSelectedFile(uri: Uri) {
        worker.launch {
            val socket = connection ?: run { setStatus("Спочатку підключи телефон."); return@launch }
            val temp = File(cacheDir, "atoll-send-${System.currentTimeMillis()}.tmp")
            try {
                setStatus("Підготовка файлу…")
                withContext(Dispatchers.IO) {
                    contentResolver.openInputStream(uri).use { input ->
                        requireNotNull(input) { "Не вдалося відкрити файл" }
                        temp.outputStream().use { output -> input.copyTo(output) }
                    }
                    val size = temp.length()
                    val digest = MessageDigest.getInstance("SHA-256")
                    FileInputStream(temp).use { input ->
                        val buffer = ByteArray(128 * 1024)
                        while (true) { val n = input.read(buffer); if (n < 0) break; digest.update(buffer, 0, n) }
                    }
                    val name = uri.lastPathSegment?.substringAfterLast('/')?.take(120) ?: temp.name
                    writeLine(socket.outputStream, JSONObject()
                        .put("type", "file").put("name", name).put("size", size)
                        .put("sha256", digest.digest().joinToString("") { "%02X".format(it) }))
                    val ready = JSONObject(readLine(socket.inputStream))
                    if (ready.optString("type") != "ready") throw IllegalStateException(ready.optString("message", "ПК не прийняв файл"))
                    FileInputStream(temp).use { input -> input.copyTo(socket.outputStream, 128 * 1024) }
                    socket.outputStream.flush()
                    val done = JSONObject(readLine(socket.inputStream))
                    if (done.optString("type") != "complete") throw IllegalStateException(done.optString("message", "Передача не завершилась"))
                }
                setStatus("Файл успішно передано на ПК.")
            } catch (e: Exception) {
                connection?.close()
                connection = null
                setStatus("Помилка передачі: ${e.message}")
            } finally { temp.delete() }
        }
    }

    private fun writeLine(output: OutputStream, value: JSONObject) {
        output.write((value.toString() + "\n").toByteArray(Charsets.UTF_8))
        output.flush()
    }

    private fun readLine(input: InputStream): String {
        val bytes = ArrayList<Byte>()
        while (bytes.size < 16 * 1024) {
            val b = input.read()
            if (b < 0) throw java.io.EOFException()
            if (b == 10) return bytes.toByteArray().toString(Charsets.UTF_8).trimEnd('\r')
            bytes.add(b.toByte())
        }
        throw IllegalStateException("Завеликий пакет")
    }

    private fun setStatus(message: String) = runOnUiThread { status.text = message }

    override fun onDestroy() {
        try { connection?.close() } catch (_: Exception) {}
        scanner.close()
        cameraExecutor.shutdown()
        super.onDestroy()
    }
}
