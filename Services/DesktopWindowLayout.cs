using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

internal static class DesktopWindowLayout
{
    internal readonly record struct Bounds(int X, int Y, int Width, int Height);
    internal readonly record struct WindowKey(IntPtr Handle, uint Process, uint Thread);
    internal readonly record struct Move(WindowKey Window, Bounds Original, Bounds Tile);
    internal sealed record Result(int Requested, IReadOnlyList<Move> Moves);

    private const uint PositionFlags = 0x0004 | 0x0010 | 0x0200 | 0x4000; // Preserve stacking and focus; post cross-thread.

    internal static IReadOnlyList<Bounds> Plan(Bounds area, int count, bool columns, int gap)
    {
        if (count <= 0 || area.Width <= 0 || area.Height <= 0) return [];
        gap = Math.Clamp(gap, 0, 96);
        int columnCount = columns ? count : Math.Min(count, (int)Math.Ceiling(Math.Sqrt(count * (double)area.Width / area.Height)));
        int rowCount = (count - 1) / columnCount + 1;
        if ((area.Width - (columnCount + 1L) * gap) / columnCount < 160 ||
            (area.Height - (rowCount + 1L) * gap) / rowCount < 104) return [];

        var result = new List<Bounds>(count);
        var height = area.Height - (rowCount + 1) * gap;
        for (int row = 0; row < rowCount; row++)
        {
            int tiles = Math.Min(columnCount, count - result.Count);
            int width = area.Width - (tiles + 1) * gap;
            int y = area.Y + gap * (row + 1) + height * row / rowCount;
            int tileHeight = height * (row + 1) / rowCount - height * row / rowCount;
            for (int column = 0; column < tiles; column++)
            {
                int x = area.X + gap * (column + 1) + width * column / tiles;
                int tileWidth = width * (column + 1) / tiles - width * column / tiles;
                result.Add(new(x, y, tileWidth, tileHeight));
            }
        }
        return result;
    }

    public static async Task<Result> TileAsync(bool columns, int gap)
    {
        var windows = new List<(WindowKey Window, Bounds Previous, IntPtr Monitor)>();
        EnumWindows((h, _) =>
        {
            uint thread = Native.GetWindowThreadProcessId(h, out uint pid);
            var key = new WindowKey(h, pid, thread);
            if (pid != (uint)Environment.ProcessId && IsTileable(key) && TryBounds(h, out var previous))
                windows.Add((key, previous, Native.MonitorFromWindow(h, 2)));
            return true;
        }, IntPtr.Zero);

        var submitted = new List<Move>();
        foreach (var group in windows.GroupBy(x => x.Monitor))
        {
            var monitor = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(group.Key, ref monitor)) continue;
            var display = ToBounds(monitor.rcMonitor);
            var candidates = group.Where(x => !Covers(x.Previous, display)).ToArray();
            if (candidates.Length == 0) continue;
            uint dpi = GetDpiForWindow(candidates[0].Window.Handle);
            int pixels = (int)Math.Round(gap * (dpi == 0 ? 96 : dpi) / 96.0);
            var tiles = Plan(ToBounds(monitor.rcWork), candidates.Length, columns, pixels);
            for (int i = 0; i < tiles.Count; i++)
            {
                var (key, previous, _) = candidates[i];
                if (previous != tiles[i] && IsAt(key, previous) && Place(key.Handle, tiles[i]))
                    submitted.Add(new(key, previous, tiles[i]));
            }
        }
        return new(windows.Count, await ObserveAsync(submitted, allowSizeConstraints: true).ConfigureAwait(false));
    }

    public static async Task<Result> UndoAsync(IReadOnlyList<Move> moves)
    {
        var submitted = new List<Move>();
        foreach (var change in moves)
        {
            if (IsAt(change.Window, change.Tile) && Place(change.Window.Handle, change.Original))
                submitted.Add(new(change.Window, change.Tile, change.Original));
        }
        return new(moves.Count, await ObserveAsync(submitted).ConfigureAwait(false));
    }

    private static async Task<IReadOnlyList<Move>> ObserveAsync(List<Move> submitted, bool allowSizeConstraints = false)
    {
        // SetWindowPos posts across threads. A moved window is confirmed only after Windows reports its new bounds.
        for (int check = 0; check < 5; check++)
        {
            if (submitted.Count == 0 || submitted.All(m => IsAt(m.Window, m.Tile))) break;
            await Task.Delay(60).ConfigureAwait(false);
        }
        var confirmed = new List<Move>();
        foreach (var change in submitted)
        {
            if (!IsTileable(change.Window) || !TryBounds(change.Window.Handle, out var actual)) continue;
            if (actual == change.Tile || (allowSizeConstraints && actual != change.Original &&
                actual.X == change.Tile.X && actual.Y == change.Tile.Y))
                confirmed.Add(change with { Tile = actual });
        }
        return confirmed;
    }

    private static bool IsAt(WindowKey key, Bounds bounds) =>
        IsTileable(key) && TryBounds(key.Handle, out var actual) && actual == bounds;

    private static bool IsTileable(WindowKey key)
    {
        const int Style = -16, ExtendedStyle = -20, ThickFrame = 0x00040000, Child = 0x40000000;
        const int ToolWindow = 0x80, NoActivate = 0x08000000, Topmost = 0x8;
        var h = key.Handle;
        if (key.Thread == 0 || Native.GetWindowThreadProcessId(h, out uint pid) != key.Thread || pid != key.Process
            || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsZoomed(h) || Native.Cloaked(h)
            || GetWindow(h, 4) != IntPtr.Zero) return false;
        return (Native.GetWindowLong(h, Style) & (ThickFrame | Child)) == ThickFrame
            && (Native.GetWindowLong(h, ExtendedStyle) & (ToolWindow | NoActivate | Topmost)) == 0;
    }

    private static bool Place(IntPtr h, Bounds b) =>
        Native.SetWindowPos(h, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, PositionFlags);

    private static bool TryBounds(IntPtr h, out Bounds rect)
    {
        bool success = Native.GetWindowRect(h, out var native);
        rect = ToBounds(native);
        return success && rect.Width > 0 && rect.Height > 0;
    }

    private static Bounds ToBounds(Native.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    private static bool Covers(Bounds window, Bounds monitor) => window.X <= monitor.X && window.Y <= monitor.Y
        && window.X + window.Width >= monitor.X + monitor.Width && window.Y + window.Height >= monitor.Y + monitor.Height;

    private delegate bool EnumWindowsProc(IntPtr h, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint command);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
}
