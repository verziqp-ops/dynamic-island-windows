using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>
/// LAN transport for Atoll Connect. Pairing is explicit and TLS is pinned by the companion app.
/// The listener is independent of the island's render/timer loop.
/// </summary>
public sealed class AtollConnectHost : IAsyncDisposable
{
    private const int Port = 47831;
    private const long MaxFileBytes = 1L * 1024 * 1024 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly string _pairingToken;
    private readonly string _receiveFolder;
    private Task? _acceptLoop;

    public event Func<string, Task<bool>>? PairingRequested;
    public event Action<string>? StatusChanged;
    public event Action<string>? FileReceived;

    public string PairingPayload { get; }
    public string ReceiveFolder => _receiveFolder;

    public AtollConnectHost()
    {
        _certificate = CreateCertificate();
        _pairingToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _listener = new TcpListener(IPAddress.Any, Port);
        _receiveFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Atoll Received");
        Directory.CreateDirectory(_receiveFolder);

        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Select(a => a.Address.ToString()).Distinct().ToArray();

        PairingPayload = JsonSerializer.Serialize(new
        {
            app = "AtollConnect",
            version = 1,
            addresses,
            port = Port,
            token = _pairingToken,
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

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(cancellationToken); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { StatusChanged?.Invoke("Помилка мережі: " + ex.Message); continue; }
            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        await using (var stream = new System.Net.Security.SslStream(client.GetStream(), false))
        {
            try
            {
                await stream.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, cancellationToken);

                var helloLine = await ReadLineAsync(stream, cancellationToken);
                using var hello = JsonDocument.Parse(helloLine);
                var root = hello.RootElement;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "pair" ||
                    !root.TryGetProperty("token", out var token) ||
                    !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token.GetString() ?? ""), Encoding.UTF8.GetBytes(_pairingToken)))
                {
                    await WriteJsonAsync(stream, new { type = "error", message = "Pairing token invalid or expired" }, cancellationToken);
                    return;
                }

                string deviceName = root.TryGetProperty("deviceName", out var name) ? name.GetString() ?? "Android" : "Android";
                bool approved = PairingRequested != null && await PairingRequested.Invoke(deviceName);
                if (!approved)
                {
                    await WriteJsonAsync(stream, new { type = "rejected" }, cancellationToken);
                    return;
                }

                string deviceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
                await WriteJsonAsync(stream, new { type = "paired", deviceId, capabilities = new[] { "file-receive" } }, cancellationToken);
                StatusChanged?.Invoke($"Підключено: {deviceName}");

                while (!cancellationToken.IsCancellationRequested && client.Connected)
                {
                    string line;
                    try { line = await ReadLineAsync(stream, cancellationToken); }
                    catch (EndOfStreamException) { break; }
                    using var message = JsonDocument.Parse(line);
                    var msg = message.RootElement;
                    string command = msg.TryGetProperty("type", out var commandType) ? commandType.GetString() ?? "" : "";
                    if (command == "file")
                        await ReceiveFileAsync(stream, msg, cancellationToken);
                    else if (command == "ping")
                        await WriteJsonAsync(stream, new { type = "pong", utc = DateTimeOffset.UtcNow }, cancellationToken);
                    else
                        await WriteJsonAsync(stream, new { type = "error", message = "Unsupported command" }, cancellationToken);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { StatusChanged?.Invoke("З'єднання завершено: " + ex.Message); }
        }
    }

    private async Task ReceiveFileAsync(Stream stream, JsonElement message, CancellationToken cancellationToken)
    {
        string name = message.TryGetProperty("name", out var n) ? Path.GetFileName(n.GetString() ?? "file.bin") : "file.bin";
        long size = message.TryGetProperty("size", out var s) ? s.GetInt64() : -1;
        string expectedHash = message.TryGetProperty("sha256", out var h) ? h.GetString() ?? "" : "";
        if (size < 0 || size > MaxFileBytes || expectedHash.Length != 64)
        {
            await WriteJsonAsync(stream, new { type = "error", message = "Invalid file metadata" }, cancellationToken);
            return;
        }

        string temp = Path.Combine(_receiveFolder, Guid.NewGuid().ToString("N") + ".part");
        string destination = Path.Combine(_receiveFolder, $"{Path.GetFileNameWithoutExtension(name)}-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(name)}");
        try
        {
            await WriteJsonAsync(stream, new { type = "ready" }, cancellationToken);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[128 * 1024];
                long remaining = size;
                while (remaining > 0)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
                    if (read == 0) throw new EndOfStreamException("File transfer ended early");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    hash.AppendData(buffer, 0, read);
                    remaining -= read;
                }
                await output.FlushAsync(cancellationToken);
            }

            string actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actualHash), Encoding.ASCII.GetBytes(expectedHash.ToUpperInvariant())))
                throw new InvalidDataException("SHA-256 mismatch");

            File.Move(temp, destination, false);
            FileReceived?.Invoke(destination);
            await WriteJsonAsync(stream, new { type = "complete", name, size, sha256 = actualHash }, cancellationToken);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        while (buffer.Length < 16 * 1024)
        {
            byte[] one = new byte[1];
            int read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0) throw new EndOfStreamException();
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.ToArray()).TrimEnd('\r');
            buffer.WriteByte(one[0]);
        }
        throw new InvalidDataException("Protocol line too long");
    }

    private static async Task WriteJsonAsync(Stream stream, object value, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\n");
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        if (_acceptLoop != null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        _certificate.Dispose();
        _stop.Dispose();
    }
}
