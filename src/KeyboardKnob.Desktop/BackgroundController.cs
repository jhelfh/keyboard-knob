using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Threading;

namespace KeyboardKnob;

internal enum BackgroundState { Active, ActiveConsumer, Paused, Calibrating, Incomplete, Unsupported, Conflict, Error, Exited }
internal sealed record BackgroundStatus(BackgroundState State, string? Detail = null);

internal sealed class BackgroundController : IDisposable
{
    private readonly ITargetActions _actions;
    private readonly ProfileStore _store;
    private readonly GlobalHotkeys _hotkeys;
    private readonly PressClassifier _presses = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private readonly Queue<(AppTarget? Target, ActionBinding Binding)> _queue = new();
    private KnobProfile? _profile;
    private RawConsumerInput? _consumer;
    private IReadOnlyDictionary<Gesture, KnobSignal>? _consumerBindings;
    private ushort _pressVirtualKey;
    private bool _busy, _calibrating, _disposed;
    private int _calibrationVersion;

    public BackgroundStatus Status { get; private set; } = new(BackgroundState.Incomplete);
    public bool Enabled { get; private set; } = true;
    public event Action<BackgroundStatus>? Changed;

    public BackgroundController(ITargetActions actions, ProfileStore store)
    {
        _actions = actions;
        _store = store;
        _hotkeys = new GlobalHotkeys(OnHotkey);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _timer.Tick += (_, _) => PollPress();
    }

    public void SetEnabled(bool value) { Enabled = value; Reload(); }
    public void SetCalibrating(bool value)
    {
        var version = ++_calibrationVersion;
        if (value) { if (!_calibrating) { _calibrating = true; Reload(); } return; }
        if (_calibrating) _ = ResumeAfterReleaseAsync(version);
    }

    private async Task ResumeAfterReleaseAsync(int version)
    {
        // Let the button used to finish capture be released before reserving it again.
        await Task.Delay(350).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || version != _calibrationVersion) return;
            _calibrating = false;
            Reload();
        });
    }

    public void Reload()
    {
        StopHandling();
        if (!Enabled) { Report(new(BackgroundState.Paused)); return; }
        if (_calibrating) { Report(new(BackgroundState.Calibrating)); return; }
        try
        {
            var profile = _store.Load();
            var actions = Enum.GetValues<KnobGesture>().Select(profile.ActionFor).ToArray();
            if (actions.All(action => action.Kind == ActionKind.None) || actions.Any(action => action.Media != null) &&
                (profile.Target == null || string.IsNullOrWhiteSpace(profile.Target.ProcessName)))
            { Report(new(BackgroundState.Incomplete)); return; }
            var needed = new List<Gesture>();
            if (new[] { KnobGesture.SinglePress, KnobGesture.DoublePress, KnobGesture.LongPress }.Any(g => profile.ActionFor(g).Kind != ActionKind.None))
                needed.Add(Gesture.Press);
            if (profile.ActionFor(KnobGesture.TurnLeft).Kind != ActionKind.None) needed.Add(Gesture.Counterclockwise);
            if (profile.ActionFor(KnobGesture.TurnRight).Kind != ActionKind.None) needed.Add(Gesture.Clockwise);
            if (needed.Any(key => !profile.Signals.ContainsKey(key)) ||
                actions.Any(action => action.Kind == ActionKind.RunFile && !CustomActionRunner.IsSupportedFile(_store.ResolveActionFile(action.File))))
            { Report(new(BackgroundState.Incomplete)); return; }
            var requiredSignals = needed.ToDictionary(g => g, g => profile.Signals[g]);
            var signals = requiredSignals.Values.ToArray();
            var unsupported = signals.FirstOrDefault(signal => signal.Source switch
            {
                SignalSource.Keyboard => signal.VirtualKey is not (>= 0x7C and <= 0x87 or >= 0xAD and <= 0xB3),
                SignalSource.Consumer => !signal.HasDevice || signal.VirtualKey is not (>= 0xAD and <= 0xB3),
                _ => true
            });
            if (unsupported != null) { Report(new(BackgroundState.Unsupported, unsupported.Label)); return; }
            if (signals.Select(sig => sig.VirtualKey).Distinct().Count() != signals.Length)
            { Report(new(BackgroundState.Conflict, string.Join(" / ", signals.Select(signal => signal.Label)))); return; }
            if (!_hotkeys.TryRegister(requiredSignals, out var conflict))
            { Report(new(BackgroundState.Conflict, conflict?.Label)); return; }
            var consumer = requiredSignals.Where(binding => binding.Value.Source == SignalSource.Consumer)
                .ToDictionary(binding => binding.Key, binding => binding.Value);
            if (consumer.Count != 0)
            {
                _consumer = new RawConsumerInput(_hotkeys.Window, background: true, OnConsumerEdge, OnConsumerDisconnect);
                _consumerBindings = consumer;
            }
            _profile = profile;
            if (requiredSignals.TryGetValue(Gesture.Press, out var pressSignal))
            {
                _pressVirtualKey = pressSignal.Source == SignalSource.Keyboard ? pressSignal.VirtualKey : (ushort)0;
                _timer.Start();
            }
            Report(new(consumer.Count != 0 ? BackgroundState.ActiveConsumer : BackgroundState.Active, profile.Target?.ProcessName ?? "CUSTOM"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { StopHandling(); Report(new(BackgroundState.Error, ex.Message)); }
    }

    private void OnConsumerEdge(KnobSignal signal, bool down)
    {
        if (_profile == null || _consumerBindings == null) return;
        foreach (var (gesture, binding) in _consumerBindings)
        {
            if (!binding.Matches(signal)) continue;
            if (gesture == Gesture.Press)
            {
                var now = _clock.ElapsedMilliseconds;
                var recognized = down ? _presses.KeyDown(now) : _presses.KeyUp(now);
                if (recognized is { } action) Queue(action);
            }
            else if (down) Queue(gesture == Gesture.Counterclockwise ? KnobGesture.TurnLeft : KnobGesture.TurnRight);
            break;
        }
    }

    private void OnConsumerDisconnect(string device)
    {
        if (_consumerBindings != null && _consumerBindings.TryGetValue(Gesture.Press, out var signal) &&
            StringComparer.OrdinalIgnoreCase.Equals(device, signal.Device))
            _presses.Reset();
    }

    private void OnHotkey(Gesture gesture)
    {
        if (_profile == null) return;
        if (gesture == Gesture.Press)
        {
            var now = _clock.ElapsedMilliseconds;
            // MOD_NOREPEAT means a second WM_HOTKEY proves a release occurred even if polling missed it.
            if (_presses.IsDown && _presses.KeyUp(now) is { } released) Queue(released);
            if (_presses.KeyDown(now) is { } expired) Queue(expired);
            PollPress();
        }
        else Queue(gesture == Gesture.Counterclockwise ? KnobGesture.TurnLeft : KnobGesture.TurnRight);
    }

    private void PollPress()
    {
        var now = _clock.ElapsedMilliseconds;
        if (_pressVirtualKey != 0 && _presses.IsDown && (GetAsyncKeyState(_pressVirtualKey) & 0x8000) == 0 && _presses.KeyUp(now) is { } released)
            Queue(released);
        if (_presses.Tick(now) is { } due) Queue(due);
    }

    private void Queue(KnobGesture gesture)
    {
        if (_profile == null || _queue.Count >= 32) return;
        var binding = _profile.ActionFor(gesture);
        if (binding.Kind == ActionKind.None) return;
        _queue.Enqueue((_profile.Target, binding));
        if (!_busy) _ = DrainAsync();
    }

    private async Task DrainAsync()
    {
        _busy = true;
        try
        {
            while (_queue.TryDequeue(out var item))
            {
                try
                {
                    if (item.Binding.Kind == ActionKind.RunFile)
                        CustomActionRunner.Launch(item.Binding with { File = _store.ResolveActionFile(item.Binding.File) });
                    else if (item.Target is { } target && item.Binding.Media is { } media)
                        await _actions.ExecuteAsync(target, media);
                }
                catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException or
                    IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                { Changed?.Invoke(new(BackgroundState.Error, ex.Message)); }
            }
        }
        finally { _busy = false; }
    }

    private void StopHandling()
    {
        _profile = null;
        _consumer?.Dispose();
        _consumer = null;
        _consumerBindings = null;
        _pressVirtualKey = 0;
        _timer.Stop();
        _presses.Reset();
        _queue.Clear();
        _hotkeys.Clear();
    }

    private void Report(BackgroundStatus status)
    {
        Status = status;
        _store.WriteBackgroundStatus(status);
        Changed?.Invoke(status);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopHandling();
        _hotkeys.Dispose();
        Report(new(BackgroundState.Exited));
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
}
