using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicIsland.Services;
using ZXing;
using ZXing.QrCode;

namespace DynamicIsland.Views;

public partial class AndroidWirelessWindow : Window
{
    private readonly Settings _settings;
    private AndroidWirelessLink? _link;
    private CancellationTokenSource? _operation;
    private bool _closed;

    public AndroidWirelessWindow(Settings settings)
    {
        _settings = settings;
        InitializeComponent();
        L.TranslateTree(this);
        if (settings.AndroidToolsFolder.Length > 0)
            TryUseFolder(settings.AndroidToolsFolder);
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); };
        UpdateButtons();
    }

    private bool TryUseFolder(string folder)
    {
        try
        {
            _link = new AndroidWirelessLink(folder);
            ToolsPath.Text = folder;
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Status.Text = ex.Message;
            return false;
        }
    }

    private void ChooseTools_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "scrcpy.exe|scrcpy.exe", CheckFileExists = true };
        if (picker.ShowDialog(this) != true || !TryUseFolder(Path.GetDirectoryName(picker.FileName)!)) return;
        _settings.AndroidToolsFolder = Path.GetDirectoryName(picker.FileName)!;
        _settings.SaveSoon();
        Devices.ItemsSource = null;
        Status.Text = "";
        UpdateButtons();
    }

    private async void Pair_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not { } link) return;
        await RunAsync(async token =>
        {
            var (service, secret, payload) = AndroidWirelessLink.NewQr();
            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new QrCodeEncodingOptions { Width = 220, Height = 220, Margin = 4 },
            };
            var pixels = writer.Write(payload);
            QrImage.Source = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96,
                PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
            QrCard.Visibility = Visibility.Visible;
            Status.Text = L.T("В настройках Android выберите «Сопряжение устройства с помощью QR-кода» и отсканируйте этот код.");
            await link.PairAsync(service, secret, token);
            await Task.Delay(800, token);
            await RefreshDevicesAsync(link, token);
            if (!_closed) Status.Text = L.T("Сопряжение подтверждено. Выберите устройство из списка.");
        });
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not { } link) return;
        await RunAsync(async token =>
        {
            await RefreshDevicesAsync(link, token);
            if (!_closed) Status.Text = Devices.Items.Count == 0
                ? L.T("Подключённые устройства не найдены.") : L.T("Выберите устройство из списка.");
        });
    }

    private async Task RefreshDevicesAsync(AndroidWirelessLink link, CancellationToken token)
    {
        var serial = (Devices.SelectedItem as AndroidWirelessLink.Device)?.Serial;
        var list = await link.DevicesAsync(token);
        if (_closed) return;
        Devices.ItemsSource = list;
        Devices.SelectedItem = list.FirstOrDefault(d => d.Serial == serial);
    }

    private async void Mirror_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not { } link || Devices.SelectedItem is not AndroidWirelessLink.Device device) return;
        await RunAsync(_ =>
        {
            link.Mirror(device);
            Status.Text = L.T("Экран и управление откроются в окне scrcpy.");
            return Task.CompletedTask;
        });
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not { } link || Devices.SelectedItem is not AndroidWirelessLink.Device device) return;
        var picker = new Microsoft.Win32.OpenFileDialog { CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        await RunAsync(async token =>
        {
            Status.Text = L.T("Файл передаётся…");
            var path = await link.SendAsync(device, picker.FileName, token);
            if (!_closed) Status.Text = L.F("Сохранено на телефоне: {0}", path);
        });
    }

    private async void Receive_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not { } link || Devices.SelectedItem is not AndroidWirelessLink.Device device) return;
        var name = RemoteName.Text.Trim();
        if (!AndroidWirelessLink.IsDownloadName(name))
        {
            Status.Text = L.T("Введите имя файла в папке Downloads телефона.");
            return;
        }
        var picker = new Microsoft.Win32.SaveFileDialog { FileName = name, AddExtension = false, OverwritePrompt = false };
        if (picker.ShowDialog(this) != true) return;
        await RunAsync(async token =>
        {
            Status.Text = L.T("Файл передаётся…");
            await link.ReceiveAsync(device, name, picker.FileName, token);
            if (!_closed) Status.Text = L.F("Сохранено на ПК: {0}", picker.FileName);
        });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private void DeviceChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private async Task RunAsync(Func<CancellationToken, Task> run)
    {
        if (_operation != null) return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        UpdateButtons();
        try { await run(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_closed) Status.Text = L.T("Операция отменена.");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or TimeoutException or ArgumentException or UnauthorizedAccessException)
        {
            if (!_closed) Status.Text = ex.Message;
        }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                QrImage.Source = null;
                QrCard.Visibility = Visibility.Collapsed;
                UpdateButtons();
            }
        }
    }

    private void UpdateButtons()
    {
        if (ChooseTools == null || ReceiveButton == null) return;
        bool busy = _operation != null;
        ChooseTools.IsEnabled = !busy;
        PairButton.IsEnabled = RefreshButton.IsEnabled = Devices.IsEnabled = !busy && _link != null;
        CancelButton.IsEnabled = busy;
        MirrorButton.IsEnabled = SendButton.IsEnabled = ReceiveButton.IsEnabled = !busy && Devices.SelectedItem != null;
    }
}
