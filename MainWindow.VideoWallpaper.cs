using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DynamicIsland.Services;
using DynamicIsland.Views;
using Forms = System.Windows.Forms;

namespace DynamicIsland;

public partial class MainWindow
{
    private VideoWallpaperSurface? _videoWallpaper;
    private Native.RECT _videoWallpaperArea;
    private int _videoWallpaperGeneration;
    private bool _videoWallpaperPaused;
    private TaskCompletionSource<bool>? _videoWallpaperOpening;

    private void InitVideoWallpaper()
    {
        VideoWallpaperSound.IsChecked = _settings.VideoWallpaperSound;
        VideoWallpaperCrop.IsChecked = _settings.VideoWallpaperCrop;
        VideoWallpaperBattery.IsChecked = _settings.VideoWallpaperPauseOnBattery;
        bool available = !Settings.Safe && !App.TestRun;
        VideoWallpaperOpen.IsEnabled = available;
        VideoWallpaperStop.IsEnabled = available && !string.IsNullOrEmpty(_settings.VideoWallpaperPath);
        if (available && _settings.VideoWallpaperPath is { Length: > 0 } path)
            _ = Dispatcher.InvokeAsync(() => StartVideoWallpaperAsync(path), DispatcherPriority.ApplicationIdle);
    }

    private async void VideoWallpaperOpen_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Filter = L.T("Видео MP4") + "|*.mp4",
            CheckFileExists = true,
            Multiselect = true,
        };
        if (picker.ShowDialog() == true)
        {
            _settings.VideoWallpaperLibrary = picker.FileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _settings.SaveSoon();
            await StartVideoWallpaperAsync(picker.FileName);
        }
    }

    private async void VideoWallpaperNext_Click(object sender, RoutedEventArgs e)
    {
        var library = (_settings.VideoWallpaperLibrary ?? []).Where(File.Exists).ToList();
        if (library.Count == 0) { VideoWallpaperStatus.Text = "Спочатку виберіть одне або декілька відео MP4."; return; }
        var index = library.FindIndex(p => p.Equals(_settings.VideoWallpaperPath, StringComparison.OrdinalIgnoreCase));
        await StartVideoWallpaperAsync(library[(index + 1) % library.Count]);
    }

    private void VideoWallpaperStop_Click(object sender, RoutedEventArgs e)
    {
        StopVideoWallpaper(forget: true);
        VideoWallpaperStatus.Text = L.T("Показаны обои Windows.");
    }

    private void VideoWallpaperOptions_Click(object sender, RoutedEventArgs e)
    {
        _settings.VideoWallpaperSound = VideoWallpaperSound.IsChecked == true;
        _settings.VideoWallpaperCrop = VideoWallpaperCrop.IsChecked == true;
        _settings.VideoWallpaperPauseOnBattery = VideoWallpaperBattery.IsChecked == true;
        _settings.SaveSoon();
        _videoWallpaper?.Configure(_settings.VideoWallpaperCrop, _settings.VideoWallpaperSound);
        RefreshVideoWallpaper(Native.GetForegroundWindow());
    }

    private async Task StartVideoWallpaperAsync(string path)
    {
        if (_shutDown || Settings.Safe || Settings.ReadOnly || App.TestRun) return;
        Uri uri;
        try { uri = LiveWallpaperHost.LocalVideo(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            VideoWallpaperStatus.Text = L.T("Выберите доступный локальный файл MP4.");
            return;
        }

        int generation = _videoWallpaperGeneration;
        try
        {
            if (WallpaperService.DetectLiveWallpaper())
            {
                VideoWallpaperStatus.Text = L.T("Остановите другой проигрыватель обоев перед запуском видео.");
                return;
            }
            StopVideoWallpaper(forget: false);
            generation = _videoWallpaperGeneration;
            VideoWallpaperStop.IsEnabled = true;
            VideoWallpaperStatus.Text = L.T("Открывается видео…");

            if (!LiveWallpaperHost.Locate(out var host, out var area))
            {
                LiveWallpaperHost.RequestLayer();
                // Explorer may create the child asynchronously.
                for (int retry = 0; retry < 4 && !LiveWallpaperHost.Locate(out host, out area); retry++)
                {
                    await Task.Delay(90);
                    if (generation != _videoWallpaperGeneration || _shutDown) return;
                }
                if (!LiveWallpaperHost.Locate(out host, out area))
                {
                    StopVideoWallpaper(forget: false);
                    VideoWallpaperStatus.Text = L.T("В этой конфигурации Windows не найден слой для видеообоев.");
                    return;
                }
            }

            var surface = new VideoWallpaperSurface(host, area);
            _videoWallpaperArea = area;
            _videoWallpaper = surface;
            surface.Configure(_settings.VideoWallpaperCrop, _settings.VideoWallpaperSound);
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _videoWallpaperOpening = opened;
            surface.Opened += () => opened.TrySetResult(true);
            surface.Failed += ex =>
            {
                opened.TrySetResult(false);
                _ = Dispatcher.InvokeAsync(() => OnVideoWallpaperFailure(generation, ex));
            };
            RefreshVideoWallpaper(Native.GetForegroundWindow());
            if (generation != _videoWallpaperGeneration) return;
            surface.Start(uri);
            if (!await opened.Task.WaitAsync(TimeSpan.FromSeconds(12)) || generation != _videoWallpaperGeneration || _shutDown) return;
            _videoWallpaperOpening = null;
            _settings.VideoWallpaperPath = uri.LocalPath;
            _settings.SaveSoon();
            ShowVideoWallpaperState();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception or System.Runtime.InteropServices.COMException or TimeoutException)
        {
            OnVideoWallpaperFailure(generation, ex);
        }
    }

    private void OnVideoWallpaperFailure(int generation, Exception error)
    {
        if (generation != _videoWallpaperGeneration || _shutDown) return;
        Log.Write($"video wallpaper: {error.GetType().Name}: {error.Message}");
        StopVideoWallpaper(forget: false);
        VideoWallpaperStatus.Text = L.T("Не удалось воспроизвести MP4. Показаны обои Windows.");
    }

    private void RefreshVideoWallpaper(IntPtr foreground)
    {
        if (_videoWallpaper is not { } surface) return;
        if (!surface.IsAlive || !LiveWallpaperHost.TryPrimaryArea(surface.Parent, out var area)
            || ((!area.Equals(_videoWallpaperArea) || !surface.HasCorrectOrder) && !surface.Place(area)))
        {
            StopVideoWallpaper(forget: false);
            VideoWallpaperStatus.Text = L.T("Экран или рабочий стол изменился. Откройте видео снова.");
            return;
        }

        _videoWallpaperArea = area;
        bool paused = _sessionLocked || _displayOff || LiveWallpaperHost.CoveredOnPrimary(surface.Handle, foreground)
            || (_settings.VideoWallpaperPauseOnBattery
                && Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline);
        surface.SetPaused(paused);
        if (_videoWallpaperPaused != paused)
        {
            _videoWallpaperPaused = paused;
            if (_videoWallpaperOpening is null) ShowVideoWallpaperState();
        }
    }

    private void ShowVideoWallpaperState() => VideoWallpaperStatus.Text = _videoWallpaperPaused
        ? L.T("Видео на паузе. Показаны обои Windows.")
        : L.F("Видеообои: {0}", Path.GetFileName(_settings.VideoWallpaperPath));

    private void StopVideoWallpaper(bool forget)
    {
        _videoWallpaperGeneration++;
        _videoWallpaperOpening?.TrySetResult(false);
        _videoWallpaperOpening = null;
        var surface = _videoWallpaper;
        _videoWallpaper = null;
        _videoWallpaperPaused = false;
        surface?.Dispose();
        if (forget)
        {
            _settings.VideoWallpaperPath = "";
            _settings.Save();
        }
        if (VideoWallpaperStop != null)
            VideoWallpaperStop.IsEnabled = !string.IsNullOrEmpty(_settings.VideoWallpaperPath);
    }
}
