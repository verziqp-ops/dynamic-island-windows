using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland.Views;

/// <summary>A companion launcher; it owns only its own window.</summary>
internal sealed class DesktopDock : Window
{
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _running = new() { Orientation = Orientation.Horizontal };
    private readonly System.Windows.Threading.DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly ScrollViewer _scroll;
    private readonly Border _surface;
    private int _iconSize = 24;
    private bool _atTop;

    public DesktopDock()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        AutomationProperties.SetName(this, L.T("Панель приложений"));

        _scroll = new ScrollViewer
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _items, _running } },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _surface = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };
        _surface.SetResourceReference(Border.BackgroundProperty, "IslandBg");
        _surface.SetResourceReference(Border.BorderBrushProperty, "GlassRim");
        _scroll.Margin = new Thickness(6);
        Content = new Grid { Children = { _surface, _scroll } };

        _refresh.Tick += (_, _) => { if (IsVisible) RefreshRunning(); };
        Loaded += (_, _) => { Place(); RefreshRunning(); _refresh.Start(); };
        Closed += (_, _) => _refresh.Stop();
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Place();
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
    }

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.WorkArea) or nameof(SystemParameters.PrimaryScreenWidth)
            or nameof(SystemParameters.PrimaryScreenHeight))
            _ = Dispatcher.InvokeAsync(Place);
    }

    public void Update(IEnumerable<(string Path, string Name)> apps, bool atTop, Action openSettings)
    {
        _atTop = atTop;
        _items.Children.Clear();
        foreach (var (path, name) in apps)
        {
            var icon = ShellIcons.Get(path, 64);
            var button = AddButton(name, icon is null ? new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }
                : new Image { Source = icon, Width = _iconSize, Height = _iconSize }, () => AppIndex.Launch(path));
            button.MaxWidth = 132;
        }
        AddButton(L.T("Настройки панели приложений"), "⚙", openSettings);
        Place();
    }

    private Button AddButton(string name, object content, Action click)
    {
        var button = new Button
        {
            Content = content,
            ToolTip = name,
            MinWidth = _iconSize + 18,
            MinHeight = _iconSize + 14,
            Margin = new Thickness(2, 0, 2, 0),
        };
        button.SetResourceReference(StyleProperty, "GhostPill");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        _items.Children.Add(button);
        return button;
    }

    public void ApplyAppearance(int size, int opacity)
    {
        _iconSize = Math.Clamp(size, 18, 40);
        _surface.Opacity = SystemParameters.HighContrast ? 1 : Math.Clamp(opacity, 45, 100) / 100.0;
        foreach (var button in _items.Children.OfType<Button>())
        {
            button.MinWidth = _iconSize + 18;
            button.MinHeight = _iconSize + 14;
            if (button.Content is Image icon) icon.Width = icon.Height = _iconSize;
        }
    }

    private void RefreshRunning()
    {
        var windows = new List<(IntPtr Handle, string Title)>();
        for (var h = Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, null); h != IntPtr.Zero;
             h = Native.FindWindowEx(IntPtr.Zero, h, null, null))
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4) != IntPtr.Zero || Native.Cloaked(h) ||
                (Native.GetWindowLong(h, -20) & 0x80) != 0) continue;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == (uint)Environment.ProcessId) continue;
            var title = new System.Text.StringBuilder(512);
            if (Native.GetWindowText(h, title, title.Capacity) > 0) windows.Add((h, title.ToString()));
        }
        string fingerprint = string.Join("|", windows.Select(w => $"{w.Handle}:{w.Title}"));
        if (Equals(_running.Tag, fingerprint)) return;
        _running.Tag = fingerprint;
        _running.Children.Clear();
        foreach (var (handle, title) in windows.Take(30))
        {
            var button = new Button { Content = "● " + title, ToolTip = title, MaxWidth = 180,
                Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(2) };
            button.SetResourceReference(StyleProperty, "GhostPill");
            AutomationProperties.SetName(button, title);
            button.Click += (_, _) => { if (Native.IsWindow(handle)) { Native.ShowWindow(handle, 9); Native.SetForegroundWindow(handle); } };
            _running.Children.Add(button);
        }
        Place();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        _scroll.MaxWidth = Math.Max(48, area.Width - 40);
        Left = area.Left + Math.Max(0, (area.Width - ActualWidth) / 2);
        Top = _atTop ? area.Top + 8 : Math.Max(area.Top, area.Bottom - ActualHeight - 8);
    }
}
