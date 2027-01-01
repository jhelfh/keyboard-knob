using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace KeyboardKnob;

internal enum ThemeKind { Terminal, Graphite, Light, Amber, Sakura }
internal enum ThemeFont { Default, Segoe, Consolas, Cascadia, Verdana, Georgia, Arial }

internal sealed record Appearance(ThemeKind Theme = ThemeKind.Terminal, string? Accent = null, ThemeFont Font = ThemeFont.Default)
{
    public Color GetAccentColor() => Color.Parse(Accent ?? (Theme switch
    {
        ThemeKind.Graphite => "#9EC5FE",
        ThemeKind.Light => "#315CA8",
        ThemeKind.Amber => "#F2BE64",
        ThemeKind.Sakura => "#A63469",
        _ => "#A3F49A"
    }));

    public static string FontName(ThemeFont font) => font switch
    {
        ThemeFont.Segoe => "Segoe UI",
        ThemeFont.Consolas => "Consolas",
        ThemeFont.Cascadia => "Cascadia Mono",
        ThemeFont.Verdana => "Verdana",
        ThemeFont.Georgia => "Georgia",
        ThemeFont.Arial => "Arial",
        _ => "Segoe UI"
    };

    public static bool TryNormalizeAccent(string? input, out string? accent)
    {
        accent = null;
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value)) return true;
        if (value.StartsWith('#')) value = value[1..];
        if (value.Length != 6 || !value.All(Uri.IsHexDigit)) return false;
        accent = "#" + value.ToUpperInvariant();
        return true;
    }

    public void Apply(Window window)
    {
        var terminal = Theme == ThemeKind.Terminal;
        var pink = Theme == ThemeKind.Sakura;
        var light = Theme == ThemeKind.Light || pink;
        var mono = terminal || Theme == ThemeKind.Amber;
        var green = terminal && Accent == null;
        var fill = GetAccentColor();
        var background = terminal ? "#081009" : pink ? "#FFF0F6" : light ? "#F1F4F8" : "#15171B";
        var panel = terminal ? "#0C180E" : pink ? "#FFFAFC" : light ? "#FFFFFF" : "#202329";
        var footer = terminal ? "#101F12" : pink ? "#F8E0EB" : light ? "#E9EDF3" : "#1C1F25";
        var tag = green ? "#142C17" : footer;
        var text = green ? "#BDF4B7" : pink ? "#3E2433" : light ? "#222B39" : "#E8EDF4";
        var dim = green ? "#8FAF92" : pink ? "#714B60" : light ? "#49596F" : "#ADB7C5";
        var border = terminal ? "#315438" : pink ? "#D5A5BB" : light ? "#BBC5D1" : "#414956";
        var button = terminal ? "#112817" : pink ? "#F8E1ED" : light ? "#E6EBF2" : "#2C333D";
        var field = terminal ? "#101E12" : pink ? "#FFF3F8" : light ? "#F6F8FB" : "#272C34";
        var edge = terminal ? "#45734B" : pink ? "#9C637F" : light ? "#76879C" : "#69798D";
        var buttonText = green ? "#C9FFC1" : text;
        var hover = terminal ? "#264A28" : pink ? "#F0C9DE" : light ? "#D5DFEF" : "#384454";
        var accent = green ? Color.Parse("#ADFF9E") : ReadableAccent(fill, light, background, panel, tag);
        var activeText = green ? Color.Parse("#0C190D") :
            Contrast(fill, Colors.Black) >= Contrast(fill, Colors.White) ? Colors.Black : Colors.White;

        void Brush(string key, Color color) => window.Resources["Knob" + key] = new SolidColorBrush(color);
        void Hex(string key, string hex) => Brush(key, Color.Parse(hex));
        Hex("Panel", panel); Hex("Dim", dim);
        Hex("Border", border); Hex("Footer", footer); Hex("Tag", tag); Hex("Button", button); Hex("Field", field);
        Hex("Edge", edge); Hex("ButtonText", buttonText); Hex("Hover", hover);
        Brush("Accent", accent); Brush("Fill", fill); Brush("ActiveText", activeText);
        window.Resources["KnobCorner"] = new CornerRadius(pink ? 7 : 0);
        window.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        window.Background = new SolidColorBrush(Color.Parse(background));
        window.Foreground = new SolidColorBrush(Color.Parse(text));
        window.FontFamily = new FontFamily(Font switch
        {
            ThemeFont.Default when mono => "Cascadia Mono, Consolas, monospace",
            ThemeFont.Cascadia => "Cascadia Mono, Consolas, monospace",
            _ => FontName(Font)
        });
    }

    private static Color ReadableAccent(Color fill, bool light, params string[] surfaces)
    {
        var against = surfaces.Select(Color.Parse).ToArray();
        var end = light ? 0 : 255;
        for (var step = 0; step < 20; step++)
        {
            byte Mix(byte channel) => (byte)((channel * (20 - step) + end * step) / 20);
            var candidate = Color.FromRgb(Mix(fill.R), Mix(fill.G), Mix(fill.B));
            if (against.All(surface => Contrast(candidate, surface) >= 4.5)) return candidate;
        }
        return light ? Colors.Black : Colors.White;
    }

    internal static double Contrast(Color a, Color b)
    {
        static double Linear(byte x)
        {
            var channel = x / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        var first = Luminance(a);
        var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }
}
