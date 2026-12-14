using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DynamicIsland;

public partial class MainWindow
{
    private Window? _customizationWindow;

    private void CustomizationCenter_Click(object sender, RoutedEventArgs e) => OpenCustomizationWindow();

    private void OpenCustomizationWindow()
    {
        SetMode(Mode.Compact);
        if (_customizationWindow is { } open) { open.Activate(); return; }
        var home = (Panel)DesktopControls.Parent;
        home.Children.Remove(DesktopControls);
        var tabs = new TabControl { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        var groups = DesktopControls.Children.Cast<UIElement>().ToArray();
        DesktopControls.Children.Clear();
        string[] labels = ["Панель", "Вікна", "Шпалери", "Телефон і файли", "Плагіни"];
        foreach (var (group, index) in groups.Select((group, index) => (group, index)))
        {
            if (group is Border border)
            {
                border.Style = null;
                border.Background = Brushes.Transparent;
                border.Padding = new Thickness(20);
                border.CornerRadius = new CornerRadius(0);
            }
            tabs.Items.Add(new TabItem
            {
                Header = index < labels.Length ? labels[index] : "Інше",
                Padding = new Thickness(16, 10, 16, 10),
                Content = new ScrollViewer { Content = group, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            });
        }
        var root = new DockPanel { Margin = new Thickness(24) };
        var heading = new TextBlock { Text = "Персоналізація Windows", FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 20) };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        root.Children.Add(tabs);
        var window = new Window
        {
            Title = "Atoll · Персоналізація", Width = 940, Height = 720, MinWidth = 720, MinHeight = 520,
            Background = new SolidColorBrush(Color.FromRgb(25, 28, 32)), Foreground = Brushes.WhiteSmoke,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = root,
        };
        // The center is opaque and independent of the island's glass, scene, and topmost lifecycle.
        window.Resources["Fg"] = Brushes.WhiteSmoke;
        window.Resources["IslandBg"] = new SolidColorBrush(Color.FromRgb(25, 28, 32));
        window.Closed += (_, _) =>
        {
            foreach (TabItem tab in tabs.Items)
                if (tab.Content is ScrollViewer scroll && scroll.Content is UIElement child)
                { scroll.Content = null; DesktopControls.Children.Add(child); }
            home.Children.Add(DesktopControls);
            _customizationWindow = null;
        };
        _customizationWindow = window;
        window.Show();
    }
}
