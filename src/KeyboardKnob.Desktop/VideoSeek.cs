namespace KeyboardKnob;

internal readonly record struct SeekTimeline(TimeSpan Position, TimeSpan Minimum, TimeSpan Maximum, DateTimeOffset Updated);

internal sealed class VideoSeek
{
    private sealed record AcceptedSeek(CancellationToken Hold, string Session, MediaAction Direction, SeekTimeline Timeline, TimeSpan Position);
    private AcceptedSeek? _last;

    internal TimeSpan? Plan(string session, MediaAction direction, SeekTimeline timeline,
        DateTimeOffset now, double playbackRate, CancellationToken hold)
    {
        var (position, min, max, updated) = timeline;
        if (min >= max) return null;
        var step = direction switch
        {
            MediaAction.SeekBack => -10,
            MediaAction.SeekForward => 10,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        // Some players publish the old timeline for several ticks after accepting a seek.
        // Continue from the confirmed position, but only within this hold and snapshot.
        var cursor = _last;
        double from;
        if (hold.CanBeCanceled && cursor != null && cursor.Hold == hold && cursor.Session == session &&
            cursor.Direction == direction && cursor.Timeline == timeline)
        {
            from = cursor.Position.TotalSeconds;
        }
        else
        {
            var elapsed = updated == default ? 0 : Math.Clamp((now - updated).TotalSeconds, 0, 5);
            var rate = double.IsFinite(playbackRate) ? Math.Clamp(playbackRate, 0, 8) : 0;
            from = Math.Clamp(position.TotalSeconds + elapsed * rate, min.TotalSeconds, max.TotalSeconds);
        }
        var seconds = Math.Clamp(from + step, min.TotalSeconds, max.TotalSeconds);
        if (seconds == from) return null;
        if (seconds <= min.TotalSeconds) return min;
        if (seconds >= max.TotalSeconds) return max;
        return TimeSpan.FromSeconds(seconds);
    }

    internal void Remember(CancellationToken hold, string session, MediaAction direction, SeekTimeline timeline, TimeSpan position)
    {
        if (hold.CanBeCanceled && !hold.IsCancellationRequested)
            _last = new(hold, session, direction, timeline, position);
    }
}
