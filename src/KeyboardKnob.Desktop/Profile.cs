using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeyboardKnob;

public enum Gesture { Press, Counterclockwise, Clockwise }
public enum MediaAction { PlayPause, Previous, Next, VolumeDown, Mute, VolumeUp }
public enum KnobGesture { SinglePress, DoublePress, TurnRight, TurnLeft, LongPress }
public enum ActionKind { None, PlayPause, Next, Previous, VolumeUp, VolumeDown, Mute, RunFile }
public enum SignalSource { Keyboard, Consumer }
public sealed record ActionBinding(ActionKind Kind, string? File = null, string? Arguments = null)
{
    public MediaAction? Media => Kind switch
    {
        ActionKind.PlayPause => MediaAction.PlayPause,
        ActionKind.Next => MediaAction.Next,
        ActionKind.Previous => MediaAction.Previous,
        ActionKind.VolumeUp => MediaAction.VolumeUp,
        ActionKind.VolumeDown => MediaAction.VolumeDown,
        ActionKind.Mute => MediaAction.Mute,
        _ => null
    };
}
public sealed record CaptureError(Gesture? ConflictingGesture = null);

public sealed record AppTarget(string ProcessName, string Label, string? MediaId = null)
{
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

    public ActionBinding ActionFor(KnobGesture gesture) => Actions.TryGetValue(gesture, out var binding)
        ? binding : new(ActionKind.None);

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

public sealed class ProfileStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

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

    public KnobProfile Load()
    {
        if (!File.Exists(path)) return new();
        return JsonSerializer.Deserialize<KnobProfile>(File.ReadAllText(path), Options)
            ?? throw new JsonException("Profile must contain an object.");
    }

    public void Save(KnobProfile profile)
        => SaveText(path, JsonSerializer.Serialize(profile, Options));

    private string LanguagePath => Path.Combine(DataDirectory, "language.txt");
    private string PresetsPath => Path.Combine(DataDirectory, "presets.json");
    private string AppearancePath => Path.Combine(DataDirectory, "theme.json");

    internal Appearance LoadAppearance()
    {
        if (!File.Exists(AppearancePath)) return new();
        try
        {
            var value = JsonSerializer.Deserialize<Appearance>(File.ReadAllText(AppearancePath), Options);
            return value != null && Enum.IsDefined(value.Theme) && Appearance.TryNormalizeAccent(value.Accent, out var accent)
                ? value with { Accent = accent, Font = Enum.IsDefined(value.Font) ? value.Font : ThemeFont.Default } : new();
        }
        catch (JsonException) { return new(); }
    }

    internal void SaveAppearance(Appearance value) => SaveText(AppearancePath, JsonSerializer.Serialize(value, Options));

    public IReadOnlyList<UserActionPreset> LoadPresets()
    {
        if (!File.Exists(PresetsPath)) return [];
        var presets = JsonSerializer.Deserialize<List<UserActionPreset>>(File.ReadAllText(PresetsPath), Options);
        if (presets == null || presets.Any(preset => preset == null || preset.Id == Guid.Empty || !UserActionPreset.IsValidName(preset.Name) ||
            preset.Actions == null || preset.Actions.Any(action => action.Value == null || !Enum.IsDefined(action.Value.Kind))) ||
            presets.Select(preset => preset.Id).Distinct().Count() != presets.Count ||
            presets.Select(preset => preset.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != presets.Count)
            throw new JsonException("Invalid or duplicated custom preset.");
        return presets;
    }

    public void SavePresets(IReadOnlyCollection<UserActionPreset> presets) => SaveText(PresetsPath, JsonSerializer.Serialize(presets, Options));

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
                State = status.State.ToString(), status.Detail, ProcessId = Environment.ProcessId, Updated = DateTimeOffset.UtcNow
            }, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void SaveText(string destination, string value)
    {
        var fullPath = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value);
            File.Move(temp, fullPath, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
