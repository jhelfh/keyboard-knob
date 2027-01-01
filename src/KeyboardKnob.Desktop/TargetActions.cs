using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Media.Control;

namespace KeyboardKnob;

public interface ITargetActions
{
    Task<IReadOnlyList<AppTarget>> ListAsync();
    Task<AutomaticVideoResolution> ResolveAutomaticVideoAsync(CancellationToken cancellationToken = default);
    Task<ActionResult> ExecuteAsync(AppTarget target, MediaAction action, VolumeAdjustment? adjustment = null,
        CancellationToken cancellationToken = default);
}

public enum ActionStatus { Sent, AudioUpdated, NoTarget, NoStream, NoMedia, Ambiguous, Unavailable, Declined, SeekUpdated, SeekLimit, NoVideoSession }
public readonly record struct ActionResult(ActionStatus Status, int AudioSessions = 0, string? ProcessName = null);
public readonly record struct AutomaticVideoResolution(bool HasSession, string? ProcessName, ActionStatus Failure = ActionStatus.Sent);

public sealed class WindowsTargetActions : ITargetActions
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    private static readonly HashSet<string> VideoHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "firefox", "waterfox", "librewolf", "floorp", "zen", "chrome", "chromium", "msedge", "brave",
        "opera", "vivaldi", "vivaldi-bin", "thorium", "vlc", "mpv", "mpc-hc", "mpc-hc64", "mpc-be64", "PotPlayerMini64"
    };
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private readonly VideoSeek _videoSeek = new();
    private (CancellationToken Token, string Id)? _heldVideo;
    private readonly Dictionary<string, (string? Process, long Until)> _audioIdentityCache = new(StringComparer.OrdinalIgnoreCase);

    private async Task<GlobalSystemMediaTransportControlsSessionManager> ManagerAsync() =>
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(Timeout);

    public async Task<IReadOnlyList<AppTarget>> ListAsync()
    {
        var targets = new Dictionary<string, AppTarget>(StringComparer.OrdinalIgnoreCase);
        var media = (await ManagerAsync()).GetSessions().Select(s => s.SourceAppUserModelId).ToArray();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var name = process.ProcessName;
                    if (name == "KeyboardKnob.Desktop" || name == "explorer" || name == "ApplicationFrameHost") continue;
                    var appId = SessionAppId(process);
                    var candidates = media.Where(id => MatchesId(id, name, appId)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (process.MainWindowHandle == 0 && candidates.Length == 0) continue;
                    var id = candidates.Length == 1 ? candidates[0] : appId;
                    var label = id != null && candidates.Length > 0 ? $"{name}  [MEDIA]" : name;
                    var target = new AppTarget(name, label, id);
                    if (!targets.TryGetValue(name, out var current) || current.MediaId == null && id != null)
                        targets[name] = target;
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return targets.Values.OrderBy(t => t.ProcessName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<ActionResult> ExecuteAsync(AppTarget target, MediaAction action, VolumeAdjustment? adjustment = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (target.IsAutomaticVideo)
        {
            var (video, processName, failure) = await ResolveVideoRouteAsync(cancellationToken, pinHold: true);
            if (video == null) return new(failure);
            if (action is not (MediaAction.VolumeDown or MediaAction.VolumeUp or MediaAction.Mute))
                return (await ExecuteSessionAsync(video, action, cancellationToken)) with { ProcessName = processName };
            if (processName == null) return new(ActionStatus.NoStream);
            return (await ExecuteAudioAsync(processName, action, adjustment, cancellationToken)) with { ProcessName = processName };
        }

        if (action is MediaAction.VolumeDown or MediaAction.VolumeUp or MediaAction.Mute)
            return await ExecuteAudioAsync(target.ProcessName, action, adjustment, cancellationToken);
        var processes = Process.GetProcessesByName(target.ProcessName);
        if (processes.Length == 0) return new(ActionStatus.NoTarget);
        try
        {
            var ids = processes.Select(p => SafeSessionAppId(p)).Where(id => id != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sessions = (await ManagerAsync()).GetSessions().Where(s =>
                MatchesId(s.SourceAppUserModelId, target.ProcessName, target.MediaId) || ids.Contains(s.SourceAppUserModelId)).ToArray();
            if (sessions.Length == 0) return new(ActionStatus.NoMedia);
            if (sessions.Length != 1) return new(ActionStatus.Ambiguous);
            return await ExecuteSessionAsync(sessions[0], action, cancellationToken);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static async Task<ActionResult> ExecuteAudioAsync(string processName, MediaAction action, VolumeAdjustment? adjustment,
        CancellationToken cancellationToken)
    {
        var processes = Process.GetProcessesByName(processName);
        if (processes.Length == 0) return new(ActionStatus.NoTarget);
        try
        {
            var ids = processes.Select(p => (uint)p.Id).ToHashSet();
            var result = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return WindowsAudio.Apply(ids, action, adjustment);
            }).WaitAsync(Timeout);
            return result == 0 ? new(ActionStatus.NoStream) : new(ActionStatus.AudioUpdated, result);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private async Task<ActionResult> ExecuteSessionAsync(GlobalSystemMediaTransportControlsSession session,
        MediaAction action, CancellationToken cancellationToken)
    {
            var playback = session.GetPlaybackInfo();
            var available = playback?.Controls;
            if (available == null || action == MediaAction.Previous && !available.IsPreviousEnabled ||
                action == MediaAction.Next && !available.IsNextEnabled ||
                action == MediaAction.PlayPause && !available.IsPlayPauseToggleEnabled)
                return new(ActionStatus.Unavailable);

            if (action is MediaAction.SeekBack or MediaAction.SeekForward)
            {
                if (!available.IsPlaybackPositionEnabled) return new(ActionStatus.Unavailable);
                var timeline = session.GetTimelineProperties();
                if (timeline == null || timeline.MaxSeekTime <= timeline.MinSeekTime) return new(ActionStatus.Unavailable);
                var snapshot = new SeekTimeline(timeline.Position, timeline.MinSeekTime, timeline.MaxSeekTime, timeline.LastUpdatedTime);
                var rate = playback!.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                    ? playback.PlaybackRate ?? 1 : 0;
                var position = _videoSeek.Plan(session.SourceAppUserModelId, action, snapshot, DateTimeOffset.UtcNow, rate, cancellationToken);
                if (position == null) return new(ActionStatus.SeekLimit);
                cancellationToken.ThrowIfCancellationRequested();
                if (!await session.TryChangePlaybackPositionAsync(position.Value.Ticks).AsTask().WaitAsync(Timeout))
                    return new(ActionStatus.Declined);
                _videoSeek.Remember(cancellationToken, session.SourceAppUserModelId, action, snapshot, position.Value);
                return new(ActionStatus.SeekUpdated);
            }

            // Session discovery can finish after release. Do not send a late repeat.
            cancellationToken.ThrowIfCancellationRequested();
            var operation = action switch
            {
                MediaAction.PlayPause => session.TryTogglePlayPauseAsync(),
                MediaAction.Previous => session.TrySkipPreviousAsync(),
                MediaAction.Next => session.TrySkipNextAsync(),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            return await operation.AsTask().WaitAsync(Timeout) ? new(ActionStatus.Sent) : new(ActionStatus.Declined);
    }

    private async Task<(GlobalSystemMediaTransportControlsSession? Session, ActionStatus Failure)> ResolveVideoSessionAsync(
        CancellationToken cancellationToken, bool pinHold)
    {
        var manager = await ManagerAsync();
        cancellationToken.ThrowIfCancellationRequested();
        var sessions = manager.GetSessions();
        var current = manager.GetCurrentSession()?.SourceAppUserModelId;
        var (foregroundPid, foregroundId) = WindowsWindowIdentity.Foreground();
        string? foregroundName = null;
        if (foregroundPid != 0)
        {
            try { using var process = Process.GetProcessById((int)foregroundPid); foregroundName = process.ProcessName; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        var candidates = sessions.Select(session =>
        {
            var id = session.SourceAppUserModelId;
            var playback = session.GetPlaybackInfo();
            var timeline = playback?.Controls.IsPlaybackPositionEnabled == true ? session.GetTimelineProperties() : null;
            var foreground = StringComparer.OrdinalIgnoreCase.Equals(id, foregroundId) ||
                foregroundName != null && MatchesId(id, foregroundName, null);
            var music = IsMusicOnly(id, playback?.PlaybackType == Windows.Media.MediaPlaybackType.Music,
                () => foreground && foregroundName != null ? foregroundName : CachedAudioProcess(id));
            return new VideoCandidate(id, timeline != null && timeline.MaxSeekTime > timeline.MinSeekTime, music,
                playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, foreground,
                StringComparer.OrdinalIgnoreCase.Equals(id, current));
        }).ToArray();
        var heldId = cancellationToken.CanBeCanceled && _heldVideo is { } held && held.Token == cancellationToken
            ? held.Id : null;
        var (index, failure) = VideoSessionSelection.Choose(candidates, heldId);
        if (index < 0) return (null, failure);
        if (pinHold && cancellationToken.CanBeCanceled) _heldVideo = (cancellationToken, candidates[index].Id);
        return (sessions[index], default);
    }

    private async Task<(GlobalSystemMediaTransportControlsSession? Session, string? ProcessName, ActionStatus Failure)>
        ResolveVideoRouteAsync(CancellationToken cancellationToken, bool pinHold)
    {
        var (session, failure) = await ResolveVideoSessionAsync(cancellationToken, pinHold);
        cancellationToken.ThrowIfCancellationRequested();
        return (session, session == null ? null : CachedAudioProcess(session.SourceAppUserModelId), failure);
    }

    public async Task<AutomaticVideoResolution> ResolveAutomaticVideoAsync(CancellationToken cancellationToken = default)
    {
        var (session, processName, failure) = await ResolveVideoRouteAsync(cancellationToken, pinHold: false);
        return new(session != null, processName, failure);
    }

    internal async Task<(string? SessionId, string? ProcessName, ActionStatus Failure)> InspectVideoAsync()
    {
        var (session, processName, failure) = await ResolveVideoRouteAsync(default, pinHold: false);
        return (session?.SourceAppUserModelId, processName, failure);
    }

    internal static bool IsMusicOnly(string id, bool reportsMusic, Func<string?> resolveProcess) =>
        id.Contains("spotify", StringComparison.OrdinalIgnoreCase) ||
        reportsMusic && (resolveProcess() is not { } processName || !VideoHosts.Contains(processName));

    private string? CachedAudioProcess(string id)
    {
        var now = Environment.TickCount64;
        if (_audioIdentityCache.TryGetValue(id, out var cached) && now < cached.Until) return cached.Process;
        if (_audioIdentityCache.Count >= 32) _audioIdentityCache.Clear();
        var process = ResolveAudioProcess(id);
        _audioIdentityCache[id] = (process, now + 3000);
        return process;
    }

    internal static string? ResolveAudioProcess(string id)
    {
        var processes = Process.GetProcesses();
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in processes)
            {
                try
                {
                    if (process.MainWindowHandle != 0 && MatchesId(id, process.ProcessName, SafeSessionAppId(process)))
                        names.Add(process.ProcessName);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return names.Count == 1 ? names.Single() : null;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static string? SafeSessionAppId(Process process)
    {
        try { return SessionAppId(process); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or COMException) { return null; }
    }

    private static string? SessionAppId(Process process) => WindowsWindowIdentity.AppId(process.MainWindowHandle) ?? ApplicationId(process);

    private static bool MatchesId(string id, string name, string? appId) =>
        StringComparer.OrdinalIgnoreCase.Equals(id, appId) || StringComparer.OrdinalIgnoreCase.Equals(id, name) ||
        StringComparer.OrdinalIgnoreCase.Equals(id, name + ".exe") ||
        id.EndsWith("\\" + name + ".exe", StringComparison.OrdinalIgnoreCase);

    private static string? ApplicationId(Process process)
    {
        var handle = OpenProcess(0x1000, false, (uint)process.Id);
        if (handle == 0) return null;
        try
        {
            uint size = 0;
            if (GetApplicationUserModelId(handle, ref size, null) != 122 || size > 4096) return null;
            var text = new StringBuilder((int)size);
            return GetApplicationUserModelId(handle, ref size, text) == 0 ? text.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(nint process, ref uint length, StringBuilder? appId);
}
