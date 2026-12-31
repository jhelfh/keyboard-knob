using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace KeyboardKnob;

internal sealed class AppearanceDialog : Window
{
    public AppearanceDialog(Locale locale, Appearance current, Action<Appearance> preview)
    {
        Title = locale.Get(TextId.Theme);
        Width = 430;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        current.Apply(this);

        var choices = Enum.GetValues<ThemeKind>();
        var picker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices.Select(kind => locale.Get(kind switch
            {
                ThemeKind.Graphite => TextId.ThemeGraphite,
                ThemeKind.Light => TextId.ThemeLight,
                ThemeKind.Amber => TextId.ThemeAmber,
                ThemeKind.Sakura => TextId.ThemeSakura,
                _ => TextId.ThemeTerminal
            })).ToArray(),
            SelectedIndex = Array.IndexOf(choices, current.Theme)
        };
        var fonts = Enum.GetValues<ThemeFont>();
        var fontPicker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = fonts.Select(font => font == ThemeFont.Default
                ? locale.Get(TextId.ThemeFontDefault) : Appearance.FontName(font)).ToArray(),
            SelectedIndex = Array.IndexOf(fonts, current.Font)
        };
        var accent = new ColorPicker
        {
            Color = current.GetAccentColor(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsAlphaEnabled = false,
            IsAlphaVisible = false,
            IsColorPaletteVisible = true,
            IsAccentColorsVisible = false
        };
        var swatches = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
        var defaultAccent = new Button { Content = locale.Get(TextId.ThemeDefaultAccent), IsEnabled = current.Accent != null };
        var reset = new Button { Content = locale.Get(TextId.ThemeReset) };
        var cancel = new Button { Content = locale.Get(TextId.CancelFile), IsCancel = true };
        var apply = new Button { Content = locale.Get(TextId.ThemeApply), IsDefault = true };
        AutomationProperties.SetAutomationId(picker, "ThemePicker");
        AutomationProperties.SetName(picker, Title);
        AutomationProperties.SetAutomationId(fontPicker, "ThemeFont");
        AutomationProperties.SetName(fontPicker, locale.Get(TextId.ThemeFont));
        AutomationProperties.SetAutomationId(accent, "ThemeColorPicker");
        AutomationProperties.SetName(accent, locale.Get(TextId.ThemeAccent));
        AutomationProperties.SetAutomationId(defaultAccent, "ThemeDefaultAccent");
        AutomationProperties.SetAutomationId(cancel, "ThemeCancel");
        AutomationProperties.SetAutomationId(apply, "ThemeApply");
        AutomationProperties.SetAutomationId(reset, "ThemeReset");

        var candidate = current;
        var customAccent = current.Accent;
        var syncing = false;
        void Update(bool syncColor)
        {
            if (syncing || picker.SelectedIndex < 0 || fontPicker.SelectedIndex < 0) return;
            var next = new Appearance(choices[picker.SelectedIndex], customAccent, fonts[fontPicker.SelectedIndex]);
            defaultAccent.IsEnabled = customAccent != null;
            if (syncColor)
            {
                syncing = true;
                try { accent.Color = next.GetAccentColor(); }
                finally { syncing = false; }
            }
            if (next == candidate) return;
            candidate = next;
            candidate.Apply(this);
            preview(candidate);
        }

        foreach (var hex in new[] { "#FF9FD3", "#F8798B", "#F2BE64", "#A3F49A", "#7DE8DA", "#9EC5FE", "#B49AFF", "#E8EDF4" })
        {
            var swatch = new Button
            {
                Padding = new Thickness(4),
                Content = new Border { Background = new SolidColorBrush(Color.Parse(hex)), Width = 22, Height = 22, CornerRadius = new CornerRadius(3) }
            };
            AutomationProperties.SetAutomationId(swatch, "ThemeSwatch_" + hex[1..]);
            AutomationProperties.SetName(swatch, hex);
            ToolTip.SetTip(swatch, hex);
            swatch.Click += (_, _) => { customAccent = hex; Update(syncColor: true); };
            swatches.Children.Add(swatch);
        }

        picker.SelectionChanged += (_, _) => Update(syncColor: true);
        fontPicker.SelectionChanged += (_, _) => Update(syncColor: false);
        accent.ColorChanged += (_, _) =>
        {
            if (syncing) return;
            var value = accent.Color;
            customAccent = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
            Update(syncColor: false);
        };
        defaultAccent.Click += (_, _) => { customAccent = null; Update(syncColor: true); };
        reset.Click += (_, _) =>
        {
            syncing = true;
            picker.SelectedIndex = Array.IndexOf(choices, ThemeKind.Terminal);
            fontPicker.SelectedIndex = Array.IndexOf(fonts, ThemeFont.Default);
            customAccent = null;
            syncing = false;
            Update(syncColor: true);
        };
        cancel.Click += (_, _) => Close();
        apply.Click += (_, _) => Close(candidate);
        var colorRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { accent, defaultAccent } };
        Grid.SetColumn(defaultAccent, 1);
        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 9,
            Children =
            {
                picker, new TextBlock { Text = locale.Get(TextId.ThemeAccent) }, swatches, colorRow,
                new TextBlock { Text = locale.Get(TextId.ThemeFont) }, fontPicker,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { reset, cancel, apply }
                }
            }
        };
    }
}
