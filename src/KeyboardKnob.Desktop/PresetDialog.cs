using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace KeyboardKnob;

internal sealed class PresetDialog : Window
{
    public PresetDialog(Locale locale, string title, string? prompt = null, Func<string, string?>? validateName = null,
        string? confirmLabel = null)
    {
        Title = title;
        Width = 560;
        MinHeight = 155;
        MaxHeight = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#081009"));
        Foreground = new SolidColorBrush(Color.Parse("#BDF4B7"));
        FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        var input = new TextBox { IsVisible = validateName != null, Watermark = locale.Get(TextId.PresetName), MaxLength = 48 };
        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var accept = new Button { Content = confirmLabel ?? locale.Get(TextId.ConfirmFile), IsDefault = true };
        var cancel = new Button { Content = locale.Get(TextId.CancelFile), IsCancel = true };
        accept.Click += (_, _) =>
        {
            if (validateName == null) { Close("confirmed"); return; }
            var value = input.Text?.Trim() ?? "";
            var error = validateName(value);
            if (error == null) { Close(value); return; }
            warning.Text = error;
            warning.IsVisible = true;
        };
        cancel.Click += (_, _) => Close(null);
        if (validateName != null) Opened += (_, _) => input.Focus();
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 9,
                Children =
                {
                    new TextBlock { Text = prompt, IsVisible = prompt != null, TextWrapping = TextWrapping.Wrap }, input, warning,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, accept } }
                }
            }
        };
    }
}
