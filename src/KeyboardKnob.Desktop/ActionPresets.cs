namespace KeyboardKnob;

public enum ActionPreset { MusicNavigation, MusicMute, VolumeOnly }

public sealed record UserActionPreset(Guid Id, string Name, Dictionary<KnobGesture, ActionBinding> Actions)
{
    public static bool IsValidName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 48 && !name.Any(char.IsControl);

    public static UserActionPreset Capture(string name, KnobProfile profile)
    {
        name = name.Trim();
        if (!IsValidName(name)) throw new ArgumentException("Invalid preset name.", nameof(name));
        return new(Guid.NewGuid(), name, Snapshot(profile));
    }

    public UserActionPreset Update(KnobProfile profile) => this with { Actions = Snapshot(profile) };

    public void Apply(KnobProfile profile)
    {
        foreach (var gesture in Enum.GetValues<KnobGesture>())
            profile.Actions[gesture] = Actions.TryGetValue(gesture, out var action) ? action : new(ActionKind.None);
    }

    private static Dictionary<KnobGesture, ActionBinding> Snapshot(KnobProfile profile) =>
        Enum.GetValues<KnobGesture>().ToDictionary(gesture => gesture, profile.ActionFor);
}

public static class ActionPresets
{
    public static void Apply(KnobProfile profile, ActionPreset preset)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var (single, twice, hold) = preset switch
        {
            ActionPreset.MusicNavigation => (ActionKind.PlayPause, ActionKind.Next, ActionKind.Previous),
            ActionPreset.MusicMute => (ActionKind.PlayPause, ActionKind.Next, ActionKind.Mute),
            ActionPreset.VolumeOnly => (ActionKind.Mute, ActionKind.None, ActionKind.None),
            _ => throw new ArgumentOutOfRangeException(nameof(preset))
        };

        // A preset is only a mapping of gestures to action kinds. It never contains an app, a device or a file.
        profile.Actions[KnobGesture.SinglePress] = new(single);
        profile.Actions[KnobGesture.DoublePress] = new(twice);
        profile.Actions[KnobGesture.LongPress] = new(hold);
        profile.Actions[KnobGesture.TurnLeft] = new(ActionKind.VolumeDown);
        profile.Actions[KnobGesture.TurnRight] = new(ActionKind.VolumeUp);
    }
}
