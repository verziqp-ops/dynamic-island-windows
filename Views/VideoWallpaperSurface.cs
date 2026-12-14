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
    public IntPtr Parent { get; }
    public bool IsAlive => !_disposed && Handle != IntPtr.Zero && Native.IsWindow(Handle) && Native.IsWindow(Parent);
    public event Action? Opened;
    public event Action<Exception> Failed = delegate { };

    public VideoWallpaperSurface(IntPtr parent, Native.RECT area)
    {
        Parent = parent;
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
            ParentWindow = parent,
            WindowStyle = Child | ClipSiblings | Disabled,
            ExtendedWindowStyle = NoActivate,
            PositionX = area.Left,
            PositionY = area.Top,
            Width = area.Right - area.Left,
            Height = area.Bottom - area.Top,
        });

        try
        {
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
            Native.ShowWindow(Handle, 0); // SW_HIDE: show the static wallpaper underneath.
        }
        else
        {
            _media.Play();
            Native.ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE.
        }
    }

    public bool Place(Native.RECT area) => IsAlive && Native.SetWindowPos(Handle, IntPtr.Zero,
        area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, 0x0004 | 0x0010); // Preserve z-order and focus.

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _media.Close(); }
        finally { _source.Dispose(); }
    }
}
