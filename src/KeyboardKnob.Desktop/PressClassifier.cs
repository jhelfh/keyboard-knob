namespace KeyboardKnob;

public sealed class PressClassifier
{
    public const int DoubleWindowMs = 280;
    public const int HoldThresholdMs = 550;
    private long? _downAt;
    private long? _singleDeadline;
    private bool _secondTap, _holdSent;

    public bool IsDown => _downAt.HasValue;

    public KnobGesture? KeyDown(long now)
    {
        if (_downAt.HasValue) return null;
        var due = Tick(now);
        _secondTap = _singleDeadline.HasValue;
        _singleDeadline = null;
        _downAt = now;
        _holdSent = false;
        return due;
    }

    public KnobGesture? KeyUp(long now)
    {
        if (_downAt is not { } down) return null;
        _downAt = null;
        if (_holdSent) return null;
        if (now - down >= HoldThresholdMs) return KnobGesture.LongPress;
        if (_secondTap) return KnobGesture.DoublePress;
        _singleDeadline = now + DoubleWindowMs;
        return null;
    }

    public KnobGesture? Tick(long now)
    {
        if (_downAt is { } down && !_holdSent && now - down >= HoldThresholdMs)
        {
            _holdSent = true;
            return KnobGesture.LongPress;
        }
        if (_singleDeadline is not { } deadline || now < deadline) return null;
        _singleDeadline = null;
        return KnobGesture.SinglePress;
    }

    public void Reset()
    {
        _downAt = null;
        _singleDeadline = null;
        _secondTap = _holdSent = false;
    }
}
