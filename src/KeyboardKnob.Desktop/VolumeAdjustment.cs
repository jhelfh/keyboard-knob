namespace KeyboardKnob;

// A run of volume steps is clamp(volume + offset, minimum, maximum).
// Tracking both bounds preserves the order of steps that hit 0% or 100%.
public readonly record struct VolumeAdjustment
{
    private const int Step = 3;
    private readonly int _offset, _minimum, _maximumDrop;

    private VolumeAdjustment(int offset, int minimum, int maximum) =>
        (_offset, _minimum, _maximumDrop) = (offset, minimum, 100 - maximum);

    internal static VolumeAdjustment One(MediaAction action) => default(VolumeAdjustment).Append(action);

    internal VolumeAdjustment Append(MediaAction action)
    {
        var delta = action switch
        {
            MediaAction.VolumeUp => Step,
            MediaAction.VolumeDown => -Step,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Expected a volume step.")
        };
        var minimum = Math.Clamp(_minimum + delta, 0, 100);
        var maximum = Math.Clamp(100 - _maximumDrop + delta, 0, 100);
        return new(minimum == maximum ? 0 : _offset + delta, minimum, maximum);
    }

    internal float Apply(float volume) => Math.Clamp(volume + _offset / 100f, _minimum / 100f, (100 - _maximumDrop) / 100f);
}
