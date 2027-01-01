using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeyboardKnob;

public enum Gesture { Press, Counterclockwise, Clockwise }
public enum MediaAction { PlayPause, Previous, Next, VolumeDown, Mute, VolumeUp, SeekBack, SeekForward }
public enum KnobGesture { SinglePress, DoublePress, TurnRight, TurnLeft, LongPress, DoublePressHold }
public enum ActionKind { None, PlayPause, Next, Previous, VolumeUp, VolumeDown, Mute, RunFile, HoldPrevious, HoldNext,
    SeekForward, HoldSeekBack, HoldSeekForward }
public enum SignalSource { Keyboard, Consumer }
[JsonConverter(typeof(ActionBindingConverter))]
public sealed record ActionBinding(ActionKind Kind, string? File = null, string? Arguments = null)
{
    internal bool RepeatsWhileHeld => Kind is ActionKind.HoldPrevious or ActionKind.HoldNext or ActionKind.HoldSeekBack or ActionKind.HoldSeekForward;

    public MediaAction? Media => Kind switch
    {
        ActionKind.PlayPause => MediaAction.PlayPause,
        ActionKind.Next => MediaAction.Next,
        ActionKind.Previous => MediaAction.Previous,
        ActionKind.VolumeUp => MediaAction.VolumeUp,
        ActionKind.VolumeDown => MediaAction.VolumeDown,
        ActionKind.Mute => MediaAction.Mute,
        ActionKind.HoldPrevious => MediaAction.Previous,
        ActionKind.HoldNext => MediaAction.Next,
        ActionKind.HoldSeekBack => MediaAction.SeekBack,
        ActionKind.SeekForward or ActionKind.HoldSeekForward => MediaAction.SeekForward,
        _ => null
    };
}
internal sealed class ActionBindingConverter : JsonConverter<ActionBinding>
{
    private sealed record StoredBinding(ActionKind Kind, string? File, string? Arguments,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PreviousWhileHeld = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RewindWhileHeld = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VideoSeek = null);

    public override ActionBinding Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var stored = JsonSerializer.Deserialize<StoredBinding>(ref reader, options)
            ?? throw new JsonException("Invalid action binding.");
        // The local preview used this flag before the hold behavior was clarified.
        var repeatPrevious = stored.PreviousWhileHeld || stored.RewindWhileHeld;
        if ((repeatPrevious || stored.VideoSeek != null) && stored.Kind != ActionKind.None ||
            repeatPrevious && stored.VideoSeek != null)
            throw new JsonException("Conflicting action types in one binding.");
        var kind = stored.VideoSeek switch
        {
            "Forward" => ActionKind.SeekForward,
            "BackWhileHeld" => ActionKind.HoldSeekBack,
            "ForwardWhileHeld" => ActionKind.HoldSeekForward,
            null => repeatPrevious ? ActionKind.HoldPrevious : stored.Kind,
            _ => throw new JsonException("Unknown video seek action.")
        };
        return new(kind, stored.File, stored.Arguments);
    }

    public override void Write(Utf8JsonWriter writer, ActionBinding value, JsonSerializerOptions options)
    {
        // v0.4.4 sees an unassigned gesture rather than an unknown enum in a profile or preset.
        var repeatPrevious = value.Kind == ActionKind.HoldPrevious;
        var seek = value.Kind switch
        {
            ActionKind.SeekForward => "Forward",
            ActionKind.HoldSeekBack => "BackWhileHeld",
            ActionKind.HoldSeekForward => "ForwardWhileHeld",
            _ => null
        };
        JsonSerializer.Serialize(writer, new StoredBinding(repeatPrevious || seek != null ? ActionKind.None : value.Kind,
            value.File, value.Arguments, PreviousWhileHeld: repeatPrevious, VideoSeek: seek), options);
    }
}
public sealed record CaptureError(Gesture? ConflictingGesture = null);

public sealed record AppTarget(string ProcessName, string Label, string? MediaId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsAutomaticVideo = false)
{
    internal static AppTarget AutomaticVideo { get; } = new("", "Automatic video", IsAutomaticVideo: true);
    public override string ToString() => Label;
}

public sealed record KnobSignal(ushort VirtualKey, ushort ScanCode, ushort Extended, string Device)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SignalSource Source { get; init; }
    public bool HasDevice => !string.IsNullOrEmpty(Device);

    public bool Matches(KnobSignal other) => Source == other.Source && VirtualKey == other.VirtualKey && Extended == other.Extended &&
        (!HasDevice || !other.HasDevice || ScanCode == other.ScanCode &&
            StringComparer.OrdinalIgnoreCase.Equals(Device, other.Device));

    public string Label => VirtualKey switch
    {
        >= 0x70 and <= 0x87 => $"F{VirtualKey - 0x6F}",
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)VirtualKey).ToString(),
        0xAD => "MEDIA MUTE",
        0xAE => "MEDIA VOL-",
        0xAF => "MEDIA VOL+",
        0xB0 => "MEDIA NEXT",
        0xB1 => "MEDIA PREV",
        0xB3 => "MEDIA PLAY",
        _ => $"VK 0x{VirtualKey:X2}"
    };

    public static bool IsSupportedKey(ushort key) => key is > 0 and < 0xff and not
        (0x10 or 0x11 or 0x12 or 0x5b or 0x5c or >= 0xa0 and <= 0xa5);
}

public sealed class KnobProfile
{
    public int SchemaVersion => ProfileStore.CurrentSchemaVersion;
    // Keep the new gesture out of the legacy Actions dictionary: older versions cannot parse new enum keys.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RepeatNextOnDoubleHold { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionBinding? DoubleHoldAction { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutomaticVideoTarget { get; set; }
    [JsonIgnore]
    internal AppTarget? EffectiveTarget => AutomaticVideoTarget ? AppTarget.AutomaticVideo : Target;
    public AppTarget? Target { get; set; }
    public Dictionary<Gesture, KnobSignal> Signals { get; init; } = new();
    public Dictionary<KnobGesture, ActionBinding> Actions { get; init; } = new()
    {
        [KnobGesture.SinglePress] = new(ActionKind.PlayPause),
        [KnobGesture.DoublePress] = new(ActionKind.Next),
        [KnobGesture.TurnRight] = new(ActionKind.VolumeUp),
        [KnobGesture.TurnLeft] = new(ActionKind.VolumeDown),
        [KnobGesture.LongPress] = new(ActionKind.None)
    };

    public ActionBinding ActionFor(KnobGesture gesture) => gesture == KnobGesture.DoublePressHold
        ? DoubleHoldAction ?? new(RepeatNextOnDoubleHold ? ActionKind.HoldNext : ActionKind.None)
        : Actions.TryGetValue(gesture, out var binding) ? binding : new(ActionKind.None);

    internal void SetActionFor(KnobGesture gesture, ActionBinding binding)
    {
        if (gesture == KnobGesture.DoublePressHold)
        {
            RepeatNextOnDoubleHold = false;
            DoubleHoldAction = binding.Kind == ActionKind.None ? null : binding;
        }
        else Actions[gesture] = binding;
    }

    public bool TryAssign(Gesture gesture, KnobSignal signal, out CaptureError? error)
    {
        if (!TryAssignPreview(gesture, signal, out error)) return false;
        Signals[gesture] = signal;
        return true;
    }

    public bool TryAssignPreview(Gesture gesture, KnobSignal signal, out CaptureError? error)
    {
        if (!KnobSignal.IsSupportedKey(signal.VirtualKey) || signal.VirtualKey == 0x1b)
        {
            error = new();
            return false;
        }
        foreach (var binding in Signals)
        {
            if (binding.Key != gesture && binding.Value.Matches(signal))
            {
                error = new(binding.Key);
                return false;
            }
        }
        error = null;
        return true;
    }

    public Gesture? Recognize(KnobSignal signal)
    {
        foreach (var binding in Signals)
            if (binding.Value.Matches(signal)) return binding.Key;
        return null;
    }
}

internal enum SettingsPart { Profile, Presets, Appearance }

public sealed class ProfileStore(string path)
{
    public const int CurrentSchemaVersion = 1;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed class UnsupportedSchemaException(string message) : JsonException(message);

    public static ProfileStore Default() => ForPortableFolder(AppContext.BaseDirectory);

    public static ProfileStore ForPortableFolder(string directory) => new(Path.Combine(directory, "data", "profile.json"));

    public string DataDirectory => Path.GetDirectoryName(Path.GetFullPath(path))!;

    // Files selected inside data travel with the profile. External program paths remain external.
    public string StoreActionFile(string absolutePath)
    {
        var full = Path.GetFullPath(absolutePath);
        var candidate = Path.GetRelativePath(DataDirectory, full);
        return IsContained(candidate) ? candidate : full;
    }

    public string? ResolveActionFile(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        if (Path.IsPathFullyQualified(file)) return file;
        if (Path.IsPathRooted(file)) return null;
        try
        {
            var full = Path.GetFullPath(file, DataDirectory);
            return IsContained(Path.GetRelativePath(DataDirectory, full)) ? full : null;
        }
        catch (ArgumentException) { return null; }
    }

    private static bool IsContained(string path) => !Path.IsPathRooted(path) && path != ".." &&
        !path.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
        !path.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);

    public KnobProfile Load() => File.Exists(path) ? ParseProfile(File.ReadAllText(path)) : new();

    public void Save(KnobProfile profile) =>
        SaveSetting(SettingsPart.Profile, JsonSerializer.Serialize(profile, Options));

    private string LanguagePath => Path.Combine(DataDirectory, "language.txt");
    private string PresetsPath => Path.Combine(DataDirectory, "presets.json");
    private string AppearancePath => Path.Combine(DataDirectory, "theme.json");

    private static KnobProfile ParseProfile(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Profile must contain an object.");
        if (root.TryGetProperty(nameof(KnobProfile.SchemaVersion), out var schema))
        {
            if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version < 1)
                throw new JsonException("Invalid profile schema version.");
            if (version > CurrentSchemaVersion)
                throw new UnsupportedSchemaException("This profile requires a newer Keyboard Knob version. It was not changed.");
        }
        var profile = root.Deserialize<KnobProfile>(Options);
        if (profile == null || profile.Signals == null || profile.Actions == null ||
            profile.Signals.Any(pair => !Enum.IsDefined(pair.Key) || pair.Value == null || !Enum.IsDefined(pair.Value.Source)) ||
            !ValidActions(profile.Actions) || !ValidDoubleHold(profile.DoubleHoldAction))
            throw new JsonException("Invalid signals or actions in the profile.");
        return profile;
    }

    internal Appearance LoadAppearance() => File.Exists(AppearancePath) ? ParseAppearance(File.ReadAllText(AppearancePath)) : new();

    private static Appearance ParseAppearance(string json)
    {
        var value = JsonSerializer.Deserialize<Appearance>(json, Options);
        if (value == null || !Enum.IsDefined(value.Theme) || !Appearance.TryNormalizeAccent(value.Accent, out var accent))
            throw new JsonException("Invalid appearance settings.");
        return value with { Accent = accent, Font = Enum.IsDefined(value.Font) ? value.Font : ThemeFont.Default };
    }

    internal void SaveAppearance(Appearance value) => SaveSetting(SettingsPart.Appearance, JsonSerializer.Serialize(value, Options));

    public IReadOnlyList<UserActionPreset> LoadPresets() => File.Exists(PresetsPath) ? ParsePresets(File.ReadAllText(PresetsPath)) : [];

    private static IReadOnlyList<UserActionPreset> ParsePresets(string json)
    {
        var presets = JsonSerializer.Deserialize<List<UserActionPreset>>(json, Options);
        if (presets == null || presets.Any(preset => preset == null || preset.Id == Guid.Empty || !UserActionPreset.IsValidName(preset.Name) ||
            preset.Actions == null || !ValidActions(preset.Actions) || !ValidDoubleHold(preset.DoubleHoldAction)) ||
            presets.Select(preset => preset.Id).Distinct().Count() != presets.Count ||
            presets.Select(preset => preset.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != presets.Count)
            throw new JsonException("Invalid or duplicated custom preset.");
        return presets;
    }

    private static bool ValidActions(Dictionary<KnobGesture, ActionBinding> actions) =>
        actions.All(pair => Enum.IsDefined(pair.Key) && pair.Key != KnobGesture.DoublePressHold &&
            pair.Value != null && Enum.IsDefined(pair.Value.Kind) &&
            (!pair.Value.RepeatsWhileHeld ||
                pair.Key == KnobGesture.LongPress && pair.Value.Kind is ActionKind.HoldPrevious or ActionKind.HoldSeekBack));

    private static bool ValidDoubleHold(ActionBinding? binding) =>
        binding == null || binding.Kind is ActionKind.None or ActionKind.HoldNext or ActionKind.HoldSeekForward;

    public void SavePresets(IReadOnlyCollection<UserActionPreset> presets) => SaveSetting(SettingsPart.Presets, JsonSerializer.Serialize(presets, Options));

    private string SettingsPath(SettingsPart part) => part switch
    {
        SettingsPart.Profile => path,
        SettingsPart.Presets => PresetsPath,
        SettingsPart.Appearance => AppearancePath,
        _ => throw new ArgumentOutOfRangeException(nameof(part))
    };

    private static void Validate(SettingsPart part, string json)
    {
        switch (part)
        {
            case SettingsPart.Profile: ParseProfile(json); break;
            case SettingsPart.Presets: ParsePresets(json); break;
            case SettingsPart.Appearance: ParseAppearance(json); break;
            default: throw new ArgumentOutOfRangeException(nameof(part));
        }
    }

    private void SaveSetting(SettingsPart part, string json)
    {
        Validate(part, json);
        var target = SettingsPath(part);
        var backup = target + ".bak";
        if (!File.Exists(target))
        {
            if (!File.Exists(backup)) SaveText(backup, json);
            SaveText(target, json);
            return;
        }
        var replacementBackup = backup;
        try { Validate(part, File.ReadAllText(target)); }
        catch (JsonException ex) when (ex is not UnsupportedSchemaException)
        {
            // An explicit save may replace damaged data, but never discard it or the good backup.
            replacementBackup = ArchivePath(target);
        }
        SaveText(target, json, replacementBackup);
    }

    internal IReadOnlyList<SettingsPart> RecoverableSettings() =>
        Enum.GetValues<SettingsPart>().Where(part => ReadRecovery(part) != null).ToArray();

    internal bool RestoreSetting(SettingsPart part)
    {
        if (ReadRecovery(part) is not { } json) return false;
        var target = SettingsPath(part);
        SaveText(target, json, File.Exists(target) ? ArchivePath(target) : null);
        return true;
    }

    private string? ReadRecovery(SettingsPart part)
    {
        var target = SettingsPath(part);
        var backup = target + ".bak";
        if (!File.Exists(backup)) return null;
        if (File.Exists(target))
        {
            try { Validate(part, File.ReadAllText(target)); return null; }
            catch (UnsupportedSchemaException) { return null; }
            catch (JsonException) { }
        }
        try
        {
            var json = File.ReadAllText(backup);
            Validate(part, json);
            return json;
        }
        catch (JsonException) { return null; }
    }

    private static string ArchivePath(string file) => file + ".damaged-" + Guid.NewGuid().ToString("N");

    public UiLanguage LoadLanguage() => File.Exists(LanguagePath) &&
        File.ReadAllText(LanguagePath).Trim().Equals("en", StringComparison.OrdinalIgnoreCase)
            ? UiLanguage.English : UiLanguage.Russian;

    public void SaveLanguage(UiLanguage language) => SaveText(LanguagePath, language == UiLanguage.Russian ? "ru" : "en");

    internal void WriteBackgroundStatus(BackgroundStatus status)
    {
        try
        {
            var file = Path.Combine(DataDirectory, "background-status.json");
            SaveText(file, JsonSerializer.Serialize(new
            {
                State = status.State.ToString(), status.Detail, VideoSessionFound = status.Video?.HasSession,
                VideoFailure = status.Video is { HasSession: false } video ? video.Failure.ToString() : null,
                ProcessId = Environment.ProcessId, Updated = DateTimeOffset.UtcNow
            }, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void SaveText(string destination, string value, string? backup = null)
    {
        var fullPath = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value);
            if (backup == null) File.Move(temp, fullPath, overwrite: true);
            else File.Replace(temp, fullPath, Path.GetFullPath(backup));
        }
        finally { File.Delete(temp); }
    }
}
