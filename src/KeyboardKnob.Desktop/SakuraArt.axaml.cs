using Avalonia.Controls;

namespace KeyboardKnob;

public sealed partial class SakuraArt : UserControl
{
    public SakuraArt() => InitializeComponent();

    public bool Alternate
    {
        get => MikuCloseup.IsVisible;
        set
        {
            MikuFull.IsVisible = !value;
            MikuCloseup.IsVisible = value;
        }
    }
}
