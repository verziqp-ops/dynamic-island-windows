using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland.Views;

/// <summary>Owns a child surface in Explorer's wallpaper layer. The Windows background stays underneath it.</summary>
internal sealed class VideoWallpaperSurface : IDisposable
{
    private readonly HwndSource _source;
    private readonly MediaElement _media;
    private bool _opened, _paused, _disposed;

    public IntPtr Handle => _source.IsDisposed ? IntPtr.Zero : _source.Handle;
    private readonly LiveWallpaperHost.Layer _layer;
    private const uint NoZOrder = 0x0004, NoActivate = 0x0010, Show = 0x0040, Hide = 0x0080;

    public IntPtr Parent => _layer.Parent;
    public bool IsAlive => !_disposed && Handle != IntPtr.Zero && Native.IsWindow(Handle) && _layer.IsAlive;
    public event Action? Opened;
    public event Action<Exception> Failed = delegate { };

    public VideoWallpaperSurface(LiveWallpaperHost.Layer layer, Native.RECT area)
    {
        _layer = layer;
        _media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = false,
            IsMuted = true,
            IsHitTestVisible = false,
        };
        _media.MediaOpened += (_, _) =>
        {
            if (_disposed) return;
            if (!_media.HasVideo)
            {
                Failed(new InvalidDataException("The selected MP4 does not have a video track."));
                return;
            }
            _opened = true;
            UpdatePlayback();
            Opened?.Invoke();
        };
        _media.MediaEnded += (_, _) =>
        {
            if (!_disposed && !_paused)
            {
                _media.Position = TimeSpan.Zero;
                _media.Play();
            }
        };
        _media.MediaFailed += (_, e) =>
        {
            if (!_disposed) Failed(e.ErrorException);
        };

        const int Child = 0x40000000, ClipSiblings = 0x04000000, Disabled = 0x08000000;
        const int NoActivate = 0x08000000;
        _source = new HwndSource(new HwndSourceParameters("Atoll video wallpaper")
        {
            ParentWindow = layer.Parent,
            WindowStyle = Child | ClipSiblings | Disabled,
            ExtendedWindowStyle = NoActivate,
            PositionX = area.Left,
            PositionY = area.Top,
            Width = area.Right - area.Left,
            Height = area.Bottom - area.Top,
        });

        try
        {
            if (layer.IconView != IntPtr.Zero)
            {
                const int Layered = 0x00080000;
                var flags = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
                Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, flags | Layered);
                if (!SetLayeredWindowAttributes(Handle, 0, 255, 2) || !Place(area))
                    throw new InvalidOperationException("Could not place the video below the desktop icons.");
            }
            _source.RootVisual = new Border { Background = Brushes.Black, Child = _media };
        }
        catch
        {
            _source.Dispose();
            throw;
        }
    }

    public void Start(Uri video)
    {
        _media.Source = video;
        _media.Play();
    }

    public void Configure(bool fill, bool sound)
    {
        _media.Stretch = fill ? Stretch.UniformToFill : Stretch.Uniform;
        _media.IsMuted = !sound;
    }

    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (_opened) UpdatePlayback();
    }

    private void UpdatePlayback()
    {
        if (!IsAlive) return;
        if (_paused)
        {
            _media.Pause();
            SetVisibility(visible: false);
        }
        else
        {
            _media.Play();
            SetVisibility(visible: true);
        }
    }

    private void SetVisibility(bool visible)
    {
        const uint NoSize = 0x1, NoMove = 0x2;
        uint flags = NoSize | NoMove | NoActivate | (visible ? Show : Hide);
        if (!Native.SetWindowPos(Handle, _layer.IconView, 0, 0, 0, 0, flags | ZOrderFlag)
            || (visible && !CheckLayerOrder()))
        {
            Native.ShowWindow(Handle, 0);
            Failed(new InvalidOperationException("Explorer's wallpaper order changed."));
        }
    }

    private uint ZOrderFlag => _layer.IconView == IntPtr.Zero ? NoZOrder : 0;
    private bool CheckLayerOrder() => _layer.IconView == IntPtr.Zero
        || (Native.IsAbove(_layer.IconView, Handle) && Native.IsAbove(Handle, _layer.Wallpaper));

    public bool Place(Native.RECT area) => IsAlive && Native.SetWindowPos(Handle, _layer.IconView,
        area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, NoActivate | ZOrderFlag)
        && CheckLayerOrder();

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _media.Close(); }
        finally { _source.Dispose(); }
    }
}
