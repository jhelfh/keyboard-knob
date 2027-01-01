using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;

namespace KeyboardKnob;

public sealed partial class MainWindow : Window
{
    private readonly ITargetActions _actions;
    private readonly ProfileStore _store;
    private KnobProfile _profile = new();
    private Appearance _appearance = new();
    private Locale _locale = new(UiLanguage.Russian);
    private UiMessage _status = new(TextId.Ready), _readout = new(TextId.NoSignal);
    private BackgroundStatus _backgroundStatus = new(BackgroundState.Incomplete);
    private BackgroundActionFeedback? _lastAction;
    private IReadOnlyList<AppTarget> _availableTargets = [];
    private IReadOnlyList<UserActionPreset> _userPresets = [];
    private RawKeyboard? _keyboard;
    private RawConsumerInput? _consumerCapture;
    private CalibrationKeyboardHook? _hook;
    private Gesture? _armed;
    private int _captureVersion;
    private bool _restoring, _busy, _closed, _personalPresetsWritable = true;
    private readonly bool _nativeCapture;
    private readonly DispatcherTimer _captureTimeout;

    internal event Action<bool>? CalibrationChanged;
    internal event Action? ProfileSaved;
    internal event Action<UiLanguage>? LanguageChanged;

    public MainWindow() : this(new WindowsTargetActions(), ProfileStore.Default(), true) { }

    public MainWindow(ITargetActions actions, ProfileStore store, bool nativeCapture = false)
    {
        _actions = actions;
        _store = store;
        _nativeCapture = nativeCapture;
        InitializeComponent();
        Locale.Validate();
        _captureTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _captureTimeout.Tick += (_, _) => CancelCapture(TextId.CaptureTimeout);
        Opened += OnOpened;
        Closed += (_, _) => { _closed = true; StopCapture(); _keyboard?.Dispose(); };
        Deactivated += (_, _) =>
        {
            _keyboard?.Reset();
            if (_armed != null) CancelCapture(TextId.FocusLost);
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        ApplyLocale();
        try { _appearance = _store.LoadAppearance(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { SetStatus(TextId.ThemeError, ex.Message); }
        ApplyAppearance(_appearance);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try { _locale = new(_store.LoadLanguage()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus(TextId.LanguageError, ex.Message); }
        ApplyLocale();
        if (_nativeCapture && OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } handle)
        {
            try { _keyboard = new RawKeyboard(handle, signal =>
            {
                if (_consumerCapture != null && signal.VirtualKey is >= 0xAD and <= 0xB3)
                    _ = FinishFallbackAsync(signal, _captureVersion, 45);
                else CaptureSignal(signal);
            }); }
            catch (InvalidOperationException ex) { SetReadout(TextId.InputError, ex.Message); }
        }
        try { _profile = _store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { SetStatus(TextId.ProfileError, ex.Message); }
        try { _userPresets = _store.LoadPresets(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { _personalPresetsWritable = false; SetStatus(TextId.PresetError, ex.Message); }
        UpdateSignals();
        UpdateActionRows();
        UpdatePresetPicker();
        UpdateRecoveryButton();
        await RefreshAsync();
    }

    public void BeginCapture(Gesture gesture)
    {
        StopCapture();
        _keyboard?.Reset();
        _armed = gesture;
        CalibrationChanged?.Invoke(true);
        var fallbackAvailable = false;
        if (_nativeCapture && OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } handle)
        {
            try { _consumerCapture = new RawConsumerInput(handle, background: false, (signal, down) =>
            {
                if (down) CaptureSignal(signal);
            }); }
            catch (InvalidOperationException ex) { SetStatus(TextId.InputError, ex.Message); }
            try { _hook = new CalibrationKeyboardHook(handle, ObserveFallback); fallbackAvailable = true; }
            catch (InvalidOperationException ex) { SetStatus(TextId.InputError, ex.Message); }
        }
        if (_nativeCapture && _keyboard == null && _consumerCapture == null && !fallbackAvailable)
        { CancelCapture(TextId.InputUnavailable); return; }
        UpdateSignals();
        SetReadout(TextId.WaitFor, gesture);
        _captureTimeout.Stop();
        _captureTimeout.Start();
        SetStatus(TextId.CaptureReadOnly);
    }

    public bool ObserveFallback(KnobSignal signal)
    {
        if (_armed == null || _nativeCapture && !IsActive) return false;
        if (!_profile.TryAssignPreview(_armed.Value, signal, out var error))
        {
            ShowCaptureError(error);
            return false;
        }
        _ = FinishFallbackAsync(signal, _captureVersion);
        return true;
    }

    private async Task FinishFallbackAsync(KnobSignal signal, int version, int delay = 85)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && _armed != null && version == _captureVersion) CaptureSignal(signal);
        });
    }

    public void CaptureSignal(KnobSignal signal)
    {
        if (!IsActive && _nativeCapture) return;
        if (_armed is { } gesture)
        {
            if (signal.VirtualKey == 0x1b) { CancelCapture(TextId.Cancelled); return; }
            if (!_profile.TryAssign(gesture, signal, out var error)) { ShowCaptureError(error); return; }
            StopCapture();
            UpdateSignals();
            SetReadout(TextId.Captured, gesture, signal, signal.HasDevice ? TextId.DeviceInput : TextId.DeviceUnknown);
            SetStatus(TextId.CapturedStatus);
        }
        else if (_profile.Recognize(signal) is { } matched)
            SetReadout(TextId.Seen, matched, signal, DateTime.Now);
    }

    private void CancelCapture(TextId reason)
    {
        StopCapture();
        UpdateSignals();
        SetReadout(TextId.CaptureIdle);
        SetStatus(reason);
    }

    private void StopCapture()
    {
        var wasArmed = _armed != null;
        _armed = null;
        _captureTimeout.Stop();
        _captureVersion++;
        _hook?.Dispose();
        _hook = null;
        _consumerCapture?.Dispose();
        _consumerCapture = null;
        if (wasArmed) CalibrationChanged?.Invoke(false);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_armed != null && e.Key == Key.Escape)
        {
            CancelCapture(TextId.Cancelled);
            e.Handled = true;
        }
    }

    private void UpdateSignals()
    {
        PressSignal.Text = Describe(Gesture.Press);
        LeftSignal.Text = Describe(Gesture.Counterclockwise);
        RightSignal.Text = Describe(Gesture.Clockwise);
        CapturePress.Content = CaptureCaption(Gesture.Press);
        CaptureLeft.Content = CaptureCaption(Gesture.Counterclockwise);
        CaptureRight.Content = CaptureCaption(Gesture.Clockwise);
    }

    private string CaptureCaption(Gesture gesture) => _locale.Get(_armed == gesture ? TextId.Waiting : TextId.Capture);
    private string Describe(Gesture gesture) => _profile.Signals.TryGetValue(gesture, out var s) ? $"[ {_locale.Signal(s)} ]" : _locale.Get(TextId.Unbound);
    private void SetStatus(TextId id, params object?[] args) { _status = new(id, args); StatusText.Text = "> " + _locale.Format(_status); }
    private void SetReadout(TextId id, params object?[] args) { _readout = new(id, args); SignalReadout.Text = "> " + _locale.Format(_readout); }

    private void ShowCaptureError(CaptureError? error)
    {
        if (error?.ConflictingGesture is { } conflict) SetStatus(TextId.Duplicate, conflict);
        else SetStatus(TextId.UnsupportedKey);
    }

    private void ApplyLocale()
    {
        Title = _locale.Get(TextId.Title);
        HeaderText.Text = _locale.Get(TextId.Header);
        SubtitleText.Text = "> " + _locale.Get(TextId.Subtitle);
        SignalSection.Text = _locale.Get(TextId.SignalMap);
        CaptureHintText.Text = _locale.Get(TextId.CaptureHint);
        PressLabel.Text = "01  " + _locale.Get(TextId.Press);
        LeftLabel.Text = "02  " + _locale.Get(TextId.TurnLeft);
        RightLabel.Text = "03  " + _locale.Get(TextId.TurnRight);
        TargetSection.Text = _locale.Get(TextId.TargetSection);
        TargetPicker.PlaceholderText = _locale.Get(TextId.TargetPlaceholder);
        RefreshTargets.Content = _locale.Get(TextId.Refresh);
        TargetHintText.Text = "> " + _locale.Get(TextId.TargetHint);
        GestureSection.Text = _locale.Get(TextId.GestureSection);
        GestureHint.Text = _locale.Get(TextId.GestureHint);
        UpdatePresetPicker();
        ActionSection.Text = _locale.Get(TextId.ActionSection);
        ActionHintText.Text = "> " + _locale.Get(TextId.ActionHint);
        SaveButton.Content = _locale.Get(TextId.Save);
        ThemeButton.Content = _locale.Get(TextId.Theme);
        OpenDataButton.Content = _locale.Get(TextId.DataFolder);
        ToolTip.SetTip(OpenDataButton, _store.DataDirectory);
        foreach (var button in TestButtons.Children.OfType<Button>())
            if (button.Tag is string data && Enum.TryParse<MediaAction>(data, out var action)) button.Content = _locale.Get(Locale.ActionId(action));
        RussianButton.Classes.Set("primary", _locale.Language == UiLanguage.Russian);
        EnglishButton.Classes.Set("primary", _locale.Language == UiLanguage.English);
        SetStatus(_status.Id, _status.Arguments);
        SetReadout(_readout.Id, _readout.Arguments);
        UpdateBackgroundStatus(_backgroundStatus);
        UpdateLastAction(_lastAction);
        RestoreSettingsButton.Content = _locale.Get(TextId.RestoreSettings);
        UpdateSignals();
        UpdateActionRows();
        UpdateTargets();
    }

    private void Language_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value } || !Enum.TryParse<UiLanguage>(value, out var language) || language == _locale.Language) return;
        _locale = new(language);
        ApplyLocale();
        LanguageChanged?.Invoke(language);
        try { _store.SaveLanguage(language); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus(TextId.LanguageError, ex.Message); }
    }

    private async void Theme_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new AppearanceDialog(_locale, _appearance, ApplyAppearance);
            if (await dialog.ShowDialog<Appearance?>(this) is not { } selected || selected == _appearance) return;
            _store.SaveAppearance(selected);
            _appearance = selected;
            SetStatus(TextId.ThemeSaved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { SetStatus(TextId.ThemeError, ex.Message); }
        finally { ApplyAppearance(_appearance); UpdateRecoveryButton(); }
    }

    private void ApplyAppearance(Appearance appearance) => appearance.Apply(this);

    private Task<T> ShowThemedDialog<T>(Window dialog)
    {
        _appearance.Apply(dialog);
        return dialog.ShowDialog<T>(this);
    }

    private void UpdateTargets()
    {
        _restoring = true;
        try
        {
            var targets = _availableTargets.Select(t => t.Label.EndsWith("[MEDIA]", StringComparison.Ordinal)
                ? t with { Label = $"{t.ProcessName}  [{_locale.Get(TextId.Media)}]" } : t).ToList();
            var auto = AppTarget.AutomaticVideo with { Label = _locale.Get(TextId.AutoVideoTarget) };
            var selected = _profile.AutomaticVideoTarget ? auto :
                targets.FirstOrDefault(t => StringComparer.OrdinalIgnoreCase.Equals(t.ProcessName, _profile.Target?.ProcessName));
            if (selected == null && _profile.Target is { } saved)
            {
                selected = saved with { Label = $"{saved.ProcessName}  [{_locale.Get(TextId.Offline)}]" };
                targets.Insert(0, selected);
            }
            targets.Insert(0, auto);
            TargetPicker.ItemsSource = targets;
            TargetPicker.SelectedItem = selected;
            UpdateTargetHint();
            TestButtons.IsEnabled = selected != null && !_busy;
        }
        finally { _restoring = false; }
    }

    public async Task RefreshAsync()
    {
        RefreshTargets.IsEnabled = false;
        try
        {
            var targets = await _actions.ListAsync();
            if (_closed) return;
            _availableTargets = targets;
            UpdateTargets();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or COMException)
        { if (!_closed) SetStatus(TextId.TargetListError, ex.Message); }
        finally { _restoring = false; if (!_closed) RefreshTargets.IsEnabled = true; }
    }

    private void Capture_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value } && Enum.TryParse<Gesture>(value, out var gesture)) BeginCapture(gesture);
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshAsync();

    private void Target_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_restoring) return;
        if (TargetPicker.SelectedItem is AppTarget { IsAutomaticVideo: true })
            _profile.AutomaticVideoTarget = true;
        else if (TargetPicker.SelectedItem is AppTarget picked)
        {
            _profile.AutomaticVideoTarget = false;
            _profile.Target = _availableTargets.FirstOrDefault(t => StringComparer.OrdinalIgnoreCase.Equals(t.ProcessName, picked.ProcessName)) ?? picked;
        }
        else
        {
            _profile.AutomaticVideoTarget = false;
            _profile.Target = null;
        }
        UpdateTargetHint();
        TestButtons.IsEnabled = _profile.EffectiveTarget != null && !_busy;
        if (_profile.EffectiveTarget is { } target)
            SetStatus(TextId.SelectedTarget, target.IsAutomaticVideo ? TextId.AutoVideoTarget : target.ProcessName);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (!ActionsReadyToSave()) return;
        try { _store.Save(_profile); SetStatus(TextId.Saved); ProfileSaved?.Invoke(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { SetStatus(TextId.SaveError, ex.Message); }
        finally { UpdateRecoveryButton(); }
    }

    private void UpdateRecoveryButton()
    {
        try { RestoreSettingsButton.IsVisible = _store.RecoverableSettings().Count != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RestoreSettingsButton.IsVisible = false; }
    }

    private static string RecoveryName(SettingsPart part) => part switch
    {
        SettingsPart.Profile => "profile.json",
        SettingsPart.Presets => "presets.json",
        _ => "theme.json"
    };

    private async void RestoreSettings_Click(object? sender, RoutedEventArgs e)
    {
        var restored = new List<SettingsPart>();
        try
        {
            var parts = _store.RecoverableSettings();
            if (parts.Count == 0) return;
            var title = _locale.Get(TextId.RestoreSettings);
            var dialog = new PresetDialog(_locale, title,
                _locale.Get(TextId.RestoreSettingsPrompt, string.Join(", ", parts.Select(RecoveryName))), confirmLabel: title);
            if (await ShowThemedDialog<string?>(dialog) == null) return;
            foreach (var part in parts)
            {
                if (!_store.RestoreSetting(part)) continue;
                restored.Add(part);
                switch (part)
                {
                    case SettingsPart.Profile:
                        _profile = _store.Load();
                        CancelCapture(TextId.Cancelled);
                        UpdateActionRows();
                        UpdateTargets();
                        ProfileSaved?.Invoke();
                        break;
                    case SettingsPart.Presets:
                        _userPresets = _store.LoadPresets();
                        _personalPresetsWritable = true;
                        UpdatePresetPicker();
                        break;
                    case SettingsPart.Appearance:
                        _appearance = _store.LoadAppearance();
                        ApplyAppearance(_appearance);
                        break;
                }
            }
            if (restored.Count != 0) SetStatus(TextId.RestoreSettingsDone, string.Join(", ", restored.Select(RecoveryName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { SetStatus(TextId.RestoreSettingsError, ex.Message); }
        finally { UpdateRecoveryButton(); }
    }

    private bool ActionsReadyToSave()
    {
        foreach (var binding in _profile.Actions.Values)
        {
            if (binding.Kind != ActionKind.RunFile) continue;
            var file = _store.ResolveActionFile(binding.File);
            if (CustomActionRunner.IsSupportedFile(file) && File.Exists(file)) continue;
            SetStatus(TextId.ConfigureBeforeSave);
            return false;
        }
        return true;
    }

    private void OpenData_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_store.DataDirectory);
            using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _store.DataDirectory, UseShellExecute = true
            });
            SetStatus(TextId.DataFolderOpened, _store.DataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { SetStatus(TextId.DataFolderError, ex.Message); }
    }

    private sealed record ActionChoice(ActionKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record PresetChoice(ActionPreset? Kind, UserActionPreset? Personal, string Label, TextId Details)
    {
        public override string ToString() => Label;
    }

    private void UpdatePresetPicker(Guid? selectPersonal = null)
    {
        var selected = PresetPicker.SelectedItem as PresetChoice;
        var personalId = selectPersonal ?? selected?.Personal?.Id;
        PresetPicker.PlaceholderText = _locale.Get(TextId.PresetPlaceholder);
        ApplyPresetButton.Content = _locale.Get(TextId.PresetUse);
        SavePresetButton.Content = _locale.Get(TextId.PresetSaveNew);
        UpdatePresetButton.Content = _locale.Get(TextId.PresetUpdate);
        DeletePresetButton.Content = _locale.Get(TextId.PresetDelete);
        List<PresetChoice> presets =
        [
            new(ActionPreset.MusicNavigation, null, _locale.Get(TextId.PresetMusic), TextId.PresetMusicDetails),
            new(ActionPreset.VideoNavigation, null, _locale.Get(TextId.PresetVideo), TextId.PresetVideoDetails),
            new(ActionPreset.MusicMute, null, _locale.Get(TextId.PresetMusicMute), TextId.PresetMusicMuteDetails),
            new(ActionPreset.VolumeOnly, null, _locale.Get(TextId.PresetVolume), TextId.PresetVolumeDetails)
        ];
        presets.AddRange(_userPresets.OrderBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(preset => new PresetChoice(null, preset, $"{_locale.Get(TextId.PresetPersonal)} / {preset.Name}", TextId.PresetPersonalDetails)));
        PresetPicker.ItemsSource = presets;
        PresetPicker.SelectedItem = personalId.HasValue
            ? presets.FirstOrDefault(p => p.Personal?.Id == personalId)
            : selected?.Kind is { } kind ? presets.FirstOrDefault(p => p.Kind == kind) : null;
        UpdatePresetHint();
    }

    private void Preset_Changed(object? sender, SelectionChangedEventArgs e) => UpdatePresetHint();

    private void UpdatePresetHint()
    {
        var selected = PresetPicker.SelectedItem as PresetChoice;
        ApplyPresetButton.IsEnabled = selected != null;
        SavePresetButton.IsEnabled = _personalPresetsWritable;
        UpdatePresetButton.IsEnabled = DeletePresetButton.IsEnabled = _personalPresetsWritable && selected?.Personal != null;
        PresetHintText.Text = _locale.Get(selected?.Details ?? TextId.PresetHint);
    }

    private void ApplyPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (PresetPicker.SelectedItem is not PresetChoice choice) return;
        if (choice.Personal is { } personal) personal.Apply(_profile);
        else if (choice.Kind is { } kind) ActionPresets.Apply(_profile, kind);
        else return;
        UpdateActionRows();
        UpdateTargets();
        SetStatus(TextId.PresetApplied, choice.Label);
    }

    private async void SavePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (!_personalPresetsWritable || !ActionsReadyToSave()) return;
        var dialog = new PresetDialog(_locale, _locale.Get(TextId.PresetName), validateName: name =>
            !UserActionPreset.IsValidName(name) ? _locale.Get(TextId.PresetNameInvalid) :
            _userPresets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? _locale.Get(TextId.PresetNameConflict) : null);
        var input = await ShowThemedDialog<string?>(dialog);
        if (input == null) return;
        var preset = UserActionPreset.Capture(input, _profile);
        if (PersistPresets([.. _userPresets, preset], preset.Id)) SetStatus(TextId.PresetSaved, preset.Name);
    }

    private async void UpdatePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (!_personalPresetsWritable || PresetPicker.SelectedItem is not PresetChoice { Personal: { } preset } || !ActionsReadyToSave()) return;
        var dialog = new PresetDialog(_locale, _locale.Get(TextId.PresetUpdate), _locale.Get(TextId.PresetConfirmUpdate, preset.Name),
            confirmLabel: _locale.Get(TextId.PresetUpdate));
        if (await ShowThemedDialog<string?>(dialog) == null) return;
        if (PersistPresets(_userPresets.Select(p => p.Id == preset.Id ? p.Update(_profile) : p).ToArray(), preset.Id))
            SetStatus(TextId.PresetUpdated, preset.Name);
    }

    private async void DeletePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (!_personalPresetsWritable || PresetPicker.SelectedItem is not PresetChoice { Personal: { } preset }) return;
        var dialog = new PresetDialog(_locale, _locale.Get(TextId.PresetDelete), _locale.Get(TextId.PresetConfirmRemove, preset.Name),
            confirmLabel: _locale.Get(TextId.PresetDelete));
        if (await ShowThemedDialog<string?>(dialog) == null) return;
        if (PersistPresets(_userPresets.Where(p => p.Id != preset.Id).ToArray(), null)) SetStatus(TextId.PresetRemoved, preset.Name);
    }

    private bool PersistPresets(IReadOnlyList<UserActionPreset> replacement, Guid? selected)
    {
        try
        {
            _store.SavePresets(replacement);
            _userPresets = replacement;
            UpdatePresetPicker(selected);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { SetStatus(TextId.PresetError, ex.Message); return false; }
    }

    private void UpdateActionRows()
    {
        var choices = Enum.GetValues<ActionKind>().Select(kind => new ActionChoice(kind, _locale.Get(Locale.BindingId(kind)))).ToArray();
        GestureRows.Children.Clear();
        KnobGesture[] gestures = [KnobGesture.SinglePress, KnobGesture.DoublePress, KnobGesture.DoublePressHold,
            KnobGesture.TurnRight, KnobGesture.TurnLeft, KnobGesture.LongPress];
        foreach (var gesture in gestures)
        {
            var saved = _profile.ActionFor(gesture);
            var label = new TextBlock { Text = _locale.Get(Locale.KnobGestureId(gesture)), VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto,Auto"), ColumnSpacing = 8 };
            var supported = choices.Where(choice => gesture switch
            {
                KnobGesture.DoublePressHold => choice.Kind is ActionKind.None or ActionKind.HoldNext or ActionKind.HoldSeekForward,
                KnobGesture.LongPress => choice.Kind is not (ActionKind.HoldNext or ActionKind.HoldSeekForward),
                _ => choice.Kind is not (ActionKind.HoldPrevious or ActionKind.HoldNext or ActionKind.HoldSeekBack or ActionKind.HoldSeekForward)
            }).ToArray();
            var picker = new ComboBox { ItemsSource = supported, SelectedItem = supported.FirstOrDefault(choice => choice.Kind == saved.Kind), MinWidth = 0 };
            AutomationProperties.SetAutomationId(picker, "Action_" + gesture);
            var configure = new Button { Content = _locale.Get(TextId.ConfigureFile), IsEnabled = saved.Kind == ActionKind.RunFile };
            var test = new Button { Content = _locale.Get(TextId.TestGesture), IsEnabled = saved.Kind != ActionKind.None };
            AutomationProperties.SetAutomationId(test, "Test_" + gesture);
            ToolTip.SetTip(configure, _store.ResolveActionFile(saved.File) ?? _locale.Get(TextId.FilePath));
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is not ActionChoice option) return;
                var previous = _profile.ActionFor(gesture);
                _profile.SetActionFor(gesture, option.Kind == previous.Kind ? previous : new ActionBinding(option.Kind));
                configure.IsEnabled = option.Kind == ActionKind.RunFile;
                test.IsEnabled = option.Kind != ActionKind.None;
                ToolTip.SetTip(configure, _store.ResolveActionFile(_profile.ActionFor(gesture).File) ?? _locale.Get(TextId.FilePath));
                SetStatus(TextId.ActionSelected);
            };
            configure.Click += async (_, _) =>
            {
                if (_profile.ActionFor(gesture) is not { Kind: ActionKind.RunFile } current) return;
                var dialog = new CustomActionDialog(_locale, current with { File = _store.ResolveActionFile(current.File) });
                var binding = await ShowThemedDialog<ActionBinding?>(dialog);
                if (binding == null) return;
                _profile.SetActionFor(gesture, binding with { File = _store.StoreActionFile(binding.File!) });
                ToolTip.SetTip(configure, binding.File);
                SetStatus(TextId.ActionSelected);
            };
            Grid.SetColumn(picker, 1);
            Grid.SetColumn(configure, 2);
            Grid.SetColumn(test, 3);
            test.Click += async (_, _) => await TestBindingAsync(_profile.ActionFor(gesture));
            grid.Children.Add(label);
            grid.Children.Add(picker);
            grid.Children.Add(configure);
            grid.Children.Add(test);
            GestureRows.Children.Add(grid);
        }
    }

    internal void UpdateBackgroundStatus(BackgroundStatus status)
    {
        _backgroundStatus = status;
        var label = status.State switch
        {
            BackgroundState.Active => TextId.BackgroundOn,
            BackgroundState.ActiveConsumer => TextId.BackgroundConsumer,
            BackgroundState.ActiveVideo => TextId.BackgroundVideo,
            BackgroundState.ActiveConsumerVideo => TextId.BackgroundConsumerVideo,
            BackgroundState.Paused => TextId.BackgroundPaused,
            BackgroundState.Calibrating => TextId.BackgroundCalibrating,
            BackgroundState.Incomplete => TextId.BackgroundIncomplete,
            BackgroundState.Unsupported => TextId.BackgroundUnsupported,
            BackgroundState.Conflict => TextId.BackgroundConflict,
            BackgroundState.Error => TextId.BackgroundError,
            _ => TextId.BackgroundExited
        };
        var caption = _locale.Get(label, status.Detail);
        if (status.Video?.ProcessName is { } processName) caption += " / " + processName;
        BackgroundStatusText.Text = "[ " + caption + " ]";
        UpdateTargetHint();
    }

    private void UpdateTargetHint()
    {
        TargetHintText.Text = !_profile.AutomaticVideoTarget ? _locale.Get(TextId.TargetHint) :
            _backgroundStatus.Video switch
            {
                { ProcessName: { } process } => _locale.Get(TextId.AutoVideoFound, process),
                { HasSession: true } => _locale.Get(TextId.AutoVideoUnmapped),
                { Failure: ActionStatus.NoVideoSession } => _locale.Get(TextId.NoVideoSession),
                { Failure: ActionStatus.Ambiguous } => _locale.Get(TextId.Ambiguous),
                { Failure: ActionStatus.Unavailable } => _locale.Get(TextId.AutoVideoUnavailable),
                _ => _locale.Get(TextId.AutoVideoHint)
            };
    }

    internal void UpdateLastAction(BackgroundActionFeedback? feedback)
    {
        _lastAction = feedback;
        var text = feedback == null ? null : _locale.Get(TextId.LastBackgroundAction,
            Locale.KnobGestureId(feedback.Gesture), Locale.BindingId(feedback.Action), _locale.Format(feedback.Result));
        LastActionText.Text = text;
        LastActionText.IsVisible = text != null;
        ToolTip.SetTip(LastActionText, text);
    }

    private async void Test_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string data } && Enum.TryParse<MediaAction>(data, out var action))
            await RunMediaTestAsync(action);
    }

    private async Task TestBindingAsync(ActionBinding binding)
    {
        if (binding.Media is { } media) { await RunMediaTestAsync(media); return; }
        if (binding.Kind != ActionKind.RunFile) { SetStatus(TextId.TestNoAction); return; }
        var file = _store.ResolveActionFile(binding.File);
        if (!CustomActionRunner.IsSupportedFile(file) || !File.Exists(file)) { SetStatus(TextId.InvalidFile); return; }
        var title = _locale.Get(TextId.TestCustomTitle);
        var dialog = new PresetDialog(_locale, title, _locale.Get(TextId.TestCustomConfirm, file, binding.Arguments ?? ""),
            confirmLabel: _locale.Get(TextId.RunFile));
        if (await ShowThemedDialog<string?>(dialog) == null) return;
        try
        {
            CustomActionRunner.Launch(binding with { File = file });
            SetStatus(TextId.CustomStarted, Path.GetFileName(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { SetStatus(TextId.ActionError, ex.Message); }
    }

    private async Task RunMediaTestAsync(MediaAction action)
    {
        if (_busy) return;
        if (_profile.EffectiveTarget is not { } target) { SetStatus(TextId.TestNeedsTarget); return; }
        _busy = true;
        TestButtons.IsEnabled = false;
        try
        {
            var result = await _actions.ExecuteAsync(target, action);
            var message = Locale.MediaResult(result, target);
            SetStatus(message.Id, message.Arguments);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or TimeoutException)
        { SetStatus(TextId.ActionError, ex.Message); }
        finally { _busy = false; if (!_closed) TestButtons.IsEnabled = _profile.EffectiveTarget != null; }
    }
}
