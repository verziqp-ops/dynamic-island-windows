using System.Windows;

namespace DynamicIsland;

public partial class MainWindow
{
    private Views.ConnectWindow? _connectWindow;
    private void OpenConnect_Click(object sender, RoutedEventArgs e) => OpenConnect();

    private void OpenConnect()
    {
        if (_connectWindow is { IsVisible: true })
        {
            if (_connectWindow.WindowState == WindowState.Minimized)
                _connectWindow.WindowState = WindowState.Normal;
            _connectWindow.Activate();
            return;
        }

        var window = new Views.ConnectWindow { Owner = this };
        _connectWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_connectWindow, window)) _connectWindow = null;
        };
        window.Show();
    }

    private void StopGlassLoop()
    {
        PauseFrost();
        _frostWake.Set();
        if (_frostLoop is { IsAlive: true }) _frostLoop.Join(100);
    }
}