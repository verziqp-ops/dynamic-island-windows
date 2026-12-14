using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DynamicIsland.Services;

namespace DynamicIsland.Views;

internal sealed class BatchRenameWindow : Window
{
    private readonly TextBox _prefix = new() { MaxLength = 120 };
    private readonly TextBox _suffix = new() { MaxLength = 120 };
    private readonly ComboBox _extension = new() { IsEditable = true };
    private readonly ComboBox _operation = new();
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _preview = new() { MinHeight = 120 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _apply = new() { IsEnabled = false };
    private IReadOnlyList<BatchRename.Entry> _plan = [];
    private bool _completed;
    private bool _applying;

    public BatchRenameWindow(string[] paths)
    {
        Title = L.T("Инструменты для файлов");
        Width = 650;
        Height = 560;
        MinWidth = 420;
        MinHeight = 410;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "IslandBg");
        var layout = new DockPanel { Margin = new Thickness(18) };
        var fields = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        _operation.ItemsSource = new[] { L.T("Переименовать / сменить расширение"), L.T("Преобразовать изображения в копии") };
        _operation.SelectedIndex = 0;
        _extension.ItemsSource = new[] { "png", "jpg", "jpeg", "bmp", "webp", "pdf", "txt", "zip" };
        AddField(fields, L.T("Операция"), _operation);
        AddField(fields, L.T("Префикс"), _prefix);
        AddField(fields, L.T("Суффикс"), _suffix);
        AddField(fields, L.T("Расширение (необязательно)"), _extension);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        fields.Children.Add(_hint);
        DockPanel.SetDock(fields, Dock.Top);
        layout.Children.Add(fields);

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        footer.Children.Add(new ScrollViewer { Content = _status, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _apply.Content = L.T("Переименовать");
        _apply.SetResourceReference(StyleProperty, "GhostPill");
        _apply.HorizontalAlignment = HorizontalAlignment.Right;
        _apply.Margin = new Thickness(0, 8, 0, 0);
        footer.Children.Add(_apply);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        AutomationProperties.SetName(_preview, L.T("Предварительный просмотр"));
        ScrollViewer.SetHorizontalScrollBarVisibility(_preview, ScrollBarVisibility.Auto);
        layout.Children.Add(_preview);
        Content = layout;

        foreach (var field in new[] { _prefix, _suffix }) field.TextChanged += (_, _) => Preview(paths);
        _extension.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => Preview(paths)));
        _extension.SelectionChanged += (_, _) => _ = Dispatcher.InvokeAsync(() => Preview(paths));
        _operation.SelectionChanged += (_, _) =>
        {
            _extension.ItemsSource = IsConversion
                ? new[] { "png", "jpg", "jpeg", "bmp" }
                : new[] { "png", "jpg", "jpeg", "bmp", "webp", "pdf", "txt", "zip" };
            Preview(paths);
        };
        _apply.Click += async (_, _) => await ApplyAsync();
        Closing += (_, args) => args.Cancel = _applying;
        Preview(paths);
    }

    private static void AddField(Panel fields, string label, Control field)
    {
        var caption = new Label { Content = label, Target = field };
        caption.SetResourceReference(ForegroundProperty, "Fg");
        fields.Children.Add(caption);
        field.Margin = new Thickness(0, 0, 0, 4);
        fields.Children.Add(field);
    }

    private bool IsConversion => _operation.SelectedIndex == 1;

    private void Preview(string[] paths)
    {
        if (_completed) return;
        _plan = [];
        _preview.ItemsSource = null;
        _apply.IsEnabled = false;
        _apply.Content = IsConversion ? L.T("Создать копии") : L.T("Переименовать");
        _hint.Text = IsConversion ? L.T("Преобразование создаёт копии рядом с исходниками. Поддерживаются PNG, JPG, JPEG и BMP.")
            : L.T("Изменение расширения не преобразует содержимое файла.");
        if (IsConversion && !ImageFileConversion.Supports(_extension.Text))
        {
            _status.Text = L.T("Для преобразования выберите PNG, JPG, JPEG или BMP.");
            return;
        }
        try
        {
            _plan = BatchRename.Plan(paths, _prefix.Text, _suffix.Text, _extension.Text);
            _preview.ItemsSource = _plan.Select(x => x.Source + " → " + Path.GetFileName(x.Destination));
            _status.Text = IsConversion ? L.F("Изображений для преобразования: {0}", _plan.Count)
                : L.F("Файлов к переименованию: {0}", _plan.Count);
            _apply.IsEnabled = _plan.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            _status.Text = ex.Message;
        }
    }

    private async Task ApplyAsync()
    {
        if (_plan.Count == 0 || _completed) return;
        _completed = true;
        _apply.IsEnabled = false;
        _prefix.IsEnabled = _suffix.IsEnabled = _extension.IsEnabled = _operation.IsEnabled = false;
        var plan = _plan;
        _applying = true;
        try
        {
            if (IsConversion)
            {
                var (count, errors) = await ImageFileConversion.ConvertAsync(plan);
                _status.Text = L.F("Создано копий: {0}", count)
                    + (errors.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, errors));
            }
            else
            {
                var errors = await Task.Run(() => BatchRename.Execute(plan));
                _status.Text = errors.Count == 0 ? L.F("Переименовано файлов: {0}", plan.Count) : string.Join(Environment.NewLine, errors);
            }
        }
        catch (Exception ex)
        {
            Log.Write("file tools: " + ex.Message);
            _status.Text = L.T("Не удалось завершить операцию с файлами.");
        }
        finally { _applying = false; }
    }
}
