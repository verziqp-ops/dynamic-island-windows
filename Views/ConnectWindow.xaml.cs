using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ZXing;
using ZXing.Common;
using DynamicIsland.Services;

namespace DynamicIsland.Views;

public partial class ConnectWindow : Window
{
    private AtollConnectHost? _host;

    public ConnectWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _host = new AtollConnectHost();
            _host.PairingRequested += AskToPairAsync;
            _host.StatusChanged += message => Dispatcher.BeginInvoke(() => StatusText.Text = message);
            _host.FileReceived += path => Dispatcher.BeginInvoke(() =>
            {
                TransferText.Text = "Отримано: " + System.IO.Path.GetFileName(path);
            });
            _host.ClipboardReceived += text => Dispatcher.BeginInvoke(() =>
            {
                if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
                TransferText.Text = "Буфер обміну отримано з телефона.";
            });
            _host.NotificationReceived += message => Dispatcher.BeginInvoke(() => TransferText.Text = "Сповіщення: " + message);
            _host.DeviceStatusChanged += message => Dispatcher.BeginInvoke(() => StatusText.Text = message);
            _host.Start();

            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new EncodingOptions { Width = 420, Height = 420, Margin = 1 }
            };
            var pixels = writer.Write(_host.PairingPayload);
            var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
            bitmap.Freeze();
            PairQr.Source = bitmap;

            NetworkText.Text = "Порт 47831 · TLS 1.2/1.3 · SHA-256 pinning";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не вдалося запустити Atoll Connect: " + ex.Message;
        }
    }

    private async Task<bool> AskToPairAsync(string deviceName)
    {
        var result = await Dispatcher.InvokeAsync(() =>
            MessageBox.Show(this, $"Дозволити підключення пристрою «{deviceName}»?\n\nПісля підтвердження він зможе надсилати файли на цей ПК.",
                "Atoll Connect — підтвердження", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No));
        if (result == MessageBoxResult.Yes)
        {
            DeviceText.Text = deviceName + " · підключено";
            return true;
        }
        return false;
    }

    private async void SendFile_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        var dialog = new OpenFileDialog { Title = "Вибрати файл для телефона", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            StatusText.Text = "Передавання файлу на телефон…";
            await _host.SendFileAsync(dialog.FileName);
            TransferText.Text = "Надіслано: " + System.IO.Path.GetFileName(dialog.FileName);
            StatusText.Text = "Передавання завершено.";
        }
        catch (Exception ex) { StatusText.Text = "Не вдалося надіслати файл: " + ex.Message; }
    }

    private async void SendClipboard_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null || !Clipboard.ContainsText()) return;
        try { await _host.SendClipboardAsync(Clipboard.GetText()); StatusText.Text = "Буфер обміну надіслано."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void RingPhone_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        try { await _host.RingPhoneAsync(); StatusText.Text = "Команду пошуку телефона надіслано."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void OnClosed(object? sender, EventArgs e)
    {
        if (_host != null) await _host.DisposeAsync();
    }
}
