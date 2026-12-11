using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicIsland.Services;
using ZXing;
using ZXing.Common;

namespace DynamicIsland.Views;

public partial class ConnectWindow : Window
{
    private readonly AtollConnectServer _server = new();
    private TaskCompletionSource<bool>? _pendingApproval;
    private readonly List<string> _connectedDevices = [];
    private bool _serverStarted;

    public ConnectWindow()
    {
        InitializeComponent();
        _server.ConfirmPairingAsync = ConfirmPairingAsync;
        _server.DeviceConnected += OnDeviceConnected;
        _server.DeviceDisconnected += OnDeviceDisconnected;
        _server.PairingCodeChanged += OnPairingCodeChanged;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _server.Start();
            _serverStarted = true;
            RefreshPairingUi();
            StatusText.Text = "Сервер очікує підключення телефона";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не вдалося запустити Connect: " + ex.Message;
            QrFrame.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<bool> ConfirmPairingAsync(string deviceName)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            if (_pendingApproval != null) { decision.TrySetResult(false); return; }
            _pendingApproval = decision;
            IncomingDeviceText.Text = deviceName;
            IncomingPanel.Visibility = Visibility.Visible;
            StatusText.Text = "Підтверди підключення на цьому ПК";
        });

        try { return await decision.Task.WaitAsync(TimeSpan.FromSeconds(42)); }
        catch (TimeoutException) { return false; }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_pendingApproval, decision))
                {
                    _pendingApproval = null;
                    IncomingPanel.Visibility = Visibility.Collapsed;
                    if (_connectedDevices.Count == 0) StatusText.Text = "Сервер очікує підключення телефона";
                }
            });
        }
    }

    private void Approve_Click(object sender, RoutedEventArgs e)
    {
        _pendingApproval?.TrySetResult(true);
        IncomingPanel.Visibility = Visibility.Collapsed;
    }

    private void Reject_Click(object sender, RoutedEventArgs e)
    {
        _pendingApproval?.TrySetResult(false);
        IncomingPanel.Visibility = Visibility.Collapsed;
    }

    private void OnDeviceConnected(string name) => Dispatcher.BeginInvoke(() =>
    {
        _connectedDevices.Add(name);
        ConnectedText.Text = string.Join(", ", _connectedDevices);
        ConnectedPanel.Visibility = Visibility.Visible;
        StatusText.Text = "Телефон підключено";
    });

    private void OnDeviceDisconnected(string name) => Dispatcher.BeginInvoke(() =>
    {
        _connectedDevices.Remove(name);
        ConnectedText.Text = string.Join(", ", _connectedDevices);
        ConnectedPanel.Visibility = _connectedDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_connectedDevices.Count == 0) StatusText.Text = "Телефон відключено. QR-код залишається доступним.";
    });

    private void OnPairingCodeChanged() => Dispatcher.BeginInvoke(RefreshPairingUi);
    private void RefreshCode_Click(object sender, RoutedEventArgs e) { _server.RotatePairingCode(); RefreshPairingUi(); }

    private void RefreshPairingUi()
    {
        CodeText.Text = _server.PairingCode;
        var addresses = _server.LocalAddresses;
        AddressText.Text = addresses.Count == 0
            ? "Не знайдено активної Wi-Fi/LAN IPv4 адреси"
            : string.Join(Environment.NewLine, addresses);
        if (addresses.Count == 0)
        {
            PairingQr.Source = null;
            QrFrame.Visibility = Visibility.Collapsed;
            return;
        }
        QrFrame.Visibility = Visibility.Visible;
        PairingQr.Source = CreateQr(_server.CreatePairingUri(addresses[0]));
    }

    private static BitmapSource CreateQr(string value)
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = 260, Height = 260, Margin = 1 }
        };
        var pixels = writer.Write(value);
        var image = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
        image.Freeze();
        return image;
    }

    private void CopyAddress_Click(object sender, RoutedEventArgs e)
    {
        var address = _server.LocalAddresses.FirstOrDefault();
        if (address == null) return;
        try { Clipboard.SetText(address); StatusText.Text = "Адресу скопійовано: " + address; }
        catch { StatusText.Text = "Не вдалося скопіювати адресу"; }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        _pendingApproval?.TrySetResult(false);
        if (_serverStarted) await _server.StopAsync();
    }
}