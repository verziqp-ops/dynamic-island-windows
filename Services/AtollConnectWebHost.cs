using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>Browser-based Atoll Connect pairing. No Android installation is required.</summary>
public sealed class AtollConnectWebHost : IAsyncDisposable
{
    private const int Port = 47832;
    private readonly HttpListener _http = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private Task? _loop;
    private WebSocket? _activeSocket;
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public event Func<string, Task<bool>>? PairingRequested;
    public event Action<string>? StatusChanged;
    public event Action<string>? FileReceived;
    public event Action<string>? ClipboardReceived;
    public string PairingUrl { get; }
    public bool IsConnected => _activeSocket?.State == WebSocketState.Open;

    public async Task SendFileToPhoneAsync(string path, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (info.Length > 50L * 1024 * 1024) throw new InvalidDataException("Максимальний розмір файлу — 50 МБ.");
        var data = await File.ReadAllBytesAsync(path, ct);
        await SendToPhoneAsync(new { type = "fileFromPc", name = info.Name, data = Convert.ToBase64String(data) }, ct);
    }

    public async Task DisconnectPhoneAsync(CancellationToken ct = default)
    {
        var socket = _activeSocket;
        if (socket?.State == WebSocketState.Open)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Disconnected by PC", ct); } catch { }
        }
    }

    public Task SendClipboardToPhoneAsync(string value, CancellationToken ct = default) =>
        SendToPhoneAsync(new { type = "clipboardFromPc", text = value }, ct);

    private async Task SendToPhoneAsync(object payload, CancellationToken ct)
    {
        var socket = _activeSocket;
        if (socket?.State != WebSocketState.Open) throw new InvalidOperationException("Телефон не підключений.");
        await _sendGate.WaitAsync(ct);
        try { await SendAsync(socket, payload, ct); }
        finally { _sendGate.Release(); }
    }

    public AtollConnectWebHost()
    {
        var ips = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Select(a => a.Address.ToString()).Distinct().ToArray();
        if (ips.Length == 0) ips = new[] { "127.0.0.1" };
        PairingUrl = $"http://{ips[0]}:{Port}/?token={_token}";
        _http.Prefixes.Add($"http://+:{Port}/");
    }

    public void Start()
    {
        _http.Start();
        _loop = ListenAsync(_stop.Token);
        StatusChanged?.Invoke("Очікування підключення з браузера в тій самій Wi-Fi мережі.");
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _http.GetContextAsync().WaitAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) { break; }
            _ = HandleAsync(context, ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        if (context.Request.IsWebSocketRequest && context.Request.Url?.AbsolutePath == "/ws")
        {
            await HandleSocketAsync(context, ct);
            return;
        }

        if (context.Request.Url?.AbsolutePath != "/" ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(context.Request.QueryString["token"] ?? ""),
                Encoding.UTF8.GetBytes(_token)))
        {
            context.Response.StatusCode = 403;
            context.Response.Close();
            return;
        }

        byte[] page = Encoding.UTF8.GetBytes(Page);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = page.Length;
        context.Response.Headers["Cache-Control"] = "no-store";
        await context.Response.OutputStream.WriteAsync(page, ct);
        context.Response.Close();
    }

    private async Task HandleSocketAsync(HttpListenerContext context, CancellationToken ct)
    {
        WebSocket socket;
        try { socket = (await context.AcceptWebSocketAsync(null)).WebSocket; }
        catch { context.Response.Abort(); return; }
        using (socket)
        {
            try
            {
                var hello = await ReceiveTextAsync(socket, ct);
                using var doc = JsonDocument.Parse(hello);
                if (doc.RootElement.GetProperty("type").GetString() != "pair" ||
                    doc.RootElement.GetProperty("token").GetString() != _token)
                {
                    await SendAsync(socket, new { type = "error", message = "QR-код недійсний або застарів." }, ct);
                    return;
                }

                string device = doc.RootElement.TryGetProperty("device", out var d) ? d.GetString() ?? "Телефон" : "Телефон";
                bool accepted = PairingRequested != null && await PairingRequested.Invoke(device);
                if (!accepted)
                {
                    await SendAsync(socket, new { type = "rejected" }, ct);
                    return;
                }

                await SendAsync(socket, new { type = "paired" }, ct);
                _activeSocket = socket;
                StatusChanged?.Invoke($"Підключено через браузер: {device}");
                while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var message = await ReceiveTextAsync(socket, ct);
                    using var item = JsonDocument.Parse(message);
                    var root = item.RootElement;
                    switch (root.GetProperty("type").GetString())
                    {
                        case "file":
                            string name = Path.GetFileName(root.GetProperty("name").GetString() ?? "file.bin");
                            byte[] data = Convert.FromBase64String(root.GetProperty("data").GetString() ?? "");
                            if (data.LongLength > 50L * 1024 * 1024) throw new InvalidDataException("Максимальний розмір файлу — 50 МБ.");
                            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Atoll Received");
                            Directory.CreateDirectory(folder);
                            string path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(name)}");
                            await File.WriteAllBytesAsync(path, data, ct);
                            FileReceived?.Invoke(path);
                            await SendAsync(socket, new { type = "fileDone", name }, ct);
                            break;
                        case "clipboard":
                            ClipboardReceived?.Invoke(root.GetProperty("text").GetString() ?? "");
                            await SendAsync(socket, new { type = "clipboardDone" }, ct);
                            break;
                        case "disconnect":
                            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Disconnected by phone", ct);
                            return;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            catch (Exception ex) { StatusChanged?.Invoke("Помилка браузерного з'єднання: " + ex.Message); }
            finally { if (ReferenceEquals(_activeSocket, socket)) _activeSocket = null; StatusChanged?.Invoke("Телефон від'єднався."); }
        }
    }

    private static async Task<string> ReceiveTextAsync(WebSocket socket, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[32 * 1024];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close) throw new WebSocketException("Closed");
            if (result.MessageType != WebSocketMessageType.Text || ms.Length + result.Count > 70L * 1024 * 1024)
                throw new InvalidDataException("Недопустиме повідомлення.");
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task SendAsync(WebSocket socket, object value, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    private const string Page = """
<!doctype html><html lang="uk"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="color-scheme" content="dark">
<title>Atoll Connect</title><style>
:root{color-scheme:dark;font-family:system-ui,-apple-system,Segoe UI,sans-serif;background:#101218;color:#f3f4f8}
*{box-sizing:border-box}body{margin:0;min-height:100vh;background:radial-gradient(ellipse at 50% -20%,#34384a 0,#171a23 45%,#101218 78%);padding:24px 16px}
main{max-width:480px;margin:5vh auto;background:rgba(31,34,45,.88);border:1px solid #414657;border-radius:26px;padding:24px;box-shadow:0 24px 70px #0008}
.brand{display:flex;align-items:center;gap:12px;margin-bottom:22px}.dot{width:38px;height:38px;border-radius:13px;background:linear-gradient(145deg,#ff6da9,#a65aff);box-shadow:0 0 24px #d45b9a55}
h1{font-size:21px;margin:0}p{color:#aeb4c3;line-height:1.5;font-size:14px}.pill{display:inline-flex;border:1px solid #484e60;background:#292e3c;padding:7px 11px;border-radius:99px;font-size:12px;color:#cbd0dc}
button,.pick{width:100%;border:0;border-radius:13px;padding:13px;background:#ed6da8;color:#17121a;font-weight:700;font-size:14px;margin-top:12px;cursor:pointer}
.pick{display:block;text-align:center;background:#343a4a;color:#f5f5f8}.muted{font-size:12px;color:#858da0}.hidden{display:none}input{display:none}
</style><main><div class="brand"><div class="dot"></div><div><h1>Atoll Connect</h1><div class="muted">З'єднання з комп'ютером</div></div></div>
<div class="pill" id="state">Підключення…</div><p id="hint">Зачекай, поки Atoll підтвердить з'єднання на комп'ютері.</p>
<section id="tools" class="hidden"><label class="pick" for="file">Надіслати файл на ПК</label><input id="file" type="file"><textarea id="text" placeholder="Введи текст для передавання на ПК" style="width:100%;min-height:84px;margin-top:12px;border:1px solid #484e60;border-radius:12px;background:#171b25;color:#f3f4f8;padding:12px;font:inherit"></textarea><button id="clip">Надіслати текст на ПК</button><button id="disconnect" style="background:#3b303b;color:#ffc0d8">Від’єднати телефон</button><p class="muted" id="result">Файли до 50 МБ. Обидва пристрої мають бути в одній Wi-Fi мережі.</p></section></main>
<script>
const token=new URLSearchParams(location.search).get('token');const state=document.querySelector('#state'),hint=document.querySelector('#hint'),tools=document.querySelector('#tools'),result=document.querySelector('#result');
const ws=new WebSocket('ws://'+location.host+'/ws');
ws.onopen=()=>ws.send(JSON.stringify({type:'pair',token,device:navigator.userAgent.includes('Android')?'Android':'Телефон'}));
ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.type==='paired'){state.textContent='Підключено';hint.textContent='Зв’язок активний. Можеш передавати файли та текст.';tools.classList.remove('hidden')}else if(m.type==='rejected'){state.textContent='Відхилено';hint.textContent='Підключення не підтверджено на комп’ютері.'}else if(m.type==='error'){state.textContent='Помилка';hint.textContent=m.message}else if(m.type==='fileDone')result.textContent='Файл передано: '+m.name;else if(m.type==='clipboardDone')result.textContent='Текст надіслано на ПК.';else if(m.type==='fileFromPc'){const raw=atob(m.data),bytes=new Uint8Array(raw.length);for(let i=0;i<raw.length;i++)bytes[i]=raw.charCodeAt(i);const a=document.createElement('a');a.href=URL.createObjectURL(new Blob([bytes]));a.download=m.name;a.click();URL.revokeObjectURL(a.href);result.textContent='Отримано файл із ПК: '+m.name}else if(m.type==='clipboardFromPc'){document.querySelector('#text').value=m.text;navigator.clipboard?.writeText(m.text).then(()=>result.textContent='Текст отримано з ПК.').catch(()=>result.textContent='Текст отримано з ПК; скопіюй його вручну за потреби.')}};
ws.onclose=()=>{state.textContent='Від’єднано';hint.textContent='Онови сторінку, щоб підключитися знову.'};
document.querySelector('#file').onchange=async e=>{const f=e.target.files[0];if(!f)return;if(f.size>50*1024*1024){result.textContent='Файл завеликий. Ліміт — 50 МБ.';return}result.textContent='Передавання…';const data=await new Promise((ok,no)=>{const r=new FileReader();r.onload=()=>ok(r.result.split(',')[1]);r.onerror=no;r.readAsDataURL(f)});ws.send(JSON.stringify({type:'file',name:f.name,data}))};
document.querySelector('#clip').onclick=async()=>{let text=document.querySelector('#text').value;if(!text){try{text=await navigator.clipboard.readText()}catch{}}if(!text){result.textContent='Введи текст у поле вище.';return}ws.send(JSON.stringify({type:'clipboard',text}));};document.querySelector('#disconnect').onclick=()=>{ws.send(JSON.stringify({type:'disconnect'}));ws.close();};
</script></html>
""";

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_http.IsListening) _http.Stop();
        if (_loop != null) { try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        _http.Close();
        _stop.Dispose();
    }
}