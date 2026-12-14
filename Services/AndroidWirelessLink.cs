using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

/// <summary>Runs the official tools from a folder the user selects. No downloader or background connection.</summary>
internal sealed class AndroidWirelessLink
{
    internal sealed record Device(string Serial, string Description)
    {
        public override string ToString() => Description.Length == 0 ? Serial : Description + " · " + Serial;
    }

    private readonly string _folder;
    private string Adb => Path.Combine(_folder, "adb.exe");
    private string Scrcpy => Path.Combine(_folder, "scrcpy.exe");

    public AndroidWirelessLink(string folder)
    {
        _folder = Path.GetFullPath(folder);
        if (!File.Exists(Adb) || !File.Exists(Scrcpy))
            throw new FileNotFoundException(L.T("В папке должны быть scrcpy.exe и adb.exe."));
    }

    public static (string Service, string Secret, string Payload) NewQr()
    {
        string service = "studio-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5));
        string secret = string.Concat(Enumerable.Range(0, 10).Select(_ => (char)('0' + RandomNumberGenerator.GetInt32(10))));
        return (service, secret, $"WIFI:T:ADB;S:{service};P:{secret};;");
    }

    internal static string? PairingEndpoint(string text, string service)
    {
        foreach (var line in text.Split('\n'))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 3 || !fields[0].TrimEnd('.').Equals(service, StringComparison.Ordinal)
                || fields[1].TrimEnd('.') != "_adb-tls-pairing._tcp") continue;
            if (IPEndPoint.TryParse(fields[2], out var endpoint) && endpoint.Port > 0) return endpoint.ToString();
        }
        return null;
    }

    public async Task PairAsync(string service, string secret, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            while (true)
            {
                var text = await RunAsync(["mdns", "services"], limit.Token).ConfigureAwait(false);
                if (PairingEndpoint(text, service) is { } endpoint)
                {
                    var result = await RunAsync(["pair", endpoint], limit.Token, secret).ConfigureAwait(false);
                    if (!result.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
                        throw new IOException(L.T("Android не подтвердил сопряжение."));
                    return;
                }
                await Task.Delay(700, limit.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(L.T("Время QR-кода истекло. Проверьте Wi-Fi и попробуйте снова."));
        }
    }

    internal static IReadOnlyList<Device> ParseDevices(string text) =>
        text.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields.Length >= 2 && fields[1] == "device"
                && fields[0].Length <= 255 && Regex.IsMatch(fields[0], @"^[a-zA-Z0-9_.:\[\]%-]+$") && !fields[0].StartsWith('-'))
            .Select(fields => new Device(fields[0], fields.Skip(2).FirstOrDefault(f => f.StartsWith("model:", StringComparison.Ordinal))?[6..]
                .Replace('_', ' ') ?? "")).ToArray();

    public async Task<IReadOnlyList<Device>> DevicesAsync(CancellationToken token) =>
        ParseDevices(await RunAsync(["devices", "-l"], token).ConfigureAwait(false));

    public void Mirror(Device device)
    {
        var info = new ProcessStartInfo(Scrcpy) { UseShellExecute = false, WorkingDirectory = _folder };
        info.Environment["ADB"] = Adb;
        info.ArgumentList.Add("--serial");
        info.ArgumentList.Add(device.Serial);
        using var process = Process.Start(info) ?? throw new IOException(L.T("Не удалось запустить scrcpy."));
    }

    public async Task<string> SendAsync(Device device, string file, CancellationToken token)
    {
        string input = Path.GetFullPath(file);
        string remote = "/sdcard/Download/Atoll-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)) + "-" + Path.GetFileName(input);
        await RunAsync(["-s", device.Serial, "push", input, remote], token, seconds: 900).ConfigureAwait(false);
        return remote;
    }

    internal static bool IsDownloadName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && name is not ("." or "..")
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith(' ') && !name.EndsWith('.');

    public async Task ReceiveAsync(Device device, string name, string destination, CancellationToken token)
    {
        if (!IsDownloadName(name)) throw new ArgumentException(L.T("Введите имя файла в папке Downloads телефона."));
        string full = Path.GetFullPath(destination);
        if (Path.Exists(full)) throw new IOException(L.T("Файл назначения уже существует."));
        var temp = Path.Combine(Path.GetDirectoryName(full)!, ".atoll-" + Guid.NewGuid().ToString("N") + ".tmp");
        using (new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        bool moved = false;
        try
        {
            await RunAsync(["-s", device.Serial, "pull", "/sdcard/Download/" + name, temp], token, seconds: 900).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, full);
            moved = true;
        }
        finally
        {
            if (!moved)
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("android pull cleanup: " + ex.Message); }
        }
    }

    private async Task<string> RunAsync(string[] args, CancellationToken token, string? input = null, int seconds = 20)
    {
        token.ThrowIfCancellationRequested();
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(seconds));
        var info = new ProcessStartInfo(Adb)
        {
            WorkingDirectory = _folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input != null,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException(L.T("Не удалось запустить ADB."));
        var result = process.StandardOutput.ReadToEndAsync(time.Token);
        var errors = process.StandardError.ReadToEndAsync(time.Token);
        try
        {
            if (input != null)
            {
                await process.StandardInput.WriteLineAsync(input.AsMemory(), time.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(time.Token).ConfigureAwait(false);
            string text = await result.ConfigureAwait(false);
            string error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException(input != null ? L.T("Android не подтвердил сопряжение.")
                    : (string.IsNullOrWhiteSpace(error) ? L.T("ADB не выполнил команду.") : error.Trim()));
            return text;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(L.T("Команда ADB не ответила вовремя."));
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            try { await Task.WhenAll(result, errors).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        }
    }
}
