using System.Text.Json.Serialization;

namespace KeyboardKnob;

public enum ActionPreset { MusicNavigation, MusicMute, VolumeOnly, VideoNavigation }

public sealed record UserActionPreset(Guid Id, string Name, Dictionary<KnobGesture, ActionBinding> Actions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RepeatNextOnDoubleHold { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionBinding? DoubleHoldAction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AutomaticVideoTarget { get; init; }

    public static bool IsValidName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 48 && !name.Any(char.IsControl);

    public static UserActionPreset Capture(string name, KnobProfile profile)
    {
        name = name.Trim();
        if (!IsValidName(name)) throw new ArgumentException("Invalid preset name.", nameof(name));
        return new(Guid.NewGuid(), name, Snapshot(profile))
        {
            DoubleHoldAction = profile.ActionFor(KnobGesture.DoublePressHold),
            AutomaticVideoTarget = profile.AutomaticVideoTarget
        };
    }

    public UserActionPreset Update(KnobProfile profile) => this with
    {
        Actions = Snapshot(profile),
        RepeatNextOnDoubleHold = null,
        DoubleHoldAction = profile.ActionFor(KnobGesture.DoublePressHold),
        AutomaticVideoTarget = profile.AutomaticVideoTarget
    };

    public void Apply(KnobProfile profile)
    {
        foreach (var gesture in LegacyGestures())
            profile.Actions[gesture] = Actions.TryGetValue(gesture, out var action) ? action : new(ActionKind.None);
        if (DoubleHoldAction is { } actionForDoubleHold) profile.SetActionFor(KnobGesture.DoublePressHold, actionForDoubleHold);
        else if (RepeatNextOnDoubleHold is { } enabled)
            profile.SetActionFor(KnobGesture.DoublePressHold, new(enabled ? ActionKind.HoldNext : ActionKind.None));
        if (AutomaticVideoTarget is { } automaticVideo) profile.AutomaticVideoTarget = automaticVideo;
    }

    private static Dictionary<KnobGesture, ActionBinding> Snapshot(KnobProfile profile) =>
        LegacyGestures().ToDictionary(gesture => gesture, profile.ActionFor);

    private static IEnumerable<KnobGesture> LegacyGestures() =>
        Enum.GetValues<KnobGesture>().Where(gesture => gesture != KnobGesture.DoublePressHold);
}

public static class ActionPresets
{
    public static void Apply(KnobProfile profile, ActionPreset preset)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var (single, twice, hold, doubleHold) = preset switch
        {
            ActionPreset.MusicNavigation => (ActionKind.PlayPause, ActionKind.Next, ActionKind.HoldPrevious, ActionKind.HoldNext),
            ActionPreset.VideoNavigation => (ActionKind.PlayPause, ActionKind.SeekForward, ActionKind.HoldSeekBack, ActionKind.HoldSeekForward),
            ActionPreset.MusicMute => (ActionKind.PlayPause, ActionKind.Next, ActionKind.Mute, ActionKind.None),
            ActionPreset.VolumeOnly => (ActionKind.Mute, ActionKind.None, ActionKind.None, ActionKind.None),
            _ => throw new ArgumentOutOfRangeException(nameof(preset))
        };

        // A preset is only a mapping of gestures to action kinds. It never contains an app, a device or a file.
        profile.Actions[KnobGesture.SinglePress] = new(single);
        profile.Actions[KnobGesture.DoublePress] = new(twice);
        profile.Actions[KnobGesture.LongPress] = new(hold);
        profile.SetActionFor(KnobGesture.DoublePressHold, new(doubleHold));
        profile.AutomaticVideoTarget = preset == ActionPreset.VideoNavigation;
        profile.Actions[KnobGesture.TurnLeft] = new(ActionKind.VolumeDown);
        profile.Actions[KnobGesture.TurnRight] = new(ActionKind.VolumeUp);
    }
}
