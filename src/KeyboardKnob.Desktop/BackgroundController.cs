using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Threading;

namespace KeyboardKnob;

internal enum BackgroundState { Active, ActiveConsumer, Paused, Calibrating, Incomplete, Unsupported, Conflict, Error, Exited,
    ActiveVideo, ActiveConsumerVideo }
internal sealed record BackgroundStatus(BackgroundState State, string? Detail = null, AutomaticVideoResolution? Video = null);
internal sealed record BackgroundActionFeedback(KnobGesture Gesture, ActionKind Action, UiMessage Result);

internal sealed class BackgroundController : IDisposable
{
    internal const int PendingLimit = 32;
    internal const int HoldRepeatMs = 350;
    private sealed record QueuedAction(KnobGesture Gesture, AppTarget? Target, ActionBinding Binding, VolumeAdjustment? Volume,
        CancellationToken HoldToken = default);
    private readonly ITargetActions _actions;
    private readonly ProfileStore _store;
    private readonly GlobalHotkeys _hotkeys;
    private readonly PressClassifier _presses = new();
    private readonly Func<long> _now;
    private readonly DispatcherTimer _timer, _videoProbeTimer;
    private readonly LinkedList<QueuedAction> _queue = new();
    private KnobProfile? _profile;
    private RawConsumerInput? _consumer;
    private IReadOnlyDictionary<Gesture, KnobSignal>? _consumerBindings;
    private ushort _pressVirtualKey;
    private bool _busy, _calibrating, _disposed;
    private int _calibrationVersion;
    private int _inputGeneration;
    private int? _videoProbeGeneration;
    private CancellationTokenSource? _repeatHold;
    private KnobGesture _repeatGesture;
    private bool _repeatPending;
    private long _nextRepeatAt;

    public BackgroundStatus Status { get; private set; } = new(BackgroundState.Incomplete);
    public BackgroundActionFeedback? LastAction { get; private set; }
    public bool Enabled { get; private set; } = true;
    public event Action<BackgroundStatus>? Changed;
    public event Action<BackgroundActionFeedback?>? ActionChanged;

    public BackgroundController(ITargetActions actions, ProfileStore store, Func<long>? now = null)
    {
        _actions = actions;
        _store = store;
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.ElapsedMilliseconds);
        _hotkeys = new GlobalHotkeys(OnHotkey);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _timer.Tick += (_, _) => PollPress();
        _videoProbeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _videoProbeTimer.Tick += (_, _) => _ = RefreshAutomaticVideoAsync();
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
            var target = profile.EffectiveTarget;
            var actions = Enum.GetValues<KnobGesture>().Select(profile.ActionFor).ToArray();
            if (actions.All(action => action.Kind == ActionKind.None) || actions.Any(action => action.Media != null) &&
                (target == null || !target.IsAutomaticVideo && string.IsNullOrWhiteSpace(target.ProcessName)))
            { Report(new(BackgroundState.Incomplete)); return; }
            var needed = new List<Gesture>();
            if (new[] { KnobGesture.SinglePress, KnobGesture.DoublePress, KnobGesture.LongPress, KnobGesture.DoublePressHold }
                .Any(g => profile.ActionFor(g).Kind != ActionKind.None))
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
            _presses.DetectDoubleHold = profile.ActionFor(KnobGesture.DoublePressHold).RepeatsWhileHeld;
            if (requiredSignals.TryGetValue(Gesture.Press, out var pressSignal))
            {
                _pressVirtualKey = pressSignal.Source == SignalSource.Keyboard ? pressSignal.VirtualKey : (ushort)0;
                _timer.Start();
            }
            var state = (profile.AutomaticVideoTarget, consumer.Count != 0) switch
            {
                (true, true) => BackgroundState.ActiveConsumerVideo,
                (true, false) => BackgroundState.ActiveVideo,
                (false, true) => BackgroundState.ActiveConsumer,
                _ => BackgroundState.Active
            };
            Report(new(state, target?.ProcessName ?? "CUSTOM"));
            if (profile.AutomaticVideoTarget)
            {
                _videoProbeTimer.Start();
                _ = RefreshAutomaticVideoAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { StopHandling(); Report(new(BackgroundState.Error, ex.Message)); }
    }

    internal async Task RefreshAutomaticVideoAsync()
    {
        var generation = _inputGeneration;
        if (_disposed || _profile?.AutomaticVideoTarget != true || _videoProbeGeneration == generation) return;
        _videoProbeGeneration = generation;
        var hold = _repeatHold?.Token ?? default;
        try
        {
            AutomaticVideoResolution resolved;
            try { resolved = await _actions.ResolveAutomaticVideoAsync(hold); }
            catch (OperationCanceledException) when (hold.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException or
                System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            { resolved = new(false, null, ActionStatus.Unavailable); }

            if (_disposed || hold.IsCancellationRequested || generation != _inputGeneration) return;
            var status = Status with { Detail = resolved.ProcessName, Video = resolved };
            if (status != Status) Report(status);
        }
        finally { if (_videoProbeGeneration == generation) _videoProbeGeneration = null; }
    }

    private void OnConsumerEdge(KnobSignal signal, bool down)
    {
        if (_profile == null || _consumerBindings == null) return;
        foreach (var (gesture, binding) in _consumerBindings)
        {
            if (!binding.Matches(signal)) continue;
            if (gesture == Gesture.Press) HandlePressEdge(down, _now());
            else if (down) QueueGesture(gesture == Gesture.Counterclockwise ? KnobGesture.TurnLeft : KnobGesture.TurnRight);
            break;
        }
    }

    private void OnConsumerDisconnect(string device)
    {
        if (_consumerBindings != null && _consumerBindings.TryGetValue(Gesture.Press, out var signal) &&
            StringComparer.OrdinalIgnoreCase.Equals(device, signal.Device))
        {
            StopHoldRepeat();
            _presses.Reset();
        }
    }

    internal void OnHotkey(Gesture gesture)
    {
        if (_profile == null) return;
        if (gesture == Gesture.Press)
        {
            var now = _now();
            // MOD_NOREPEAT means a second WM_HOTKEY proves a release occurred even if polling missed it.
            if (_presses.IsDown) HandlePressEdge(false, now);
            HandlePressEdge(true, now);
            PollPress();
        }
        else QueueGesture(gesture == Gesture.Counterclockwise ? KnobGesture.TurnLeft : KnobGesture.TurnRight);
    }

    private void PollPress()
    {
        var now = _now();
        if (_pressVirtualKey != 0 && _presses.IsDown && (GetAsyncKeyState(_pressVirtualKey) & 0x8000) == 0)
            HandlePressEdge(false, now);
        TickPress(now);
    }

    internal void HandlePressEdge(bool down, long now)
    {
        if (!down) StopHoldRepeat();
        if ((down ? _presses.KeyDown(now) : _presses.KeyUp(now)) is { } gesture)
            AcceptPressGesture(gesture, now);
    }

    private void AcceptPressGesture(KnobGesture gesture, long now)
    {
        if (_profile?.ActionFor(gesture).RepeatsWhileHeld == true)
        {
            if (_presses.IsDown && _repeatHold == null)
            {
                _repeatHold = new CancellationTokenSource();
                _repeatGesture = gesture;
                _nextRepeatAt = now;
            }
        }
        else QueueGesture(gesture);
    }

    internal void TickPress(long now)
    {
        if (_presses.Tick(now) is { } due) AcceptPressGesture(due, now);
        if (_repeatHold == null || _repeatPending || now < _nextRepeatAt || _queue.Count >= PendingLimit ||
            _profile?.EffectiveTarget is not { } target) return;
        _nextRepeatAt = now + HoldRepeatMs;
        _repeatPending = true;
        _queue.AddLast(new QueuedAction(_repeatGesture, target, _profile.ActionFor(_repeatGesture), null, _repeatHold.Token));
        if (!_busy) _ = DrainAsync();
    }

    private void StopHoldRepeat()
    {
        if (_repeatHold == null) return;
        var token = _repeatHold.Token;
        _repeatHold.Cancel();
        _repeatHold.Dispose();
        _repeatHold = null;
        _repeatPending = false;
        for (var node = _queue.First; node != null; node = node.Next)
        {
            if (node.Value.HoldToken != token) continue;
            _queue.Remove(node);
            break;
        }
    }

    internal void QueueGesture(KnobGesture gesture)
    {
        if (_profile == null) return;
        var binding = _profile.ActionFor(gesture);
        if (binding.Kind == ActionKind.None || binding.RepeatsWhileHeld) return;
        var target = _profile.EffectiveTarget;
        var media = binding.Media;
        VolumeAdjustment? volume = gesture is KnobGesture.TurnLeft or KnobGesture.TurnRight &&
            media is MediaAction.VolumeUp or MediaAction.VolumeDown ? VolumeAdjustment.One(media.Value) : null;

        // Never merge through a click, mute or other discrete action. The next click
        // waits behind one pending batch per contiguous run, not behind every turn.
        if (volume != null && _queue.Last is { Value: { Volume: { } pending } } tail && tail.Value.Target == target)
        {
            tail.Value = new(gesture, target, binding, pending.Append(media!.Value));
            return;
        }
        if (_queue.Count >= PendingLimit)
        {
            PublishAction(new(gesture, binding.Kind, new(TextId.ActionQueueFull)));
            return;
        }
        _queue.AddLast(new QueuedAction(gesture, target, binding, volume));
        if (!_busy) _ = DrainAsync();
    }

    private async Task DrainAsync()
    {
        _busy = true;
        try
        {
            while (_queue.First is { Value: var item })
            {
                _queue.RemoveFirst();
                if (item.HoldToken.IsCancellationRequested) continue;
                var generation = _inputGeneration;
                var repeat = false;
                UiMessage result;
                try
                {
                    if (item.Binding.Kind == ActionKind.RunFile)
                    {
                        var file = _store.ResolveActionFile(item.Binding.File);
                        CustomActionRunner.Launch(item.Binding with { File = file });
                        result = new(TextId.CustomStarted, Path.GetFileName(file));
                    }
                    else if (item.Target is { } target && item.Binding.Media is { } media)
                    {
                        var outcome = await _actions.ExecuteAsync(target, media, item.Volume, item.HoldToken);
                        repeat = outcome.Status is ActionStatus.Sent or ActionStatus.SeekUpdated;
                        result = Locale.MediaResult(outcome, target);
                    }
                    else
                        continue;
                }
                catch (OperationCanceledException) when (item.HoldToken.IsCancellationRequested) { continue; }
                catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException or
                    IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                { result = new(TextId.ActionError, ex.Message); }

                // A command already sent to Windows is not cancellable here. Its result
                // must not replace feedback from the new input configuration.
                if (_disposed || generation != _inputGeneration || item.HoldToken.IsCancellationRequested) continue;
                if (item.HoldToken.CanBeCanceled)
                {
                    _repeatPending = false;
                    if (!repeat) StopHoldRepeat();
                }
                PublishAction(new(item.Gesture, item.Binding.Kind, result));
            }
        }
        finally { _busy = false; }
    }

    private void StopHandling()
    {
        _inputGeneration++;
        StopHoldRepeat();
        _profile = null;
        _consumer?.Dispose();
        _consumer = null;
        _consumerBindings = null;
        _pressVirtualKey = 0;
        _timer.Stop();
        _videoProbeTimer.Stop();
        _presses.Reset();
        _queue.Clear();
        _hotkeys.Clear();
        if (LastAction != null) PublishAction(null);
    }

    private void PublishAction(BackgroundActionFeedback? feedback)
    {
        LastAction = feedback;
        ActionChanged?.Invoke(feedback);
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
