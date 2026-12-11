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
    private AtollConnectWebHost? _host;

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
            _host = new AtollConnectWebHost();
            _host.PairingRequested += AskToPairAsync;
            _host.StatusChanged += message => Dispatcher.BeginInvoke(() => StatusText.Text = message);
            _host.FileReceived += path => Dispatcher.BeginInvoke(() =>
                TransferText.Text = "Отримано файл: " + System.IO.Path.GetFileName(path));
            _host.ClipboardReceived += text => Dispatcher.BeginInvoke(() =>
            {
                if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
                TransferText.Text = "Отримано текст із буфера обміну телефона.";
            });
            _host.Start();

            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new EncodingOptions { Width = 420, Height = 420, Margin = 1 }
            };
            var pixels = writer.Write(_host.PairingUrl);
            var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
            bitmap.Freeze();
            PairQr.Source = bitmap;

            NetworkText.Text = "Локальна мережа · браузер · порт 47832";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не вдалося запустити Atoll Connect: " + ex.Message;
        }
    }

    private async Task<bool> AskToPairAsync(string deviceName)
    {
        var result = await Dispatcher.InvokeAsync(() =>
            MessageBox.Show(this, $"Дозволити підключення пристрою «{deviceName}»?\n\nПісля підтвердження він зможе надсилати файли та текст на цей ПК.",
                "Atoll Connect — підтвердження", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No));
        if (result == MessageBoxResult.Yes)
        {
            DeviceText.Text = deviceName + " · підключено";
            return true;
        }
        return false;
    }



    private async void DisconnectPhone_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        await _host.DisconnectPhoneAsync();
        DeviceText.Text = "Телефон від’єднано";
        StatusText.Text = "Сеанс завершено.";
    }

    private async void SendFileToPhone_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null || !_host.IsConnected) { StatusText.Text = "Спочатку підключи телефон."; return; }
        var dialog = new OpenFileDialog { Title = "Вибрати файл для телефона", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await _host.SendFileToPhoneAsync(dialog.FileName);
            TransferText.Text = "Файл надіслано: " + System.IO.Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex) { StatusText.Text = "Не вдалося надіслати файл: " + ex.Message; }
    }

    private async void SendClipboardToPhone_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null || !_host.IsConnected) { StatusText.Text = "Спочатку підключи телефон."; return; }
        try
        {
            var value = Clipboard.GetText();
            await _host.SendClipboardToPhoneAsync(value);
            TransferText.Text = "Текст надіслано на телефон.";
        }
        catch (Exception ex) { StatusText.Text = "Не вдалося надіслати текст: " + ex.Message; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void OnClosed(object? sender, EventArgs e)
    {
        if (_host != null) await _host.DisposeAsync();
    }
}