using System.IO;
using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

internal static class LiveWallpaperHost
{
    internal static Uri LocalVideo(string path)
    {
        // Restrict playback to a user's local MP4, not network URLs, UNC paths or device paths.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only a local MP4 file is supported.");
        var fullPath = Path.GetFullPath(path);
        if (new DriveInfo(Path.GetPathRoot(fullPath)!).DriveType == DriveType.Network)
            throw new InvalidDataException("Network drives are not supported.");
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The video is unavailable.");
        return new Uri(fullPath);
    }

    internal readonly record struct Layer(IntPtr Parent, IntPtr IconView, IntPtr Wallpaper)
    {
        public bool IsAlive => Native.IsWindow(Parent) && Native.IsWindow(Wallpaper)
            && (IconView == IntPtr.Zero || (Native.IsWindow(IconView) && Native.IsAbove(IconView, Wallpaper)));
    }

    internal static bool Locate(out Layer host, out Native.RECT area)
    {
        area = default;
        host = default;
        if (!Native.TryFindVideoWallpaperLayer(out var parent, out var icons, out var wallpaper)
            || !TryPrimaryArea(parent, out area)) return false;
        host = new Layer(parent, icons, wallpaper);
        return true;
    }

    internal static void RequestLayer()
    {
        // Explorer's compatibility message. Never hide, move, reparent or write into an Explorer window.
        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero && Native.ClassName(Native.DesktopWindow()) is "Progman" or "WorkerW")
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0x2, 180, out _);
    }

    internal static bool TryPrimaryArea(IntPtr host, out Native.RECT area)
    {
        area = default;
        if (host == IntPtr.Zero || !GetClientRect(host, out var client)) return false;
        var primary = MonitorFromPoint(default, 1);
        var monitor = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(primary, ref monitor)) return false;
        var rect = monitor.rcMonitor;
        var start = new Native.POINT { X = rect.Left, Y = rect.Top };
        var end = new Native.POINT { X = rect.Right, Y = rect.Bottom };
        if (!ScreenToClient(host, ref start) || !ScreenToClient(host, ref end)
            || start.X < client.Left || start.Y < client.Top || end.X > client.Right || end.Y > client.Bottom
            || end.X <= start.X || end.Y <= start.Y) return false;
        area = new Native.RECT { Left = start.X, Top = start.Y, Right = end.X, Bottom = end.Y };
        return true;
    }

    internal static bool CoveredOnPrimary(IntPtr h, IntPtr foreground)
    {
        if (Native.IsFullscreenAppActive(h)) return true;
        return foreground != IntPtr.Zero && Native.IsZoomed(foreground) &&
            Native.MonitorFromWindow(h, 0) == Native.MonitorFromWindow(foreground, 0);
    }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Native.RECT rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref Native.POINT point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Native.POINT point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);
}
