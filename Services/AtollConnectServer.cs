using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>Local-network pairing host for the Atoll Connect Android companion.</summary>
public sealed class AtollConnectServer : IAsyncDisposable
{
    public const int Port = 47831;
    private readonly TcpListener _listener = new(IPAddress.Any, Port);
    private readonly X509Certificate2 _certificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();
    private Task? _acceptLoop;
    private string _pairingCode = NewPairingCode();
    private int _started, _stopping;

    public AtollConnectServer() => _certificate = CreateCertificate();
    public Func<string, Task<bool>>? ConfirmPairingAsync { get; set; }
    public event Action<string>? DeviceConnected;
    public event Action<string>? DeviceDisconnected;
    public event Action? PairingCodeChanged;
    public string PairingCode => Volatile.Read(ref _pairingCode);
    public string CertificateFingerprint => Convert.ToHexString(SHA256.HashData(_certificate.RawData));

    public IReadOnlyList<string> LocalAddresses
    {
        get
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                !IPAddress.IsLoopback(a.Address) &&
                                !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    .Select(a => a.Address.ToString())
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            catch { return []; }
        }
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        try { _listener.Start(4); _acceptLoop = AcceptLoopAsync(_stop.Token); }
        catch { Interlocked.Exchange(ref _started, 0); throw; }
    }

    public string CreatePairingUri(string host) =>
        $"atollconnect://pair?host={Uri.EscapeDataString(host)}&port={Port}&code={PairingCode}&fp={CertificateFingerprint}";

    public void RotatePairingCode()
    {
        Interlocked.Exchange(ref _pairingCode, NewPairingCode());
        try { PairingCodeChanged?.Invoke(); } catch { }
    }

    private static string NewPairingCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Atoll Connect", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        using var temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        return new X509Certificate2(temporary.Export(X509ContentType.Pfx));
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }
            client.NoDelay = true;
            _clients.TryAdd(client, 0);
            _ = HandleClientAsync(client, token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        string deviceName = "Android";
        bool connected = false;
        try
        {
            using (client)
            using (var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false))
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, token).ConfigureAwait(false);

                using var reader = new StreamReader(ssl, new UTF8Encoding(false), false, 1024, leaveOpen: true);
                using var writer = new StreamWriter(ssl, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                var firstLine = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(firstLine) || firstLine.Length > 4096) return;

                using var request = JsonDocument.Parse(firstLine);
                var root = request.RootElement;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "pair")
                {
                    await SendAsync(writer, new { type = "error", message = "pair_required" }).ConfigureAwait(false);
                    return;
                }

                var suppliedCode = root.TryGetProperty("code", out var codeNode) ? codeNode.GetString() ?? "" : "";
                if (!FixedTimeCodeEquals(suppliedCode, PairingCode))
                {
                    await SendAsync(writer, new { type = "denied", reason = "invalid_code" }).ConfigureAwait(false);
                    return;
                }

                deviceName = root.TryGetProperty("deviceName", out var nameNode) ? CleanDeviceName(nameNode.GetString()) : "Android";
                var confirm = ConfirmPairingAsync;
                if (confirm == null)
                {
                    await SendAsync(writer, new { type = "denied", reason = "approval_unavailable" }).ConfigureAwait(false);
                    return;
                }

                bool approved;
                try { approved = await confirm(deviceName).WaitAsync(TimeSpan.FromSeconds(45), token).ConfigureAwait(false); }
                catch (TimeoutException) { approved = false; }
                if (!approved || token.IsCancellationRequested)
                {
                    await SendAsync(writer, new { type = "denied", reason = "not_approved" }).ConfigureAwait(false);
                    return;
                }

                var sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                await SendAsync(writer, new { type = "paired", token = sessionToken }).ConfigureAwait(false);
                connected = true;
                try { DeviceConnected?.Invoke(deviceName); } catch { }
                RotatePairingCode();

                while (!token.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    if (line == null || line.Length > 4096) break;
                    using var message = JsonDocument.Parse(line);
                    var body = message.RootElement;
                    var messageType = body.TryGetProperty("type", out var kind) ? kind.GetString() : null;
                    if (messageType == "disconnect") break;
                    var suppliedToken = body.TryGetProperty("token", out var tokenNode) ? tokenNode.GetString() ?? "" : "";
                    if (messageType == "ping" && FixedTimeTokenEquals(suppliedToken, sessionToken))
                        await SendAsync(writer, new { type = "pong" }).ConfigureAwait(false);
                    else
                        await SendAsync(writer, new { type = "error", message = "unsupported_or_unauthorized" }).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (AuthenticationException) { }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
        finally
        {
            _clients.TryRemove(client, out _);
            try { client.Close(); } catch { }
            if (connected) { try { DeviceDisconnected?.Invoke(deviceName); } catch { } }
        }
    }

    private static string CleanDeviceName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Android";
        var clean = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? "Android" : clean[..Math.Min(clean.Length, 48)];
    }

    private static bool FixedTimeCodeEquals(string supplied, string expected) =>
        supplied.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(supplied), Encoding.ASCII.GetBytes(expected));

    private static bool FixedTimeTokenEquals(string supplied, string expected)
    {
        try
        {
            var a = Convert.FromHexString(supplied);
            var b = Convert.FromHexString(expected);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch (FormatException) { return false; }
    }

    private static Task SendAsync(StreamWriter writer, object value) =>
        writer.WriteLineAsync(JsonSerializer.Serialize(value));

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
        foreach (var client in _clients.Keys) { try { client.Close(); } catch { } }
        if (_acceptLoop != null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }
        _certificate.Dispose();
        _stop.Dispose();
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}