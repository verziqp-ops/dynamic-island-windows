using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>Independent TLS LAN transport for Atoll Connect.</summary>
public sealed class AtollConnectHost : IAsyncDisposable
{
    private const int Port = 47831;
    private const long MaxFileBytes = 1024L * 1024 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(IPAddress.Any, Port);
    private readonly X509Certificate2 _certificate;
    private readonly string _pairingToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string _receiveFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Atoll Received");
    private readonly SemaphoreSlim _transferGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private Task? _acceptLoop;
    private readonly object _activeStreamGate = new();
    private Stream? _activeStream;
    private TaskCompletionSource<string>? _replyWaiter;

    public event Func<string, Task<bool>>? PairingRequested;
    public event Action<string>? StatusChanged;
    public event Action<string>? FileReceived;
    public event Action<string>? ClipboardReceived;
    public event Action<string>? NotificationReceived;
    public event Action<string>? DeviceStatusChanged;

    public string PairingPayload { get; }

    public AtollConnectHost()
    {
        _certificate = CreateCertificate();
        Directory.CreateDirectory(_receiveFolder);
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Select(a => a.Address.ToString()).Distinct().ToArray();

        PairingPayload = JsonSerializer.Serialize(new {
            app = "AtollConnect", version = 1, addresses, port = Port, token = _pairingToken,
            certificateSha256 = Convert.ToHexString(SHA256.HashData(_certificate.RawData))
        });
    }

    public void Start()
    {
        _listener.Start(8);
        _acceptLoop = AcceptLoopAsync(_stop.Token);
        StatusChanged?.Invoke("Очікування підключення через локальну мережу");
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Atoll Connect", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { StatusChanged?.Invoke("Помилка мережі: " + ex.Message); continue; }
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (var stream = new System.Net.Security.SslStream(client.GetStream(), false))
        {
            try
            {
                await stream.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, ct);

                using var hello = JsonDocument.Parse(await ReadLineAsync(stream, ct));
                var h = hello.RootElement;
                if (!h.TryGetProperty("type", out var type) || type.GetString() != "pair" ||
                    !h.TryGetProperty("token", out var token) ||
                    !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token.GetString() ?? ""), Encoding.UTF8.GetBytes(_pairingToken)))
                {
                    await WriteJsonAsync(stream, new { type = "error", message = "Pairing token invalid or expired" }, ct);
                    return;
                }

                string deviceName = h.TryGetProperty("deviceName", out var name) ? name.GetString() ?? "Android" : "Android";
                bool approved = PairingRequested != null && await PairingRequested.Invoke(deviceName);
                if (!approved) { await WriteJsonAsync(stream, new { type = "rejected" }, ct); return; }

                bool occupied;
                lock (_activeStreamGate)
                {
                    occupied = _activeStream != null;
                    if (!occupied) _activeStream = stream;
                }
                if (occupied)
                {
                    await WriteJsonAsync(stream, new { type = "error", message = "Atoll Connect already has an active device" }, ct);
                    return;
                }
                await WriteJsonAsync(stream, new { type = "paired", deviceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), capabilities = new[] { "file-transfer", "clipboard", "notifications", "battery", "ring" } }, ct);
                StatusChanged?.Invoke($"Підключено: {deviceName}");

                while (!ct.IsCancellationRequested && client.Connected)
                {
                    string line;
                    try { line = await ReadLineAsync(stream, ct); }
                    catch (EndOfStreamException) { break; }
                    using var message = JsonDocument.Parse(line);
                    var msg = message.RootElement;
                    string command = msg.TryGetProperty("type", out var commandType) ? commandType.GetString() ?? "" : "";
                    switch (command)
                    {
                        case "ready":
                        case "complete":
                            _replyWaiter?.TrySetResult(line);
                            break;
                        case "file":
                            await ReceiveFileAsync(stream, msg, ct);
                            break;
                        case "clipboard":
                            ClipboardReceived?.Invoke(msg.TryGetProperty("text", out var clip) ? clip.GetString() ?? "" : "");
                            break;
                        case "notification":
                            NotificationReceived?.Invoke($"{msg.GetProperty("app").GetString()}: {msg.GetProperty("title").GetString()} — {msg.GetProperty("body").GetString()}");
                            break;
                        case "status":
                            DeviceStatusChanged?.Invoke($"Батарея: {msg.GetProperty("battery").GetInt32()}% · {(msg.TryGetProperty("charging", out var ch) && ch.GetBoolean() ? "заряджається" : "не заряджається")}");
                            break;
                        case "ping":
                            break;
                        default:
                            await WriteJsonAsync(stream, new { type = "error", message = "Unsupported command" }, ct);
                            break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { StatusChanged?.Invoke("З'єднання завершено: " + ex.Message); }
            finally
            {
                lock (_activeStreamGate)
                    if (ReferenceEquals(_activeStream, stream)) _activeStream = null;
            }
        }
    }

    private async Task ReceiveFileAsync(Stream stream, JsonElement message, CancellationToken ct)
    {
        await _transferGate.WaitAsync(ct);
        try
        {
            await _writeGate.WaitAsync(ct);
            try
            {
                string name = message.TryGetProperty("name", out var n) ? Path.GetFileName(n.GetString() ?? "file.bin") : "file.bin";
                long size = message.TryGetProperty("size", out var s) ? s.GetInt64() : -1;
                string expectedHash = message.TryGetProperty("sha256", out var h) ? h.GetString() ?? "" : "";
                if (size < 0 || size > MaxFileBytes || expectedHash.Length != 64)
                {
                    await WriteJsonAsync(stream, new { type = "error", message = "Invalid file metadata" }, ct);
                    return;
                }

                string temp = Path.Combine(_receiveFolder, Guid.NewGuid().ToString("N") + ".part");
                string stem = $"{Path.GetFileNameWithoutExtension(name)}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
                string destination = Path.Combine(_receiveFolder, stem[..Math.Min(80, stem.Length)] + Path.GetExtension(name));
                try
                {
                    await WriteJsonAsync(stream, new { type = "ready" }, ct);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        byte[] buffer = new byte[128 * 1024];
                        long remaining = size;
                        while (remaining > 0)
                        {
                            int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
                            if (read == 0) throw new EndOfStreamException("File transfer ended early");
                            await output.WriteAsync(buffer.AsMemory(0, read), ct);
                            hash.AppendData(buffer, 0, read);
                            remaining -= read;
                        }
                        await output.FlushAsync(ct);
                    }

                    string actualHash = Convert.ToHexString(hash.GetHashAndReset());
                    if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actualHash), Encoding.ASCII.GetBytes(expectedHash.ToUpperInvariant())))
                        throw new InvalidDataException("SHA-256 mismatch");
                    File.Move(temp, destination, false);
                    FileReceived?.Invoke(destination);
                    await WriteJsonAsync(stream, new { type = "complete", name, size, sha256 = actualHash }, ct);
                }
                catch { try { File.Delete(temp); } catch { } throw; }
            }
            finally { _writeGate.Release(); }
        }
        finally { _transferGate.Release(); }
    }

    public async Task SendFileAsync(string path, CancellationToken ct = default)
    {
        var stream = _activeStream ?? throw new InvalidOperationException("Телефон не підключений.");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > MaxFileBytes) throw new InvalidOperationException("Файл відсутній або перевищує 1 ГБ.");
        await _transferGate.WaitAsync(ct);
        try
        {
            await _writeGate.WaitAsync(ct);
            try
            {
                await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
                input.Position = 0;
                _replyWaiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await WriteJsonAsync(stream, new { type = "incomingFile", name = file.Name, size = file.Length, sha256 = hash }, ct);
                string ready = await _replyWaiter.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                using (var response = JsonDocument.Parse(ready))
                    if (response.RootElement.GetProperty("type").GetString() != "ready") throw new IOException("Телефон не прийняв файл.");
                _replyWaiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await input.CopyToAsync(stream, 128 * 1024, ct);
                await stream.FlushAsync(ct);
                string complete = await _replyWaiter.Task.WaitAsync(TimeSpan.FromMinutes(5), ct);
                using var result = JsonDocument.Parse(complete);
                if (result.RootElement.GetProperty("type").GetString() != "complete") throw new IOException("Передача не завершилася.");
            }
            finally { _replyWaiter = null; _writeGate.Release(); }
        }
        finally { _transferGate.Release(); }
    }

    public async Task SendClipboardAsync(string text, CancellationToken ct = default)
    {
        var stream = _activeStream ?? throw new InvalidOperationException("Телефон не підключений.");
        await _writeGate.WaitAsync(ct);
        try { await WriteJsonAsync(stream, new { type = "clipboard", text }, ct); }
        finally { _writeGate.Release(); }
    }

    public async Task RingPhoneAsync(CancellationToken ct = default)
    {
        var stream = _activeStream ?? throw new InvalidOperationException("Телефон не підключений.");
        await _writeGate.WaitAsync(ct);
        try { await WriteJsonAsync(stream, new { type = "ring" }, ct); }
        finally { _writeGate.Release(); }
    }

    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        while (buffer.Length < 16 * 1024)
        {
            byte[] one = new byte[1];
            int read = await stream.ReadAsync(one, ct);
            if (read == 0) throw new EndOfStreamException();
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.ToArray()).TrimEnd('\r');
            buffer.WriteByte(one[0]);
        }
        throw new InvalidDataException("Protocol line too long");
    }

    private static async Task WriteJsonAsync(Stream stream, object value, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\n");
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        if (_acceptLoop != null) { try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        _certificate.Dispose();
        _transferGate.Dispose();
        _writeGate.Dispose();
        _stop.Dispose();
    }
}
