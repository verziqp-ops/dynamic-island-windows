using System.IO;
using System.Windows;
using DynamicIsland.Services;
using DynamicIsland.Views;

namespace DynamicIsland;

public partial class MainWindow
{
    private DesktopDock? _desktopDock;

    private void InitDesktopCustomization()
    {
        DesktopDockEnabled.IsChecked = _settings.DesktopDockEnabled;
        DesktopDockAtTop.IsChecked = _settings.DesktopDockAtTop;
        DesktopDockEnabled.Click += (_, _) => UpdateDesktopDockPreferences();
        DesktopDockAtTop.Click += (_, _) => UpdateDesktopDockPreferences();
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
        OpenTab(TabSettings);
        ShowSettingsPageOf(DesktopDockEnabled);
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
                WallpaperService.SetPrimaryWallpaper(path, _settings);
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
