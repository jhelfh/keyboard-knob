namespace KeyboardKnob;

internal sealed class ConsumerInput
{
    private readonly Dictionary<(nint Device, byte Report), HashSet<ushort>> _held = new();

    internal static ushort VirtualKey(ushort usage) => usage switch
    {
        0xE2 => 0xAD, // Mute
        0xEA => 0xAE, // Volume decrement
        0xE9 => 0xAF, // Volume increment
        0xB5 => 0xB0, // Next track
        0xB6 => 0xB1, // Previous track
        0xB7 => 0xB2, // Stop
        0xCD => 0xB3, // Play/pause
        _ => 0
    };

    public (ushort Key, bool Down)[] Update(nint device, byte report, ReadOnlySpan<ushort> usages)
    {
        var current = new HashSet<ushort>();
        foreach (var usage in usages)
            if (VirtualKey(usage) is var key && key != 0) current.Add(key);
        var identity = (device, report);
        _held.TryGetValue(identity, out var previous);
        if (current.Count == 0) _held.Remove(identity);
        else _held[identity] = current;
        if (current.SetEquals(previous ?? [])) return [];
        return (previous ?? []).Except(current).Select(key => (key, false))
            .Concat(current.Except(previous ?? []).Select(key => (key, true))).ToArray();
    }

    public void RemoveDevice(nint device)
    {
        foreach (var key in _held.Keys.Where(key => key.Device == device).ToArray()) _held.Remove(key);
    }
}
