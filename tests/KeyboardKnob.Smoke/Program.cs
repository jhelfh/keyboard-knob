using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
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
            if (args is ["--roundtrip-upgrade-fixture", var fixture])
            {
                RoundtripUpgradeFixture(fixture);
                return 0;
            }
            if (args is ["--live-spotify"])
            {
                LiveSpotify().GetAwaiter().GetResult();
                return 0;
            }
            if (args is ["--live-previous-capability"])
            {
                LivePreviousCapability().GetAwaiter().GetResult();
                return 0;
            }
            if (args is ["--live-auto-video"])
            {
                var (id, process, failure) = new WindowsTargetActions().InspectVideoAsync().GetAwaiter().GetResult();
                Console.WriteLine(id == null ? $"No automatic video: {failure}" :
                    $"Automatic video: {id}; application for volume: {process ?? "(not resolved)"}");
                return id == null ? 1 : 0;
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
                if (args is ["--readme-preview-ru", var ruFile]) { SavePreview(store, ruFile, readme: true, language: UiLanguage.Russian); return 0; }
                if (args is ["--sakura-preview", var sakuraFile]) { SavePreview(store, sakuraFile, readme: true, sakura: true); return 0; }
                TestPresses();
                TestVideoSeek();
                TestVideoSelection();
                TestVolumeAdjustment();
                TestBuildVersion();
                TestSingleInstance();
                TestConsumerInput(store);
                TestPresets(directory);
                TestUserPresets(directory);
                TestPortableFolder(directory);
                TestSettingsRecovery(directory);
                TestNavigationPresets(directory);
                TestCustomLaunch(directory);
                TestEditor(store);
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            Console.WriteLine("PASS: music and video presets, held track and seek repeats, seek boundaries, compatible profile format, backup/restore, volume batching, tray handoff, localization, scripts and target selection.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void RoundtripUpgradeFixture(string directory)
    {
        var fixture = Path.GetFullPath(directory);
        if (!File.Exists(Path.Combine(fixture, "upgrade-fixture.marker")))
            throw new InvalidOperationException("Refusing to edit a directory without an upgrade-fixture marker.");
        var store = ProfileStore.ForPortableFolder(fixture);
        string Serialize<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value);
        var profile = store.Load();
        var presets = store.LoadPresets();
        var appearance = store.LoadAppearance();
        var language = store.LoadLanguage();
        store.Save(profile);
        store.SavePresets(presets);
        store.SaveAppearance(appearance);
        Check(Serialize(store.Load()) == Serialize(profile) && Serialize(store.LoadPresets()) == Serialize(presets) &&
            store.LoadAppearance() == appearance && store.LoadLanguage() == language,
            "upgraded settings retain all profile, preset, appearance and language values");
        Console.WriteLine("PASS: preserved profile, presets, theme and language after a candidate-format save.");
    }

    private static void TestBuildVersion()
    {
        var core = new Version(1, 0, 0, 0);
        Version For(string product) => BuildVersion.ForHandoff(core, product);
        Check(For("1.0.0-preview.20") < For("1.0.0-rc.1+abc") &&
            For("1.0.0-rc.2") < For("1.0.0-rc.10") && For("1.0.0-rc.10") < For("1.0.0+xyz"),
            "preview, numeric release-candidate order and stable are distinct in the tray protocol");
        Check(For("1.0.0+abc") == For("1.0.0+def") &&
            For("1.0.0") < BuildVersion.ForHandoff(new Version(1, 0, 1, 0), "1.0.1-preview.1"),
            "build metadata cannot reorder identical versions or hide a later patch");
        Check(For("1.1.0-rc.1") == core && For("1.0.0-custom") == core, "unknown or inconsistent versions keep the assembly version");
    }

    private static void TestSingleInstance()
    {
        var name = @"Local\KeyboardKnob.Smoke." + Guid.NewGuid().ToString("N");
        var older = new Version(0, 4, 3, 0);
        var core = new Version(1, 0, 0, 0);
        var same = BuildVersion.ForHandoff(core, "1.0.0-rc.1");
        var newer = BuildVersion.ForHandoff(core, "1.0.0");
        var instance = SingleInstance.Start(name, same, background: true)!;
        try
        {
            bool Launch(Version version, bool background) =>
                Task.Run(() =>
                {
                    using var next = SingleInstance.Start(name, version, background);
                    return next != null;
                }).GetAwaiter().GetResult();

            Check(!Launch(newer, background: true) && !instance.ShowRequest.WaitOne(0) && !instance.ExitRequest.WaitOne(0),
                "a background launch neither replaces nor shows the current instance");
            Check(!Launch(same, background: false) && instance.ShowRequest.WaitOne(0) && !instance.ExitRequest.WaitOne(0),
                "the same version shows the existing window");
            Check(!Launch(older, background: false) && instance.ShowRequest.WaitOne(0) && !instance.ExitRequest.WaitOne(0),
                "an older version cannot replace the running version");

            var replacement = Task.Run(() =>
            {
                using var next = SingleInstance.Start(name, newer, background: false);
                return next != null;
            });
            Check(instance.ExitRequest.WaitOne(TimeSpan.FromSeconds(5)), "stable requests shutdown of its release candidate");
            Check(!replacement.IsCompleted, "the newer version waits for the old instance to release input");
            instance.Dispose();
            instance = null!;
            Check(replacement.GetAwaiter().GetResult(), "the newer version becomes the sole instance");
        }
        finally { instance?.Dispose(); }

        using var legacy = new Mutex(true, name);
        using var legacyFound = new ManualResetEventSlim();
        var upgrade = Task.Run(() =>
        {
            using var next = SingleInstance.Start(name, same, background: false,
                stopLegacy: version => { legacyFound.Set(); return version == same; });
            return next != null;
        });
        var detected = legacyFound.Wait(TimeSpan.FromSeconds(5));
        legacy.ReleaseMutex();
        Check(detected && upgrade.GetAwaiter().GetResult(), "legacy handoff waits for the pre-protocol instance to exit");
    }

    private static void TestVolumeAdjustment()
    {
        var up = MediaAction.VolumeUp;
        var down = MediaAction.VolumeDown;
        Check(Math.Abs(VolumeAdjustment.One(up).Append(down).Apply(1f) - .97f) < .00001f &&
            Math.Abs(VolumeAdjustment.One(down).Append(up).Apply(0f) - .03f) < .00001f,
            "reversing at the limits is not cancelled as a zero net change");

        var random = new Random(7729);
        for (var trial = 0; trial < 240; trial++)
        {
            var steps = Enumerable.Range(0, random.Next(1, 180)).Select(_ => random.Next(2) == 0 ? up : down).ToArray();
            var batch = steps.Aggregate(default(VolumeAdjustment), (volume, action) => volume.Append(action));
            for (var sample = 0; sample <= 200; sample++)
            {
                var start = sample / 200f;
                var expected = steps.Aggregate(start, (level, action) => Math.Clamp(level + (action == up ? .03f : -.03f), 0f, 1f));
                Check(Math.Abs(batch.Apply(start) - expected) < .00001f, "a batch matches each intermediate volume clamp");
            }
        }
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
        gate.Reset();
        gate.KeyDown(0); gate.KeyUp(40); gate.KeyDown(120);
        Check(gate.Tick(670) == KnobGesture.LongPress && gate.KeyUp(700) == null,
            "a second held press retains legacy behavior when the feature is disabled");
        gate.Reset();
        gate.DetectDoubleHold = true;
        gate.KeyDown(0); gate.KeyUp(40); gate.KeyDown(120);
        Check(gate.Tick(669) == null && gate.Tick(670) == KnobGesture.DoublePressHold &&
            gate.KeyUp(700) == null && gate.Tick(1000) == null,
            "second held press is distinct and never emits either short action");
        Check(gate.KeyDown(5000) == null && gate.KeyUp(5050) == null, "pending click can be cancelled");
        gate.Reset();
        Check(gate.Tick(5600) == null, "calibration or pause clears queued click");
        Check(CustomActionRunner.IsSupportedFile(@"C:\Tools\action.ps1") && CustomActionRunner.IsSupportedFile(@"C:\Tools\action.exe"), "local supported custom files");
        Check(!CustomActionRunner.IsSupportedFile(@"C:\Tools\action.vbs") && !CustomActionRunner.IsSupportedFile(@"\\example\share\app.exe"), "wrong extension and remote path rejected");
    }

    private static void TestVideoSeek()
    {
        static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
        var seek = new VideoSeek();
        using var hold = new CancellationTokenSource();
        using var nextHold = new CancellationTokenSource();
        var now = DateTimeOffset.UtcNow;
        var timeline = new SeekTimeline(S(50), S(10), S(100), now);
        Check(seek.Plan("player", MediaAction.SeekBack, timeline, now, 0, default) == S(40) &&
            seek.Plan("player", MediaAction.SeekForward, timeline, now.AddSeconds(1), 1.5, default) == S(61.5),
            "video seeks 10 seconds from the paused or estimated playing position");
        seek.Remember(hold.Token, "player", MediaAction.SeekForward, timeline, S(60));
        Check(seek.Plan("player", MediaAction.SeekForward, timeline, now, 0, hold.Token) == S(70) &&
            seek.Plan("player", MediaAction.SeekForward, timeline, now, 0, nextHold.Token) == S(60) &&
            seek.Plan("other-player", MediaAction.SeekForward, timeline, now, 0, hold.Token) == S(60),
            "stale timeline continues from the confirmed position only for the same hold and session");
        Check(seek.Plan("player", MediaAction.SeekForward, timeline with { Position = S(20) }, now, 0, hold.Token) == S(30),
            "fresh timeline information replaces the pending estimate");
        Check(seek.Plan("player", MediaAction.SeekBack, timeline with { Position = S(14) }, now, 0, hold.Token) == S(10) &&
            seek.Plan("player", MediaAction.SeekForward, timeline with { Position = S(99) }, now, 0, hold.Token) == S(100) &&
            seek.Plan("player", MediaAction.SeekForward, timeline with { Position = S(100) }, now, 0, hold.Token) == null,
            "seek clamps to the exposed range and stops at the end");
    }

    private static void TestVideoSelection()
    {
        var music = new VideoCandidate("Spotify.exe", true, true, true, false, true);
        var firefox = new VideoCandidate("firefox-window-id", true, false, true, false, false);
        var other = new VideoCandidate("other-video", true, false, true, false, false);
        Check(VideoSessionSelection.Choose([music, firefox]).Index == 1,
            "a seekable browser is selected without matching process name even when Spotify is current");
        Check(VideoSessionSelection.Choose([music, firefox with { Seekable = false }]).Failure == ActionStatus.NoVideoSession,
            "an unsupported video never falls back to playing music");
        Check(VideoSessionSelection.Choose([music, firefox, other with { IsForeground = true }]).Index == 2,
            "the foreground video disambiguates two active videos");
        Check(VideoSessionSelection.Choose([music, firefox, other]).Failure == ActionStatus.Ambiguous,
            "ambiguity does not send a command to a random video");
        Check(VideoSessionSelection.Choose([music, firefox, other with { IsForeground = true }], firefox.Id).Index == 1 &&
            VideoSessionSelection.Choose([music, other], firefox.Id).Failure == ActionStatus.NoVideoSession,
            "a held gesture stays on the initial session and does not jump after it closes");
        Check(!WindowsTargetActions.IsMusicOnly(firefox.Id, reportsMusic: true, () => "firefox") &&
            WindowsTargetActions.IsMusicOnly(music.Id, reportsMusic: false, () => "firefox") &&
            WindowsTargetActions.IsMusicOnly("music-only-app", reportsMusic: true, () => "music-only-app"),
            "Firefox can expose video as Music without admitting Spotify or an unrelated music player");
    }

    private static void TestConsumerInput(ProfileStore store)
    {
        Check(MediaCommandProbe.Decode(new nint(8 << 16)) == 0xAD &&
            MediaCommandProbe.Decode(unchecked(new nint((int)0x800A0000))) == 0xAF &&
            MediaCommandProbe.Decode(new nint(4 << 16)) == 0, "diagnostics map media app commands and ignore other commands");
        var collections = MediaCommandProbe.Collections();
        Check(collections.All(line => !line.Contains('#') && !line.Contains('\\')), "HID inventory excludes paths and device instance IDs");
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
        using var probe = new MediaCommandProbe(hotkeys.Window, (_, _) => { });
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

    private static void TestSettingsRecovery(string directory)
    {
        var store = ProfileStore.ForPortableFolder(Path.Combine(directory, "settings"));
        Directory.CreateDirectory(store.DataDirectory);
        string FileAt(string name) => Path.Combine(store.DataDirectory, name);
        var profileFile = FileAt("profile.json");
        const string legacy = """{"Target":{"ProcessName":"Spotify","Label":"Spotify"},"Signals":{"Press":{"VirtualKey":133,"ScanCode":0,"Extended":0,"Device":""}},"Actions":{"LongPress":{"Kind":7,"File":"scripts/local.ps1"}}}""";
        File.WriteAllText(profileFile, legacy);
        var profile = store.Load();
        Check(profile.Target?.ProcessName == "Spotify" && profile.Signals[Gesture.Press].VirtualKey == 133 &&
            profile.ActionFor(KnobGesture.LongPress).Kind == ActionKind.RunFile && File.ReadAllText(profileFile) == legacy,
            "opening a legacy profile does not rewrite it or change bindings");

        profile.Actions[KnobGesture.LongPress] = new(ActionKind.HoldPrevious);
        profile.RepeatNextOnDoubleHold = true;
        store.Save(profile);
        using (var wire = System.Text.Json.JsonDocument.Parse(File.ReadAllText(profileFile)))
        {
            var value = wire.RootElement.GetProperty("Actions").GetProperty("LongPress");
            Check(wire.RootElement.GetProperty("SchemaVersion").GetInt32() == 1 && value.GetProperty("Kind").GetInt32() == 0 &&
                value.GetProperty("PreviousWhileHeld").GetBoolean() && !value.TryGetProperty("RewindWhileHeld", out _),
                "old releases see no action instead of an unknown action kind");
            Check(wire.RootElement.GetProperty("RepeatNextOnDoubleHold").GetBoolean() &&
                !wire.RootElement.GetProperty("Actions").TryGetProperty(nameof(KnobGesture.DoublePressHold), out _),
                "Next repeat is additive metadata, not an unknown key in the legacy action map");
        }
        Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldPrevious &&
            File.ReadAllText(profileFile + ".bak") == legacy, "new profile round-trips and preserves original bytes in backup");

        var repeatProfile = File.ReadAllText(profileFile);
        File.WriteAllText(profileFile, repeatProfile.Replace("PreviousWhileHeld", "RewindWhileHeld"));
        Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldPrevious, "old local rewind preview migrates to repeated Previous");
        File.WriteAllText(profileFile, repeatProfile);
        store.SavePresets([UserActionPreset.Capture("Previous repeat test", profile)]);
        store.SaveAppearance(new(ThemeKind.Sakura, "#A63469"));
        var committed = File.ReadAllText(profileFile);
        File.WriteAllText(FileAt("presets.json"), "{bad");
        File.Delete(FileAt("theme.json"));
        Check(store.RecoverableSettings().SequenceEqual([SettingsPart.Presets, SettingsPart.Appearance]),
            "missing and damaged settings are recoverable without touching the healthy profile");
        Check(store.RestoreSetting(SettingsPart.Presets) && store.RestoreSetting(SettingsPart.Appearance) &&
            store.LoadPresets().Single().Actions[KnobGesture.LongPress].Kind == ActionKind.HoldPrevious &&
            store.LoadPresets().Single().DoubleHoldAction?.Kind == ActionKind.HoldNext &&
            store.LoadAppearance().Theme == ThemeKind.Sakura && File.ReadAllText(profileFile) == committed,
            "presets and appearance restore independently, including a repeated Previous preset");
        var target = new KnobProfile { RepeatNextOnDoubleHold = true };
        new UserActionPreset(Guid.NewGuid(), "Legacy preset", []).Apply(target);
        Check(target.RepeatNextOnDoubleHold, "an older preset with no new gesture setting does not disable it");
        Check(File.ReadAllText(Directory.GetFiles(store.DataDirectory, "presets.json.damaged-*").Single()) == "{bad",
            "restore archives the damaged original");

        File.WriteAllText(profileFile, """{"Signals":null}""");
        ExpectJsonError(() => store.Load(), "broken profile is not silently activated from a backup");
        Check(store.RestoreSetting(SettingsPart.Profile) && File.ReadAllText(profileFile) == legacy &&
            store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.RunFile, "explicit recovery restores the old binding");

        const string future = """{"SchemaVersion":9001,"newSettings":true}""";
        File.WriteAllText(profileFile, future);
        ExpectJsonError(() => store.Load(), "newer profile schema cannot be loaded by this release");
        ExpectJsonError(() => store.Save(profile), "saving does not overwrite unknown future schema");
        Check(!store.RestoreSetting(SettingsPart.Profile) && File.ReadAllText(profileFile) == future,
            "recovery also leaves future profiles untouched");

        File.WriteAllText(profileFile, legacy);
        File.SetAttributes(profileFile, FileAttributes.ReadOnly);
        try
        {
            try { store.Save(profile); throw new InvalidOperationException("Read-only profile was overwritten."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check(File.ReadAllText(profileFile) == legacy && File.ReadAllText(profileFile + ".bak") == legacy,
                "write failure leaves the existing profile and backup intact");
        }
        finally { File.SetAttributes(profileFile, FileAttributes.Normal); }

        static void ExpectJsonError(Action operation, string description)
        {
            var rejected = false;
            try { operation(); }
            catch (System.Text.Json.JsonException) { rejected = true; }
            Check(rejected, description);
        }
    }

    private static void TestNavigationPresets(string directory)
    {
        var store = ProfileStore.ForPortableFolder(Path.Combine(directory, "new-presets"));
        var target = new AppTarget("player", "Player");
        var press = new KnobSignal(0x84, 0, 0, "test");
        var profile = new KnobProfile { Target = target, Signals = new() { [Gesture.Press] = press } };
        ActionPresets.Apply(profile, ActionPreset.MusicNavigation);
        Check(profile.ActionFor(KnobGesture.SinglePress).Kind == ActionKind.PlayPause &&
            profile.ActionFor(KnobGesture.DoublePress).Kind == ActionKind.Next &&
            profile.ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldPrevious &&
            profile.ActionFor(KnobGesture.DoublePressHold).Kind == ActionKind.HoldNext,
            "music preset matches the Spotify profile");
        ActionPresets.Apply(profile, ActionPreset.VideoNavigation);
        Check(profile.ActionFor(KnobGesture.SinglePress).Kind == ActionKind.PlayPause &&
            profile.ActionFor(KnobGesture.DoublePress).Kind == ActionKind.SeekForward &&
            profile.ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldSeekBack &&
            profile.ActionFor(KnobGesture.DoublePressHold).Kind == ActionKind.HoldSeekForward &&
            profile.ActionFor(KnobGesture.TurnLeft).Kind == ActionKind.VolumeDown &&
            profile.ActionFor(KnobGesture.TurnRight).Kind == ActionKind.VolumeUp &&
            profile.AutomaticVideoTarget && profile.EffectiveTarget?.IsAutomaticVideo == true &&
            profile.Target == target && profile.Signals[Gesture.Press] == press, "video preset opts into automatic video and preserves calibration and saved app");
        store.Save(profile);
        store.SavePresets([UserActionPreset.Capture("Video", profile)]);
        using var wire = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(store.DataDirectory, "profile.json")));
        Check(wire.RootElement.GetProperty("Actions").GetProperty("DoublePress").GetProperty("Kind").GetInt32() == 0 &&
            wire.RootElement.GetProperty("Actions").GetProperty("LongPress").GetProperty("Kind").GetInt32() == 0 &&
            !wire.RootElement.GetProperty("Actions").TryGetProperty(nameof(KnobGesture.DoublePressHold), out _),
            "older releases read video bindings as unassigned without rejecting the profile");
        var roundTrip = store.Load();
        var preset = store.LoadPresets().Single();
        preset.Apply(profile);
        Check(roundTrip.ActionFor(KnobGesture.DoublePress).Kind == ActionKind.SeekForward &&
            profile.ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldSeekBack &&
            profile.ActionFor(KnobGesture.DoublePressHold).Kind == ActionKind.HoldSeekForward && profile.AutomaticVideoTarget,
            "both storage formats round-trip the video actions");
        ActionPresets.Apply(profile, ActionPreset.MusicNavigation);
        Check(!profile.AutomaticVideoTarget && profile.EffectiveTarget == target, "the music preset returns to the saved manual app");
    }

    private static void TestEditor(ProfileStore store)
    {
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        TestBackgroundFeedback(new ProfileStore(Path.Combine(store.DataDirectory, "feedback", "profile.json")));
        TestBackgroundQueue(new ProfileStore(Path.Combine(store.DataDirectory, "queue", "profile.json")));
        TestHeldPrevious(new ProfileStore(Path.Combine(store.DataDirectory, "previous-repeat", "profile.json")));
        TestHeldVideo(new ProfileStore(Path.Combine(store.DataDirectory, "video-repeat", "profile.json")));
        TestAutomaticVideoStatus(new ProfileStore(Path.Combine(store.DataDirectory, "video-status", "profile.json")));
        TestRecoveryDialog(new ProfileStore(Path.Combine(store.DataDirectory, "recovery-ui", "profile.json")));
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
            Check(gestures.Length == 6, "six gesture selectors are present");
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
            Check(updatedHold.SelectedItem?.ToString() == "PREVIOUS TRACK (REPEAT)", "applying music preset repopulates the editor");
            Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.Mute, "applying a draft preset doesn't overwrite a saved profile");
            w.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldPrevious && store.Load().Target == fake.Spotify &&
                store.Load().Recognize(press) == Gesture.Press, "saving applies only action changes, keeps target and hardware calibration");
            presets.SelectedItem = presets.ItemsSource!.Cast<object>().Single(item => item.ToString() == "My presets / Test preset");
            w.FindControl<Button>("ApplyPresetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var testHold = w.FindControl<StackPanel>("GestureRows")!.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())
                .Single(c => AutomationProperties.GetAutomationId(c) == "Test_LongPress");
            testHold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(fake.Calls.Count == 2 && fake.Calls.Last() == (fake.Spotify, MediaAction.VolumeUp), "gesture test uses draft assignment and selected app");
            Check(store.Load().ActionFor(KnobGesture.LongPress).Kind == ActionKind.HoldPrevious, "personal preset test doesn't save a draft");
            TestAppearance(w, store, fake);
            var doubleHold = w.FindControl<StackPanel>("GestureRows")!.Children.OfType<Grid>()
                .SelectMany(row => row.Children.OfType<ComboBox>())
                .Single(c => AutomationProperties.GetAutomationId(c) == "Action_DoublePressHold");
            doubleHold.SelectedItem = doubleHold.ItemsSource!.Cast<object>().Single(item => item.ToString() == "FORWARD 10 SEC (REPEAT)");
            Check(store.Load().ActionFor(KnobGesture.DoublePressHold).Kind == ActionKind.HoldNext, "new gesture stays a draft until saved");
            w.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(store.Load().ActionFor(KnobGesture.DoublePressHold).Kind == ActionKind.HoldSeekForward,
                "the new editor row persists without rewriting other gestures");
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

    private static void TestBackgroundFeedback(ProfileStore store)
    {
        store.SaveLanguage(UiLanguage.English);
        var fake = new FakeActions();
        var profile = new KnobProfile
        {
            Target = fake.Spotify,
            Actions = new() { [KnobGesture.TurnRight] = new(ActionKind.VolumeUp) },
            Signals = new() { [Gesture.Clockwise] = new(0x7C, 0, 0, "") }
        };
        store.Save(profile);
        using var controller = new BackgroundController(fake, store);
        controller.Reload();
        Check(controller.Status.State == BackgroundState.Active, "feedback test profile is active");
        var observed = new List<BackgroundActionFeedback?>();
        controller.ActionChanged += observed.Add;
        var w = new MainWindow(fake, store);
        w.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var statusText = w.FindControl<TextBlock>("BackgroundStatusText")!;
            var actionText = w.FindControl<TextBlock>("LastActionText")!;
            w.UpdateBackgroundStatus(controller.Status);
            controller.Changed += w.UpdateBackgroundStatus;
            controller.ActionChanged += w.UpdateLastAction;
            Check(!actionText.IsVisible, "empty feedback row is hidden");
            var cases = new (ActionStatus Status, TextId Message)[]
            {
                (ActionStatus.Sent, TextId.ActionSent), (ActionStatus.AudioUpdated, TextId.AudioUpdated),
                (ActionStatus.NoTarget, TextId.NoTarget), (ActionStatus.NoStream, TextId.NoStream),
                (ActionStatus.NoMedia, TextId.NoMedia), (ActionStatus.Ambiguous, TextId.Ambiguous),
                (ActionStatus.Unavailable, TextId.Unavailable), (ActionStatus.Declined, TextId.Declined)
            };
            foreach (var (status, message) in cases)
            {
                fake.Execute = () => Task.FromResult(new ActionResult(status, AudioSessions: 2));
                controller.OnHotkey(Gesture.Clockwise);
                Check(controller.LastAction is { Gesture: KnobGesture.TurnRight, Action: ActionKind.VolumeUp } feedback &&
                    feedback.Result.Id == message && actionText.IsVisible &&
                    actionText.Text!.Contains(new Locale(UiLanguage.English).Format(feedback.Result)),
                    $"background gesture publishes {status} in its own row");
            }
            Check(statusText.Text!.Contains("BACKGROUND ACTIVE") && controller.Status.State == BackgroundState.Active,
                "an action outcome does not turn off capture or replace its status");
            w.FindControl<Button>("RussianButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(actionText.Text!.Contains("Последний жест") && actionText.Text!.Contains("Плеер не принял"),
                "last gesture re-translates without another action");
            fake.Execute = () => Task.FromException<ActionResult>(new TimeoutException("Test timeout"));
            controller.OnHotkey(Gesture.Clockwise);
            Check(controller.LastAction?.Result.Id == TextId.ActionError && actionText.Text!.Contains("Test timeout") &&
                controller.Status.State == BackgroundState.Active, "execution errors stay in the action row");

            var pending = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.Execute = () => pending.Task;
            Dispatcher.UIThread.Post(() => controller.OnHotkey(Gesture.Clockwise));
            Dispatcher.UIThread.RunJobs();
            controller.SetEnabled(false);
            Check(controller.LastAction == null && !actionText.IsVisible, "pausing clears previous feedback");
            controller.SetEnabled(true);
            fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.NoStream));
            controller.OnHotkey(Gesture.Clockwise);
            observed.Clear();
            pending.SetResult(new(ActionStatus.AudioUpdated));
            WaitUntil(() => controller.LastAction?.Result.Id == TextId.NoStream);
            Check(observed is [{ Result.Id: TextId.NoStream }],
                "late completion from before the pause is not published after resuming");
        }
        finally
        {
            controller.Changed -= w.UpdateBackgroundStatus;
            controller.ActionChanged -= w.UpdateLastAction;
            w.Close();
        }
    }

    private static void TestBackgroundQueue(ProfileStore store)
    {
        var fake = new FakeActions();
        store.Save(new KnobProfile
        {
            Target = fake.Spotify,
            Actions = new()
            {
                [KnobGesture.SinglePress] = new(ActionKind.PlayPause),
                [KnobGesture.TurnRight] = new(ActionKind.VolumeUp),
                [KnobGesture.TurnLeft] = new(ActionKind.VolumeDown)
            },
            Signals = new()
            {
                [Gesture.Press] = new(0x7C, 0, 0, ""),
                [Gesture.Clockwise] = new(0x7D, 0, 0, ""),
                [Gesture.Counterclockwise] = new(0x7E, 0, 0, "")
            }
        });
        using var controller = new BackgroundController(fake, store);
        controller.Reload();
        Check(controller.Status.State == BackgroundState.Active, "queue test profile is active");
        var first = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Execute = () => first.Task;
        Dispatcher.UIThread.Post(() => controller.QueueGesture(KnobGesture.TurnRight));
        Dispatcher.UIThread.RunJobs();
        for (var i = 0; i < 45; i++) controller.QueueGesture(KnobGesture.TurnRight);
        for (var i = 0; i < 5; i++) controller.QueueGesture(KnobGesture.TurnLeft);
        controller.QueueGesture(KnobGesture.SinglePress);
        for (var i = 0; i < 40; i++) controller.QueueGesture(KnobGesture.TurnLeft);
        for (var i = 0; i < 2; i++) controller.QueueGesture(KnobGesture.TurnRight);
        Check(fake.Calls.Count == 1 && controller.LastAction == null, "over 32 rotations wait without overflowing the queue");
        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.AudioUpdated, 1));
        first.SetResult(new(ActionStatus.AudioUpdated, 1));
        WaitUntil(() => fake.Calls.Count == 4);
        Check(fake.Calls.Select(call => call.Action).SequenceEqual(
            [MediaAction.VolumeUp, MediaAction.VolumeDown, MediaAction.PlayPause, MediaAction.VolumeUp]),
            "one batch runs before pause and another after it, without reordering");
        Check(fake.Adjustments[1] is { } before && Math.Abs(before.Apply(.5f) - .85f) < .00001f &&
            fake.Adjustments[2] == null && fake.Adjustments[3] is { } after && Math.Abs(after.Apply(.5f) - .06f) < .00001f,
            "both merged runs retain every effective step, including changes of direction");

        var blocked = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Execute = () => blocked.Task;
        Dispatcher.UIThread.Post(() => controller.QueueGesture(KnobGesture.SinglePress));
        Dispatcher.UIThread.RunJobs();
        for (var i = 0; i <= BackgroundController.PendingLimit; i++) controller.QueueGesture(KnobGesture.SinglePress);
        Check(controller.LastAction?.Result.Id == TextId.ActionQueueFull,
            "overflow of non-mergeable commands is surfaced rather than silently discarded");
        controller.SetEnabled(false);
        controller.SetEnabled(true);
        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.NoStream));
        controller.QueueGesture(KnobGesture.TurnRight);
        blocked.SetResult(new(ActionStatus.Sent));
        WaitUntil(() => controller.LastAction?.Result.Id == TextId.NoStream);
        Check(fake.Calls.Count == 6 && fake.Calls[^1].Action == MediaAction.VolumeUp,
            "pausing clears the blocked command backlog before a new gesture");
    }

    private static void TestHeldPrevious(ProfileStore store)
    {
        var fake = new FakeActions();
        store.Save(new KnobProfile
        {
            Target = fake.Spotify,
            RepeatNextOnDoubleHold = true,
            Actions = new()
            {
                [KnobGesture.SinglePress] = new(ActionKind.PlayPause),
                [KnobGesture.LongPress] = new(ActionKind.HoldPrevious),
                [KnobGesture.DoublePress] = new(ActionKind.Next),
                [KnobGesture.TurnRight] = new(ActionKind.VolumeUp)
            },
            Signals = new()
            {
                [Gesture.Press] = new KnobSignal(0xB2, 0, 0, "test-hid") { Source = SignalSource.Consumer },
                [Gesture.Clockwise] = new(0x7D, 0, 0, "")
            }
        });
        long now = 0;
        using var controller = new BackgroundController(fake, store, () => now);
        controller.Reload();
        Check(controller.Status.State == BackgroundState.ActiveConsumer, "hold and turn profile is active");
        void MoveTime(long time) { now = time; controller.TickPress(now); }
        void Down(long time) { now = time; controller.HandlePressEdge(true, now); }
        void Up(long time) { now = time; controller.HandlePressEdge(false, now); }
        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.Sent));

        Down(0);
        MoveTime(549);
        Check(fake.Calls.Count == 0, "Previous repeat waits for the hold threshold");
        MoveTime(550);
        MoveTime(899);
        MoveTime(900);
        Check(fake.Calls.Select(call => call.Action).SequenceEqual([MediaAction.Previous, MediaAction.Previous]),
            "holding the knob sends repeated Previous track commands, not seek commands");
        Up(910);
        MoveTime(2000);
        Check(fake.Calls.Count == 2 && fake.Tokens.All(token => token.IsCancellationRequested),
            "releasing the knob stops repeating and cancels pending requests");

        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.Sent));
        Down(2100);
        Up(2150);
        MoveTime(2430);
        Check(fake.Calls.Count == 3 && fake.Calls[^1].Action == MediaAction.PlayPause, "a short press still pauses playback");

        var blocked = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Execute = () => blocked.Task;
        Dispatcher.UIThread.Post(() => controller.QueueGesture(KnobGesture.TurnRight));
        Dispatcher.UIThread.RunJobs();
        Down(3000);
        MoveTime(3550);
        Up(3600);
        blocked.SetResult(new(ActionStatus.AudioUpdated, 1));
        WaitUntil(() => controller.LastAction?.Result.Id == TextId.AudioUpdated);
        Check(fake.Calls.Count == 4 && fake.Calls[^1].Action == MediaAction.VolumeUp,
            "a released hold cannot leave a Previous track request behind a blocked command");

        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.Unavailable));
        Down(4000);
        MoveTime(4550);
        MoveTime(7000);
        Check(fake.Calls.Count == 5 && controller.LastAction?.Result.Id == TextId.Unavailable,
            "unsupported Previous yields visible feedback and does not retry during the same hold");
        Up(7010);

        var slowPrevious = new TaskCompletionSource<ActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Execute = () => slowPrevious.Task;
        Down(8000);
        Dispatcher.UIThread.Post(() => MoveTime(8550));
        Dispatcher.UIThread.RunJobs();
        MoveTime(9600);
        Check(fake.Calls.Count == 6, "a slow Previous command never stacks further repeats");
        controller.SetEnabled(false);
        Check(fake.Tokens[^1].IsCancellationRequested, "pausing input cancels the in-flight hold token");
        controller.SetEnabled(true);
        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.AudioUpdated));
        controller.QueueGesture(KnobGesture.TurnRight);
        slowPrevious.SetResult(new(ActionStatus.Sent));
        WaitUntil(() => controller.LastAction?.Result.Id == TextId.AudioUpdated);
        Check(fake.Calls.Count == 7 && fake.Calls[^1].Action == MediaAction.VolumeUp, "a late Previous does not restart after resuming");

        fake.Execute = () => Task.FromResult(new ActionResult(ActionStatus.Sent));
        Down(10000); Up(10035); Down(10120);
        MoveTime(10669);
        Check(fake.Calls.Count == 7, "the second press counts its own hold duration");
        MoveTime(10670); MoveTime(11020); Up(11100); MoveTime(11600);
        Check(fake.Calls.Skip(7).Select(call => call.Action).SequenceEqual([MediaAction.Next, MediaAction.Next]) &&
            controller.LastAction?.Gesture == KnobGesture.DoublePressHold &&
            fake.Tokens.Skip(7).All(token => token.IsCancellationRequested),
            "the held second press repeats Next and release stops the repeat");
        Down(12000); Up(12035); Down(12120); Up(12155); MoveTime(13000);
        Check(fake.Calls.Count == 10 && fake.Calls[^1].Action == MediaAction.Next &&
            controller.LastAction?.Gesture == KnobGesture.DoublePress && !fake.Tokens[^1].CanBeCanceled,
            "two short clicks still dispatch a single ordinary Next");
    }

    private static void TestHeldVideo(ProfileStore store)
    {
        var fake = new FakeActions { Execute = () => Task.FromResult(new ActionResult(ActionStatus.SeekUpdated)) };
        var profile = new KnobProfile
        {
            Signals = new()
            {
                [Gesture.Press] = new(0x7C, 0, 0, ""),
                [Gesture.Counterclockwise] = new(0x7D, 0, 0, ""),
                [Gesture.Clockwise] = new(0x7E, 0, 0, "")
            }
        };
        ActionPresets.Apply(profile, ActionPreset.VideoNavigation);
        store.Save(profile);
        using var controller = new BackgroundController(fake, store);
        controller.Reload();
        Check(controller.Status.State == BackgroundState.ActiveVideo, "video preset can run without a saved app");
        controller.HandlePressEdge(true, 0);
        controller.HandlePressEdge(false, 40);
        controller.HandlePressEdge(true, 120);
        controller.HandlePressEdge(false, 160);
        Check(fake.Calls.Count == 1 && fake.Calls[0].Action == MediaAction.SeekForward, "short double makes one forward seek");
        controller.HandlePressEdge(true, 500);
        controller.TickPress(1050);
        controller.TickPress(1400);
        controller.HandlePressEdge(false, 1410);
        controller.HandlePressEdge(true, 2000);
        controller.HandlePressEdge(false, 2040);
        controller.HandlePressEdge(true, 2120);
        controller.TickPress(2670);
        controller.TickPress(3020);
        controller.HandlePressEdge(false, 3030);
        controller.TickPress(3500);
        Check(fake.Calls.Select(call => call.Action).SequenceEqual(
            [MediaAction.SeekForward, MediaAction.SeekBack, MediaAction.SeekBack, MediaAction.SeekForward, MediaAction.SeekForward]) &&
            fake.Calls.All(call => call.Target.IsAutomaticVideo) &&
            fake.Tokens.Skip(1).All(token => token.IsCancellationRequested),
            "long holds repeat backward and double-holds forward; neither continues after release");
    }

    private static void TestAutomaticVideoStatus(ProfileStore store)
    {
        var fake = new FakeActions { ResolveVideo = _ => Task.FromResult(new AutomaticVideoResolution(true, "firefox")) };
        var profile = new KnobProfile
        {
            Target = fake.Spotify,
            AutomaticVideoTarget = true,
            Signals = new() { [Gesture.Clockwise] = new(0x7C, 0, 0, "") },
            Actions = new() { [KnobGesture.TurnRight] = new(ActionKind.VolumeUp) }
        };
        store.SaveLanguage(UiLanguage.English);
        store.Save(profile);
        using var controller = new BackgroundController(fake, store);
        controller.Reload();
        var window = new MainWindow(fake, store);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            void ShowStatus() => window.UpdateBackgroundStatus(controller.Status);
            ShowStatus();
            var hint = window.FindControl<TextBlock>("TargetHintText")!;
            var picker = window.FindControl<ComboBox>("TargetPicker")!;
            Check(hint.Text!.Contains("firefox") && picker.SelectedItem is AppTarget { IsAutomaticVideo: true },
                "auto mode shows the resolved process without changing the saved target");
            fake.ResolveVideo = _ => Task.FromResult(new AutomaticVideoResolution(true, "msedge"));
            controller.RefreshAutomaticVideoAsync().GetAwaiter().GetResult();
            ShowStatus();
            Check(hint.Text!.Contains("msedge") && store.Load().Target == fake.Spotify,
                "switching the live video updates only the displayed process, not the pinned music target");
            fake.ResolveVideo = _ => Task.FromResult(new AutomaticVideoResolution(false, null, ActionStatus.NoVideoSession));
            controller.RefreshAutomaticVideoAsync().GetAwaiter().GetResult();
            ShowStatus();
            Check(hint.Text!.Contains("No video session") && controller.Status.Detail == null,
                "closing the video clears the previous process");

            var pending = new TaskCompletionSource<AutomaticVideoResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.ResolveVideo = _ => pending.Task;
            Task? probe = null;
            Dispatcher.UIThread.Post(() => probe = controller.RefreshAutomaticVideoAsync());
            Dispatcher.UIThread.RunJobs();
            Check(probe != null && !probe.IsCompleted, "test started a pending video probe");
            controller.SetEnabled(false);
            pending.SetResult(new(true, "stale"));
            WaitUntil(() => probe!.IsCompleted);
            Check(controller.Status.State == BackgroundState.Paused && controller.Status.Video == null,
                "a late probe cannot revive auto routing after pause");
        }
        finally { window.Close(); }
    }

    private static void TestRecoveryDialog(ProfileStore store)
    {
        var fake = new FakeActions();
        store.SaveLanguage(UiLanguage.English);
        store.Save(new KnobProfile { Target = fake.Spotify, Signals = new() { [Gesture.Press] = new(0x85, 0, 0, "") } });
        var file = Path.Combine(store.DataDirectory, "profile.json");
        File.WriteAllText(file, "{broken");
        var w = new MainWindow(fake, store);
        var activated = 0;
        w.ProfileSaved += () => activated++;
        w.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var button = w.FindControl<Button>("RestoreSettingsButton")!;
            Check(button.IsVisible && activated == 0 && File.ReadAllText(file) == "{broken",
                "recovery is offered but does not silently activate bindings");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var dialog = w.OwnedWindows.Single();
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(activated == 0 && File.ReadAllText(file) == "{broken", "cancelling recovery does not alter settings");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            w.OwnedWindows.Single().GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(activated == 1 && !button.IsVisible && store.Load().Target == fake.Spotify &&
                w.FindControl<TextBlock>("PressSignal")!.Text == "[ F22 ]", "confirmed recovery restores and activates the profile");
        }
        finally { w.Close(); }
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
        Check(Part<ColorPicker>(dialog, "ThemeColorPicker").Color == Color.Parse("#B49AFF"),
            "changing to Sakura preserves a custom accent");
        Click(dialog, "ThemeDefaultAccent");
        Check(window.ActualThemeVariant == ThemeVariant.Light && dialog.ActualThemeVariant == ThemeVariant.Light &&
            ((ISolidColorBrush)window.Background!).Color == Color.Parse("#FFF0F6") &&
            Part<ColorPicker>(dialog, "ThemeColorPicker").Color == Color.Parse("#A63469"),
            "Sakura previews a light pink palette and rose accent in both windows");
        var sakuraAccent = ((ISolidColorBrush)window.Resources["KnobAccent"]!).Color;
        var sakuraPanel = ((ISolidColorBrush)window.Resources["KnobPanel"]!).Color;
        Check(Appearance.Contrast(sakuraAccent, sakuraPanel) >= 4.5, "Sakura section labels remain readable");
        Check(!window.GetVisualDescendants().OfType<Image>().Any() &&
            !AssetLoader.Exists(new Uri("avares://KeyboardKnob.Desktop/Assets/SakuraMiku.jpg")),
            "the character and its embedded asset are gone");
        Click(dialog, "ThemeApply");
        window.Width = 680;
        WaitUntil(() => window.Bounds.Width < 700);
        Check(((ISolidColorBrush)window.Background!).Color == Color.Parse("#FFF0F6"),
            "narrow editor keeps the light Sakura colors");
        window.Width = 848;
        WaitUntil(() => window.Bounds.Width > 840);
        var sakura = new MainWindow(actions, store);
        Check(sakura.RequestedThemeVariant == ThemeVariant.Light &&
            ((ISolidColorBrush)sakura.Background!).Color == Color.Parse("#FFF0F6"), "Sakura persists in a new editor");
        sakura.Close();

        dialog = Open();
        Click(dialog, "ThemeReset");
        Check(((ISolidColorBrush)window.Background!).Color == original && window.FontFamily.Name != "Verdana",
            "reset previews original green and font");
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

    private static async Task LivePreviousCapability()
    {
        var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var sessions = manager.GetSessions();
        Console.WriteLine($"Windows media sessions: {sessions.Count}");
        foreach (var session in sessions)
        {
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            Console.WriteLine($"{session.SourceAppUserModelId}: state={playback?.PlaybackStatus}; " +
                $"type={playback?.PlaybackType}; app={WindowsTargetActions.ResolveAudioProcess(session.SourceAppUserModelId) ?? "(unknown)"}; " +
                $"previous={playback?.Controls.IsPreviousEnabled == true}; seek={playback?.Controls.IsPlaybackPositionEnabled == true}; " +
                $"range={timeline != null && timeline.MaxSeekTime > timeline.MinSeekTime}; current={manager.GetCurrentSession()?.SourceAppUserModelId == session.SourceAppUserModelId}");
        }
    }

    private static void SavePreview(ProfileStore store, string path, bool readme = false, bool sakura = false, UiLanguage language = UiLanguage.English)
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
            store.SaveLanguage(language);
        }
        store.Save(profile);
        if (sakura) File.WriteAllText(Path.Combine(store.DataDirectory, "theme.json"), """{"Theme":4,"Accent":null}""");
        var w = new MainWindow(fake, store);
        if (readme) w.Height = 1090;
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
        public Func<Task<ActionResult>> Execute { get; set; } = () => Task.FromResult(new ActionResult(ActionStatus.Sent));
        public Func<CancellationToken, Task<AutomaticVideoResolution>> ResolveVideo { get; set; } =
            _ => Task.FromResult(new AutomaticVideoResolution(false, null, ActionStatus.NoVideoSession));
        public List<(AppTarget Target, MediaAction Action)> Calls { get; } = new();
        public Task<IReadOnlyList<AppTarget>> ListAsync() => Task.FromResult<IReadOnlyList<AppTarget>>(Online ? [Spotify] : []);
        public Task<AutomaticVideoResolution> ResolveAutomaticVideoAsync(CancellationToken cancellationToken = default) =>
            ResolveVideo(cancellationToken);
        public List<VolumeAdjustment?> Adjustments { get; } = new();
        public List<CancellationToken> Tokens { get; } = new();
        public Task<ActionResult> ExecuteAsync(AppTarget target, MediaAction action, VolumeAdjustment? adjustment = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((target, action));
            Adjustments.Add(adjustment);
            Tokens.Add(cancellationToken);
            return Execute();
        }
    }
}
