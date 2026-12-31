using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeyboardKnob;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--child-check", var destination, var token])
            {
                File.WriteAllText(destination, token);
                return 0;
            }
            if (args is ["--live-spotify"])
            {
                LiveSpotify().GetAwaiter().GetResult();
                return 0;
            }
            if (args is ["--spotify-vol-up" or "--spotify-vol-down"])
            {
                LiveVolume(args[0] == "--spotify-vol-up" ? MediaAction.VolumeUp : MediaAction.VolumeDown).GetAwaiter().GetResult();
                return 0;
            }
            var directory = Path.Combine(Path.GetTempPath(), "keyboard-knob-smoke-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new ProfileStore(Path.Combine(directory, "profile.json"));
                if (args is ["--preview", var file]) { SavePreview(store, file); return 0; }
                if (args is ["--readme-preview", var readmeFile]) { SavePreview(store, readmeFile, readme: true); return 0; }
                if (args is ["--sakura-preview", var sakuraFile]) { SavePreview(store, sakuraFile, readme: true, sakura: true); return 0; }
                TestPresses();
                TestConsumerInput(store);
                TestPresets(directory);
                TestUserPresets(directory);
                TestPortableFolder(directory);
                TestCustomLaunch(directory);
                TestEditor(store);
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            Console.WriteLine("PASS: theme preview, swatches, color picker, font selection, cancellation, reset and persistence; built-in and personal presets, portable profile relocation, gestures, local program launch, capture, target selection, localization and profiles.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void TestPresses()
    {
        var gate = new PressClassifier();
        Check(gate.KeyDown(0) == null && gate.KeyUp(40) == null && gate.Tick(319) == null &&
            gate.Tick(320) == KnobGesture.SinglePress, "single click is delayed once after release");
        Check(gate.Tick(321) == null, "single does not repeat");
        Check(gate.KeyDown(500) == null && gate.KeyUp(540) == null && gate.KeyDown(660) == null &&
            gate.KeyUp(700) == KnobGesture.DoublePress && gate.Tick(980) == null, "double click emits one gesture without a single");
        Check(gate.KeyDown(1000) == null && gate.Tick(1549) == null && gate.Tick(1550) == KnobGesture.LongPress &&
            gate.Tick(1800) == null && gate.KeyUp(1900) == null, "hold fires once and never emits a single");
        Check(gate.KeyDown(2000) == null && gate.KeyUp(2050) == null && gate.KeyDown(2150) == null &&
            gate.Tick(2700) == KnobGesture.LongPress && gate.KeyUp(2750) == null && gate.Tick(3000) == null,
            "holding a second press emits only hold");
        Check(gate.KeyDown(3100) == null && gate.KeyUp(3800) == KnobGesture.LongPress, "long press still recognized after a delayed poll");
        Check(gate.KeyDown(4000) == null && gate.KeyUp(4040) == null && gate.KeyDown(4320) == KnobGesture.SinglePress &&
            gate.KeyUp(4360) == null && gate.Tick(4640) == KnobGesture.SinglePress, "two separate clicks even when tick runs late");
        Check(gate.KeyDown(5000) == null && gate.KeyUp(5050) == null, "pending click can be cancelled");
        gate.Reset();
        Check(gate.Tick(5600) == null, "calibration or pause clears queued click");
        Check(CustomActionRunner.IsSupportedFile(@"C:\Tools\action.ps1") && CustomActionRunner.IsSupportedFile(@"C:\Tools\action.exe"), "local supported custom files");
        Check(!CustomActionRunner.IsSupportedFile(@"C:\Tools\action.vbs") && !CustomActionRunner.IsSupportedFile(@"\\example\share\app.exe"), "wrong extension and remote path rejected");
    }

    private static void TestConsumerInput(ProfileStore store)
    {
        var input = new ConsumerInput();
        Check(input.Update(1, 1, [0xE2]).SequenceEqual(new[] { ((ushort)0xAD, true) }), "stock HID Mute yields a key down");
        Check(input.Update(1, 1, [0xE2]).Length == 0, "holding Mute does not create repeats");
        Check(input.Update(1, 2, []).Length == 0, "an unrelated report ID does not release Mute");
        Check(input.Update(2, 1, [0xE9]).SequenceEqual(new[] { ((ushort)0xAF, true) }), "unrelated device emits its own edge");
        Check(input.Update(1, 1, []).SequenceEqual(new[] { ((ushort)0xAD, false) }), "empty report yields Mute key up");
        Check(input.Update(1, 1, [0xE2]).Length == 1, "next press is accepted");
        input.RemoveDevice(1);
        Check(input.Update(1, 1, [0xE2]).Length == 1 && input.Update(2, 1, [0xE9]).Length == 0, "disconnect clears only that device");
        Check(input.Update(3, 5, [0x22]).Length == 0, "unrelated consumer usages are ignored");

        var key = new KnobSignal(0xAD, 0, 0, "mock-keyboard");
        var raw = key with { Source = SignalSource.Consumer };
        var profile = new KnobProfile();
        Check(profile.TryAssign(Gesture.Press, raw, out _), "raw Mute can be captured without remapping");
        Check(profile.Recognize(key) == null && profile.Recognize(raw with { Device = "other" }) == null &&
            profile.Recognize(raw) == Gesture.Press, "HID binding is isolated to the captured device and input path");
        var local = new ProfileStore(Path.Combine(store.DataDirectory, "consumer", "profile.json"));
        local.Save(profile);
        Check(local.Load().Recognize(raw) == Gesture.Press, "portable profile remembers the HID source");
        profile.Signals[Gesture.Press] = key;
        local.Save(profile);
        Check(!File.ReadAllText(Path.Combine(local.DataDirectory, "profile.json")).Contains("\"Source\"") &&
            local.Load().Recognize(key) == Gesture.Press, "legacy profiles keep their original keyboard format and behavior");

        using var hotkeys = new GlobalHotkeys(_ => { });
        using var receiver = new RawConsumerInput(hotkeys.Window, background: true, (_, _) => { });
    }

    private static void TestCustomLaunch(string directory)
    {
        Directory.CreateDirectory(directory);
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test process path");
        var marker = Path.Combine(directory, "child result.txt");
        const string Payload = "value with spaces";
        var args = $"--child-check \"{marker}\" \"{Payload}\"";
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args = $"\"{typeof(Program).Assembly.Location}\" {args}";
        CustomActionRunner.Launch(new ActionBinding(ActionKind.RunFile, executable, args));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 3000)
        {
            if (File.Exists(marker) && File.ReadAllText(marker) == Payload) return;
            Thread.Sleep(25);
        }
        Check(false, "custom action launched the local program with arguments containing spaces");
    }

    private static void TestPresets(string directory)
    {
        var cleanPath = Path.Combine(directory, "fresh release");
        var clean = ProfileStore.ForPortableFolder(cleanPath).Load();
        Check(clean.Target == null && clean.Signals.Count == 0, "fresh portable copy has no private app or device data");
        foreach (var preset in Enum.GetValues<ActionPreset>())
        {
            ActionPresets.Apply(clean, preset);
            Check(clean.Target == null && clean.Signals.Count == 0 && !Directory.Exists(cleanPath), "preset does not create data or select an app or device");
            Check(clean.Actions.Count == 5 && clean.Actions.Values.All(action => action.File == null && action.Arguments == null),
                "preset defines five clean actions with no local paths");
        }
    }

    private static void TestUserPresets(string directory)
    {
        var old = Path.Combine(directory, "personal old");
        var moved = Path.Combine(directory, "personal new");
        var store = ProfileStore.ForPortableFolder(old);
        var original = new KnobProfile { Target = new("SampleApp", "SampleApp") };
        original.Signals[Gesture.Press] = new(0x7c, 1, 0, "demo key");
        original.Actions[KnobGesture.LongPress] = new(ActionKind.RunFile, @"scripts\local.ps1", "arg one");
        store.Save(original);
        var preset = UserActionPreset.Capture("Desk", original);
        original.Actions[KnobGesture.LongPress] = new(ActionKind.Mute);
        store.SavePresets([preset]);
        Directory.Move(old, moved);
        var portable = ProfileStore.ForPortableFolder(moved);
        var loaded = portable.LoadPresets().Single();
        var distinct = new KnobProfile { Target = new("AnotherApp", "AnotherApp") };
        loaded.Apply(distinct);
        Check(distinct.Target.ProcessName == "AnotherApp" && distinct.Signals.Count == 0, "personal preset has no target or hardware");
        Check(distinct.ActionFor(KnobGesture.LongPress) == new ActionBinding(ActionKind.RunFile, @"scripts\local.ps1", "arg one"),
            "custom command and relative file path survive personal preset round-trip");
        var updated = loaded.Update(original);
        portable.SavePresets([updated]);
        Check(portable.LoadPresets().Single().Id == preset.Id && portable.LoadPresets().Single().Actions[KnobGesture.LongPress].Kind == ActionKind.Mute,
            "update replaces actions but keeps preset identity");
        portable.SavePresets([]);
        Check(portable.LoadPresets().Count == 0 && portable.Load().Recognize(original.Signals[Gesture.Press]) == Gesture.Press,
            "removing a preset does not modify the active profile");
    }

    private static void TestPortableFolder(string directory)
    {
        var oldRoot = Path.Combine(directory, "portable old");
        var newRoot = Path.Combine(directory, "portable new");
        var original = ProfileStore.ForPortableFolder(oldRoot);
        var relativeFile = Path.Combine("scripts", "test script.ps1");
        var file = Path.Combine(original.DataDirectory, relativeFile);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "# portability fixture");
        Check(original.StoreActionFile(file) == relativeFile, "files inside the portable directory store a relative path");
        var profile = new KnobProfile { Target = new AppTarget("Spotify", "Spotify", "Spotify.exe") };
        profile.Actions[KnobGesture.LongPress] = new(ActionKind.RunFile, relativeFile);
        original.Save(profile);
        original.SaveLanguage(UiLanguage.English);
        Directory.Move(oldRoot, newRoot);
        var relocated = ProfileStore.ForPortableFolder(newRoot);
        var binding = relocated.Load().ActionFor(KnobGesture.LongPress);
        Check(binding.File == relativeFile && File.Exists(relocated.ResolveActionFile(binding.File)), "moving app folder preserves custom action");
        Check(relocated.LoadLanguage() == UiLanguage.English && relocated.Load().Target?.ProcessName == "Spotify", "language and target survive folder relocation");
        Check(relocated.ResolveActionFile(@"..\outside.ps1") == null && relocated.ResolveActionFile(@"C:outside.ps1") == null,
            "relative actions cannot escape portable data");
    }

    private static void TestEditor(ProfileStore store)
    {
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        Check(store.LoadLanguage() == UiLanguage.Russian, "first launch defaults to Russian");
        store.SaveLanguage(UiLanguage.English);
        var fake = new FakeActions();
        var presetProfile = new KnobProfile();
        presetProfile.Actions[KnobGesture.LongPress] = new(ActionKind.VolumeUp);
        store.SavePresets([UserActionPreset.Capture("Test preset", presetProfile)]);
        var w = new MainWindow(fake, store);
        w.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var press = new KnobSignal(0x85, 0x6d, 0, "keyboard-a");
            var left = new KnobSignal(0x86, 0x6e, 0, "keyboard-a");
            var right = new KnobSignal(0x87, 0x76, 0, "keyboard-a");
            w.BeginCapture(Gesture.Press);
            w.CaptureSignal(press);
            Check(w.FindControl<TextBlock>("PressSignal")!.Text == "[ F22 ]", "press captured");
            w.BeginCapture(Gesture.Counterclockwise);
            w.CaptureSignal(press);
            Check(w.FindControl<TextBlock>("LeftSignal")!.Text == "[ UNBOUND ]", "duplicate rejected");
            w.CaptureSignal(left);
            w.BeginCapture(Gesture.Clockwise);
            w.CaptureSignal(right);
            Check(w.FindControl<TextBlock>("RightSignal")!.Text == "[ F24 ]", "right captured");
            var picker = w.FindControl<ComboBox>("TargetPicker")!;
            picker.SelectedItem = fake.Spotify;
            Dispatcher.UIThread.RunJobs();
            var gestures = w.FindControl<StackPanel>("GestureRows")!.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<ComboBox>()).ToArray();
            Check(gestures.Length == 5, "five gesture selectors are present");
            var hold = gestures.Single(c => AutomationProperties.GetAutomationId(c) == "Action_LongPress");
            Check(hold.SelectedItem?.ToString() == "NO ACTION", "hold defaults to no action in previous profiles");
            hold.SelectedItem = hold.ItemsSource!.Cast<object>().Single(item => item.ToString() == "MUTE");
            w.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var saved = store.Load();
            Check(saved.Target == fake.Spotify && saved.Signals.Count == 3, "saved target and signals");
            Check(saved.ActionFor(KnobGesture.LongPress).Kind == ActionKind.Mute && saved.ActionFor(KnobGesture.DoublePress).Kind == ActionKind.Next,
                "gesture actions save independently without changing existing defaults");
            Check(saved.Recognize(press with { Device = "KEYBOARD-A" }) == Gesture.Press, "known hardware recognized");
            Check(saved.Recognize(press with { Device = "keyboard-b" }) == null, "other hardware not recognized");
            w.CaptureSignal(press);
            Check(w.FindControl<TextBlock>("SignalReadout")!.Text!.Contains("PREVIEW ONLY"), "preview text");
            Check(fake.Calls.Count == 0, "calibration and preview don't execute actions");
            w.BeginCapture(Gesture.Press);
            Check(w.ObserveFallback(press with { Device = "", ScanCode = 0 }), "foreground Windows fallback accepted");
            WaitUntil(() => w.FindControl<TextBlock>("SignalReadout")!.Text!.Contains("DEVICE UNKNOWN"));
            w.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fallback = store.Load();
            Check(!fallback.Signals[Gesture.Press].HasDevice, "fallback does not invent a hardware identity");
            Check(fallback.Recognize(press) == Gesture.Press, "captured virtual key still matches device input");
            Check(!fallback.TryAssign(Gesture.Counterclockwise, press, out _), "duplicate unknown-device key rejected");
            w.BeginCapture(Gesture.Press);
            Check(w.ObserveFallback(press with { Device = "" }), "fallback queued while waiting for device input");
            w.CaptureSignal(press);
            Check(w.FindControl<TextBlock>("SignalReadout")!.Text!.Contains("DEVICE INPUT"), "raw input wins if it arrives during the wait");
            w.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.FindControl<WrapPanel>("TestButtons")!.Children.OfType<Button>()
                .Single(b => (string?)b.Tag == "PlayPause").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(fake.Calls is [{ Action: MediaAction.PlayPause }] && fake.Calls[0].Target == fake.Spotify, "one action routed to selected target");
            w.FindControl<Button>("RussianButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(w.FindControl<Button>("SaveButton")!.Content?.ToString() == "[ СОХРАНИТЬ ПРОФИЛЬ ]", "Russian labels after live switch");
            Check(w.FindControl<TextBlock>("SignalReadout")!.Text!.Contains("ЗАПИСАНО"), "status contents update in the selected language");
            Check((picker.SelectedItem as AppTarget)?.Label == "Spotify  [МЕДИА]", "target stays selected and its badge is translated");
            Check(store.LoadLanguage() == UiLanguage.Russian && store.Load().Recognize(press) == Gesture.Press,
                "locale persisted independently of captured profile");
            w.FindControl<Button>("EnglishButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(w.FindControl<Button>("SaveButton")!.Content?.ToString() == "[ SAVE PROFILE ]", "English restored without restart");
            Check(store.LoadLanguage() == UiLanguage.English, "English selection persisted");
            Check(w.FindControl<Button>("OpenDataButton")!.Content?.ToString() == "[ DATA FOLDER ]", "portable data folder button is visible and localized");
            var presets = w.FindControl<ComboBox>("PresetPicker")!;
            presets.SelectedItem = presets.ItemsSource!.Cast<object>().Single(item => item.ToString() == "Music / track control");
            w.FindControl<Button>("ApplyPresetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var updatedHold = w.FindControl<StackPanel>("GestureRows")!.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<ComboBox>())
                .Single(c => AutomationProperties.GetAutomationId(c) == "Action_LongPress");
            Check(updatedHold.SelectedItem?.ToString() == "<< PREV", "applying music preset repopulates the editor");
            Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.Mute, "applying a draft preset doesn't overwrite a saved profile");
            w.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.Previous && store.Load().Target == fake.Spotify &&
                store.Load().Recognize(press) == Gesture.Press, "saving applies only action changes, keeps target and hardware calibration");
            presets.SelectedItem = presets.ItemsSource!.Cast<object>().Single(item => item.ToString() == "My presets / Test preset");
            w.FindControl<Button>("ApplyPresetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var testHold = w.FindControl<StackPanel>("GestureRows")!.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())
                .Single(c => AutomationProperties.GetAutomationId(c) == "Test_LongPress");
            testHold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(fake.Calls.Count == 2 && fake.Calls.Last() == (fake.Spotify, MediaAction.VolumeUp), "gesture test uses draft assignment and selected app");
            Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.Previous, "personal preset test doesn't save a draft");
            TestAppearance(w, store, fake);
        }
        finally { w.Close(); }

        fake.Online = false;
        var offline = new MainWindow(fake, store);
        offline.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Check((offline.FindControl<ComboBox>("TargetPicker")!.SelectedItem as AppTarget)?.Label.EndsWith("[OFFLINE]") == true,
                "saved app displayed when offline");
            Check(offline.FindControl<TextBlock>("PressSignal")!.Text == "[ F22 ]", "saved signal loaded");
        }
        finally { offline.Close(); }
    }

    private static void TestAppearance(MainWindow window, ProfileStore store, FakeActions actions)
    {
        var themePath = Path.Combine(store.DataDirectory, "theme.json");
        var profilePath = Path.Combine(store.DataDirectory, "profile.json");
        var profile = File.ReadAllText(profilePath);
        var original = ((ISolidColorBrush)window.Background!).Color;
        var themeButton = window.FindControl<Button>("ThemeButton")!;
        Window Open()
        {
            themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            return window.OwnedWindows.Single();
        }
        static T Part<T>(Window dialog, string id) where T : Control => dialog.GetVisualDescendants().OfType<T>()
            .Single(control => AutomationProperties.GetAutomationId(control) == id);
        static void Click(Window dialog, string id)
        {
            Part<Button>(dialog, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        Check(original == Color.Parse("#081009") && !File.Exists(themePath), "green default does not write settings");
        var dialog = Open();
        Part<ComboBox>(dialog, "ThemePicker").SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Check(window.ActualThemeVariant == ThemeVariant.Light && dialog.ActualThemeVariant == ThemeVariant.Light &&
            ((ISolidColorBrush)window.Background!).Color != original, "light appears live in both windows");
        Check(Part<ColorPicker>(dialog, "ThemeColorPicker").Color == Color.Parse("#315CA8"), "new theme updates default color in picker");
        Click(dialog, "ThemeSwatch_FF9FD3");
        var fonts = Part<ComboBox>(dialog, "ThemeFont");
        fonts.SelectedItem = "Georgia";
        Dispatcher.UIThread.RunJobs();
        Check(window.FontFamily.Name == "Georgia" && Part<ColorPicker>(dialog, "ThemeColorPicker").Color == Color.Parse("#FF9FD3") &&
            window.Resources["KnobFill"] is ISolidColorBrush pink && pink.Color == Color.Parse("#FF9FD3"), "font and swatch preview without typing");
        Click(dialog, "ThemeDefaultAccent");
        Check(window.FontFamily.Name == "Georgia" && Part<ColorPicker>(dialog, "ThemeColorPicker").Color == Color.Parse("#315CA8"),
            "restoring theme color does not reset the font");
        Click(dialog, "ThemeCancel");
        Check(window.ActualThemeVariant == ThemeVariant.Dark && ((ISolidColorBrush)window.Background!).Color == original &&
            window.FontFamily.Name != "Georgia" && !File.Exists(themePath), "cancel restores prior theme, accent and font without saving");

        dialog = Open();
        Part<ComboBox>(dialog, "ThemePicker").SelectedIndex = 2;
        Part<ComboBox>(dialog, "ThemeFont").SelectedItem = "Verdana";
        Part<ColorPicker>(dialog, "ThemeColorPicker").Color = Color.Parse("#B49AFF");
        Dispatcher.UIThread.RunJobs();
        Click(dialog, "ThemeApply");
        Check(File.ReadAllText(themePath).Contains("#B49AFF") && File.ReadAllText(profilePath) == profile, "accent is canonical and profile is untouched");
        var reopened = new MainWindow(actions, store);
        Check(reopened.RequestedThemeVariant == ThemeVariant.Light && reopened.Resources["KnobFill"] is ISolidColorBrush fill &&
            fill.Color == Color.Parse("#B49AFF") && reopened.FontFamily.Name == "Verdana", "saved theme and font load in a new editor");
        reopened.Close();

        dialog = Open();
        Part<ComboBox>(dialog, "ThemePicker").SelectedIndex = 4;
        Dispatcher.UIThread.RunJobs();
        var left = window.FindControl<SakuraArt>("LeftDecoration")!;
        var right = window.FindControl<SakuraArt>("RightDecoration")!;
        Check(left.IsVisible && right.IsVisible && !left.Alternate && right.Alternate &&
            !left.IsHitTestVisible && !right.IsHitTestVisible, "Sakura shows a full image and a passive close-up");
        Check(left.FindControl<Image>("FullArtwork")?.Source != null && right.FindControl<Image>("CloseupArtwork")?.Source != null &&
            window.FindControl<HyperlinkButton>("SakuraCredit") is { IsVisible: true, NavigateUri.Host: "creativecommons.org" },
            "both Miku views load and show a clickable license credit");
        Click(dialog, "ThemeApply");
        window.Width = 680;
        WaitUntil(() => window.Bounds.Width < 700);
        Check(!left.IsVisible && !right.IsVisible && !window.FindControl<HyperlinkButton>("SakuraCredit")!.IsVisible &&
            ((ISolidColorBrush)window.Background!).Color == Color.Parse("#240F23"),
            "narrow editor keeps Sakura colors but hides the portraits");
        window.Width = 848;
        WaitUntil(() => window.Bounds.Width > 840);
        Check(left.IsVisible && right.IsVisible, "widening editor restores portraits");
        var sakura = new MainWindow(actions, store);
        Check(sakura.FindControl<SakuraArt>("RightDecoration")!.IsVisible, "Sakura portraits restore on new editor");
        sakura.Close();

        dialog = Open();
        Click(dialog, "ThemeReset");
        Check(((ISolidColorBrush)window.Background!).Color == original && window.FontFamily.Name != "Verdana" && !left.IsVisible && !right.IsVisible,
            "reset previews original green and font without portraits");
        Click(dialog, "ThemeApply");
        Check(window.ActualThemeVariant == ThemeVariant.Dark && File.ReadAllText(themePath).Contains("null"), "reset clears the custom accent");
        File.WriteAllText(themePath, """{"Theme":4,"Accent":"#F8798B"}""");
        var legacy = new MainWindow(actions, store);
        Check(legacy.FontFamily.Name == "Segoe UI" && legacy.Resources["KnobFill"] is ISolidColorBrush legacyFill &&
            legacyFill.Color == Color.Parse("#F8798B"), "theme files without fonts keep the palette and use the original default");
        legacy.Close();
        File.WriteAllText(themePath, "{broken");
        var fallback = new MainWindow(actions, store);
        Check(((ISolidColorBrush)fallback.Background!).Color == original, "malformed theme file falls back to green");
        fallback.Close();
    }

    private static async Task LiveSpotify()
    {
        var backend = new WindowsTargetActions();
        var targets = await backend.ListAsync();
        var target = targets.Single(t => t.ProcessName.Equals("Spotify", StringComparison.OrdinalIgnoreCase));
        Check(target.MediaId != null, "detected Spotify media session");
        var absent = await backend.ExecuteAsync(new AppTarget("keyboard-knob-no-such-process", "Offline"), MediaAction.PlayPause);
        Check(absent.Status == ActionStatus.NoTarget, "offline target did not launch");
        Console.WriteLine("PASS: real Windows target list identifies Spotify; offline media command is a no-op.");
    }

    private static async Task LiveVolume(MediaAction action)
    {
        var result = await new WindowsTargetActions().ExecuteAsync(new AppTarget("Spotify", "Spotify", "Spotify.exe"), action);
        Check(result.Status == ActionStatus.AudioUpdated, result.ToString());
        Console.WriteLine($"Updated {result.AudioSessions} audio session(s).");
    }

    private static void SavePreview(ProfileStore store, string path, bool readme = false, bool sakura = false)
    {
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false
        }).SetupWithoutStarting();
        var fake = new FakeActions(readme ? new AppTarget("Demo Player", "Demo Player  [MEDIA]", "demo-player") : null);
        var profile = new KnobProfile { Target = fake.Spotify };
        profile.Signals[Gesture.Press] = new(readme ? (ushort)0x7c : (ushort)0x85, 0x6d, 0, "demo keyboard");
        profile.Signals[Gesture.Counterclockwise] = new(readme ? (ushort)0x7d : (ushort)0x86, 0x6e, 0, "demo keyboard");
        profile.Signals[Gesture.Clockwise] = new(readme ? (ushort)0x7e : (ushort)0x87, 0x76, 0, "demo keyboard");
        if (readme)
        {
            ActionPresets.Apply(profile, ActionPreset.MusicNavigation);
            store.SaveLanguage(UiLanguage.English);
        }
        store.Save(profile);
        if (sakura) File.WriteAllText(Path.Combine(store.DataDirectory, "theme.json"), """{"Theme":4,"Accent":null}""");
        var w = new MainWindow(fake, store);
        if (readme) w.Height = 905;
        w.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("No window frame rendered.");
            frame.Save(path);
        }
        finally { w.Close(); }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + description);
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < 1500)
        {
            Thread.Sleep(15);
            Dispatcher.UIThread.RunJobs();
        }
        Check(condition(), "calibration fallback dispatched");
    }

    private sealed class FakeActions(AppTarget? target = null) : ITargetActions
    {
        public AppTarget Spotify { get; } = target ?? new("Spotify", "Spotify  [MEDIA]", "Spotify.exe");
        public bool Online { get; set; } = true;
        public List<(AppTarget Target, MediaAction Action)> Calls { get; } = new();
        public Task<IReadOnlyList<AppTarget>> ListAsync() => Task.FromResult<IReadOnlyList<AppTarget>>(Online ? [Spotify] : []);
        public Task<ActionResult> ExecuteAsync(AppTarget target, MediaAction action)
        {
            Calls.Add((target, action));
            return Task.FromResult(new ActionResult(ActionStatus.Sent));
        }
    }
}
