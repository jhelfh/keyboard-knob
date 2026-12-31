using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace KeyboardKnob;

internal sealed class CustomActionDialog : Window
{
    public CustomActionDialog(Locale locale, ActionBinding existing)
    {
        Title = locale.Get(TextId.FileTitle);
        Width = 590;
        Height = 278;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#081009"));
        Foreground = new SolidColorBrush(Color.Parse("#BDF4B7"));
        FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        var path = new TextBox { Text = existing.File, Watermark = @"C:\Tools\action.ps1" };
        var args = new TextBox { Text = existing.Arguments };
        var message = new TextBlock { Text = locale.Get(TextId.FileHint), TextWrapping = TextWrapping.Wrap };
        var browse = new Button { Content = locale.Get(TextId.BrowseFile) };
        browse.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = locale.Get(TextId.FilePath), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("EXE / PS1") { Patterns = ["*.exe", "*.ps1"] }]
            });
            if (files.Count > 0) path.Text = files[0].TryGetLocalPath();
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        row.Children.Add(path);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        var apply = new Button { Content = locale.Get(TextId.ConfirmFile), IsDefault = true };
        var cancel = new Button { Content = locale.Get(TextId.CancelFile), IsCancel = true };
        apply.Click += (_, _) =>
        {
            var file = path.Text?.Trim().Trim('"');
            if (!CustomActionRunner.IsSupportedFile(file) || !File.Exists(file))
            {
                message.Text = locale.Get(TextId.InvalidFile);
                return;
            }
            Close(new ActionBinding(ActionKind.RunFile, Path.GetFullPath(file!), args.Text?.Trim()));
        };
        cancel.Click += (_, _) => Close(null);
        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 8,
            Children =
            {
                new TextBlock { Text = locale.Get(TextId.FilePath) }, row,
                new TextBlock { Text = locale.Get(TextId.FileArguments) }, args, message,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, apply } }
            }
        };
    }
}
