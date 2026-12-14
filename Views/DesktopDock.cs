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
    private readonly ScrollViewer _scroll;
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
            Content = _items,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var surface = new Border
        {
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Child = _scroll,
        };
        surface.SetResourceReference(Border.BackgroundProperty, "IslandBg");
        surface.SetResourceReference(Border.BorderBrushProperty, "GlassRim");
        Content = surface;

        Loaded += (_, _) => Place();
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
            var icon = ShellIcons.Get(path, 48);
            var button = AddButton(name, icon is null ? new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }
                : new Image { Source = icon, Width = 24, Height = 24 }, () => AppIndex.Launch(path));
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
            MinWidth = 42,
            MinHeight = 38,
            Margin = new Thickness(2, 0, 2, 0),
        };
        button.SetResourceReference(StyleProperty, "GhostPill");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        _items.Children.Add(button);
        return button;
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        _scroll.MaxWidth = Math.Max(48, area.Width - 40);
        Left = area.Left + Math.Max(0, (area.Width - ActualWidth) / 2);
        Top = _atTop ? area.Top + 8 : Math.Max(area.Top, area.Bottom - ActualHeight - 8);
    }
}
