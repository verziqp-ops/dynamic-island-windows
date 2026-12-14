using System.IO;
using System.Windows;
using DynamicIsland.Services;
using DynamicIsland.Views;

namespace DynamicIsland;

public partial class MainWindow
{
    private AndroidWirelessWindow? _androidWindow;
    private DesktopDock? _desktopDock;
    private IReadOnlyList<DesktopWindowLayout.Move> _lastDesktopLayout = [];
    private bool _desktopLayoutBusy;
    private System.Windows.Media.Color? _desktopWallpaperColor;

    private string DesktopAccentHex
    {
        get
        {
            if (!Settings.Safe && _settings.DesktopWallpaperAccent && _desktopWallpaperColor is { } color)
            {
                int min = Math.Min(color.R, Math.Min(color.G, color.B));
                int max = Math.Max(color.R, Math.Max(color.G, color.B));
                if (max - min >= 21) return AccentFrom(color).ToString();
            }
            return _settings.AccentColor;
        }
    }

    private void RefreshWallpaperAccent()
    {
        var previous = _desktopWallpaperColor;
        var primary = _settings.DesktopWallpaperAccent && !_wallpaper.LiveWallpaper && !Settings.Safe
            ? _wallpaper.Monitors.FirstOrDefault(m => m.BoundsPx.Left == 0 && m.BoundsPx.Top == 0)
            : null;
        _desktopWallpaperColor = primary is null ? null : _wallpaper.AverageBehind(primary.BoundsPx);
        if (previous != _desktopWallpaperColor) ApplyTheme();
    }

    private void InitDesktopCustomization()
    {
        DesktopDockEnabled.IsChecked = _settings.DesktopDockEnabled;
        DesktopDockAtTop.IsChecked = _settings.DesktopDockAtTop;
        DesktopDockEnabled.Click += (_, _) => UpdateDesktopDockPreferences();
        DesktopDockAtTop.Click += (_, _) => UpdateDesktopDockPreferences();
        DesktopDockSize.Value = Math.Clamp(_settings.DesktopDockIconSize, 18, 40);
        DesktopDockOpacity.Value = Math.Clamp(_settings.DesktopDockOpacity, 45, 100);
        DesktopWindowGap.Value = Math.Clamp(_settings.DesktopWindowGap, 0, 48);
        DesktopWallpaperAccent.IsChecked = _settings.DesktopWallpaperAccent;
        DesktopWallpaperAccent.Click += (_, _) =>
        {
            _settings.DesktopWallpaperAccent = DesktopWallpaperAccent.IsChecked == true;
            _settings.SaveSoon();
            RefreshWallpaperAccent();
        };
        _wallpaper.Changed += RefreshWallpaperAccent;
        DesktopDockSize.ValueChanged += (_, _) =>
        {
            _settings.DesktopDockIconSize = (int)DesktopDockSize.Value;
            _desktopDock?.ApplyAppearance(_settings.DesktopDockIconSize, _settings.DesktopDockOpacity);
            _settings.SaveSoon();
        };
        DesktopDockOpacity.ValueChanged += (_, _) =>
        {
            _settings.DesktopDockOpacity = (int)DesktopDockOpacity.Value;
            _desktopDock?.ApplyAppearance(_settings.DesktopDockIconSize, _settings.DesktopDockOpacity);
            _settings.SaveSoon();
        };
        DesktopWindowGap.ValueChanged += (_, _) =>
        {
            _settings.DesktopWindowGap = (int)DesktopWindowGap.Value;
            _settings.SaveSoon();
        };
        DesktopTileGrid.IsEnabled = DesktopTileColumns.IsEnabled = !Settings.Safe && !App.TestRun;
        InitVideoWallpaper();
        RefreshDesktopDock();
    }

    private void UpdateDesktopDockPreferences(bool save = true)
    {
        _settings.DesktopDockEnabled = DesktopDockEnabled.IsChecked == true;
        _settings.DesktopDockAtTop = DesktopDockAtTop.IsChecked == true;
        if (save) _settings.Save();
        RefreshDesktopDock();
    }

    private void RefreshDesktopDock()
    {
        if (_shutDown || Settings.Safe || App.TestRun || !_settings.DesktopDockEnabled)
        {
            _desktopDock?.Close();
            _desktopDock = null;
            return;
        }

        _desktopDock ??= new DesktopDock();
        _desktopDock.Update(_settings.DockApps.Select(path => (path,
            AppIndex.IsStoreApp(path) ? _apps.NameOf(path) ?? "App" : Path.GetFileNameWithoutExtension(path.TrimEnd('\\')))),
            _settings.DesktopDockAtTop, OpenDesktopCustomization);
        _desktopDock.ApplyAppearance(_settings.DesktopDockIconSize, _settings.DesktopDockOpacity);
        SyncDesktopDockVisibility();
    }

    private void SyncDesktopDockVisibility()
    {
        if (_desktopDock is not { } dock) return;
        if (_fullscreenFront && dock.IsVisible) dock.Hide();
        else if (!_fullscreenFront && !dock.IsVisible) dock.Show();
    }

    private void OpenDesktopCustomization()
    {
        OpenCustomizationWindow();
    }

    private async void DesktopTile_Click(object sender, RoutedEventArgs e) =>
        await RunDesktopLayoutAsync(undo: ReferenceEquals(sender, DesktopTileUndo), columns: ReferenceEquals(sender, DesktopTileColumns));

    private async Task RunDesktopLayoutAsync(bool undo, bool columns, bool notify = false)
    {
        if (_desktopLayoutBusy || Settings.Safe || App.TestRun) return;
        if (undo && _lastDesktopLayout.Count == 0)
        {
            if (notify) ShowToast("", L.T("Вернуть окна"), L.T("Нет раскладки для отмены."));
            return;
        }
        _desktopLayoutBusy = true;
        DesktopTileGrid.IsEnabled = DesktopTileColumns.IsEnabled = DesktopTileUndo.IsEnabled = false;
        try
        {
            var gap = (int)DesktopWindowGap.Value;
            var previous = _lastDesktopLayout;
            var result = await Task.Run(() => undo
                ? DesktopWindowLayout.UndoAsync(previous)
                : DesktopWindowLayout.TileAsync(columns, gap));
            if (undo) _lastDesktopLayout = [];
            else if (result.Moves.Count > 0) _lastDesktopLayout = result.Moves;
            DesktopLayoutStatus.Text = undo
                ? L.F("Восстановлено окон: {0} из {1}.", result.Moves.Count, result.Requested)
                : L.F("Окон в новой раскладке: {0}.", result.Moves.Count);
            if (notify) ShowToast("", L.T("Раскладка окон"), DesktopLayoutStatus.Text);
        }
        finally
        {
            _desktopLayoutBusy = false;
            DesktopTileGrid.IsEnabled = DesktopTileColumns.IsEnabled = true;
            DesktopTileUndo.IsEnabled = _lastDesktopLayout.Count > 0;
        }
    }

    private void AndroidWireless_Click(object sender, RoutedEventArgs e)
    {
        if (Settings.Safe || App.TestRun) return;
        SetMode(Mode.Compact);
        if (_androidWindow is { } existing) { existing.Activate(); return; }
        _androidWindow = new AndroidWirelessWindow(_settings);
        _androidWindow.Closed += (_, _) => _androidWindow = null;
        _androidWindow.Show();
    }

    private void DesktopRename_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog() == true) new BatchRenameWindow(picker.FileNames) { Owner = this }.ShowDialog();
    }

    private void DesktopProfiles_Click(object sender, RoutedEventArgs e) => EnterAtelier("outfits");

    private void DesktopPickWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (Settings.Safe || Settings.ReadOnly) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Filter = L.T("Изображения") + "|*.jpg;*.jpeg;*.png;*.bmp",
            CheckFileExists = true,
        };
        if (picker.ShowDialog() != true) return;
        DesktopWallpaperStatus.Text = ChangeDesktopWallpaper(picker.FileName);
    }

    private void DesktopRestoreWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (Settings.Safe || Settings.ReadOnly) return;
        DesktopWallpaperStatus.Text = ChangeDesktopWallpaper(null);
    }

    private string ChangeDesktopWallpaper(string? path)
    {
        try
        {
            if (path != null)
            {
                WallpaperService.SetPrimaryWallpaper(path, _settings);
                StopVideoWallpaper(forget: true);
            }
            else if (!WallpaperService.RestorePrimaryWallpaper(_settings))
                return L.T("Нет обоев Atoll, которые можно восстановить.");
            return L.T("Обои рабочего стола обновлены.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Write("desktop wallpaper: " + ex.Message);
            return L.T("Не удалось изменить обои. Проверьте настройки рабочего стола Windows.");
        }
    }
}
