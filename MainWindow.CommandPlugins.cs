using System.IO;
using System.Windows;
using System.Windows.Controls;
using DynamicIsland.Services;

namespace DynamicIsland;

public partial class MainWindow
{
    private IReadOnlyList<CommandPlugins.Loaded> _commandPlugins = [];

    private void InitCommandPlugins() => RefreshCommandPlugins();

    private void RefreshCommandPlugins()
    {
        _settings.EnabledCommandPlugins ??= [];
        _commandPlugins = Settings.Safe || App.TestRun ? [] : CommandPlugins.Discover(CommandPlugins.Folder);
        CommandPluginList.Children.Clear();
        CommandPluginImport.IsEnabled = CommandPluginRefresh.IsEnabled = !Settings.Safe && !Settings.ReadOnly && !App.TestRun;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _commandPlugins)
        {
            if (entry.Plugin is not { } plugin)
            {
                CommandPluginList.Children.Add(new TextBlock
                {
                    Text = $"{Path.GetFileName(entry.Path)}: {entry.Error}",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3),
                });
                continue;
            }
            if (!seen.Add(plugin.Id))
            {
                CommandPluginList.Children.Add(new TextBlock { Text = $"{plugin.Name}: duplicate id {plugin.Id}" });
                continue;
            }
            var toggle = new CheckBox
            {
                Content = $"{plugin.Name} ({plugin.Actions.Count})",
                IsChecked = _settings.EnabledCommandPlugins.Contains(plugin.Id, StringComparer.OrdinalIgnoreCase),
                Margin = new Thickness(0, 4, 0, 4),
                Foreground = (System.Windows.Media.Brush)FindResource("Fg"),
                ToolTip = plugin.Id,
            };
            toggle.Click += (_, _) =>
            {
                _settings.EnabledCommandPlugins.RemoveAll(id => id.Equals(plugin.Id, StringComparison.OrdinalIgnoreCase));
                if (toggle.IsChecked == true) _settings.EnabledCommandPlugins.Add(plugin.Id);
                _settings.Save();
            };
            CommandPluginList.Children.Add(toggle);
        }
        CommandPluginStatus.Text = _commandPlugins.Count == 0
            ? "Пока нет плагинов. Добавьте JSON-манифест; он будет выключен до вашего включения."
            : $"Манифестов: {_commandPlugins.Count}. Разрешение: открывать HTTPS-ссылки в браузере.";
    }

    private void CommandPluginRefresh_Click(object sender, RoutedEventArgs e) => RefreshCommandPlugins();

    private void CommandPluginImport_Click(object sender, RoutedEventArgs e)
    {
        if (Settings.Safe || Settings.ReadOnly || App.TestRun) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            CheckFileExists = true,
        };
        if (picker.ShowDialog() != true) return;
        try
        {
            if (new FileInfo(picker.FileName).Length > 64 * 1024) throw new InvalidDataException("Manifest exceeds 64 KB.");
            var json = File.ReadAllText(picker.FileName);
            var manifest = CommandPlugins.Parse(json);
            if (_commandPlugins.Any(p => p.Plugin?.Id.Equals(manifest.Id, StringComparison.OrdinalIgnoreCase) == true))
                throw new InvalidDataException("A plugin with this id is already installed.");
            Directory.CreateDirectory(CommandPlugins.Folder);
            var destination = Path.Combine(CommandPlugins.Folder, manifest.Id + ".json");
            using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream)) writer.Write(json);
            RefreshCommandPlugins();
            CommandPluginStatus.Text = $"Добавлен {manifest.Name}. Включите его в списке.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            CommandPluginStatus.Text = ex.Message;
        }
    }

    private IEnumerable<CommandPlugins.WebAction> EnabledPluginActions() =>
        _commandPlugins.Where(p => p.Plugin != null &&
            _settings.EnabledCommandPlugins.Contains(p.Plugin.Id, StringComparer.OrdinalIgnoreCase))
            .GroupBy(p => p.Plugin!.Id, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.First().Plugin!.Actions);
}
