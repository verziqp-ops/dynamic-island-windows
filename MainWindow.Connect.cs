using System.Windows;
using DynamicIsland.Views;

namespace DynamicIsland;

public partial class MainWindow
{
    private void OpenAtollConnect_Click(object sender, RoutedEventArgs e)
    {
        var window = new ConnectWindow { Owner = this };
        window.ShowDialog();
    }
}
