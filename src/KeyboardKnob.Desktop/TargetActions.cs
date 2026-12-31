using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Media.Control;

namespace KeyboardKnob;

public interface ITargetActions
{
    Task<IReadOnlyList<AppTarget>> ListAsync();
    Task<ActionResult> ExecuteAsync(AppTarget target, MediaAction action);
}

public enum ActionStatus { Sent, AudioUpdated, NoTarget, NoStream, NoMedia, Ambiguous, Unavailable, Declined }
public readonly record struct ActionResult(ActionStatus Status, int AudioSessions = 0);

public sealed class WindowsTargetActions : ITargetActions
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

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
                    var appId = ApplicationId(process);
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

    public async Task<ActionResult> ExecuteAsync(AppTarget target, MediaAction action)
    {
        var processes = Process.GetProcessesByName(target.ProcessName);
        if (processes.Length == 0) return new(ActionStatus.NoTarget);
        try
        {
            if (action is MediaAction.VolumeDown or MediaAction.VolumeUp or MediaAction.Mute)
            {
                var ids = processes.Select(p => (uint)p.Id).ToHashSet();
                var result = await Task.Run(() => WindowsAudio.Apply(ids, action)).WaitAsync(Timeout);
                return result == 0 ? new(ActionStatus.NoStream) : new(ActionStatus.AudioUpdated, result);
            }
            var sessions = (await ManagerAsync()).GetSessions().Where(s =>
                MatchesId(s.SourceAppUserModelId, target.ProcessName, target.MediaId)).ToArray();
            if (sessions.Length == 0) return new(ActionStatus.NoMedia);
            if (sessions.Length != 1) return new(ActionStatus.Ambiguous);
            var session = sessions[0];
            var available = session.GetPlaybackInfo()?.Controls;
            if (available == null || action == MediaAction.Previous && !available.IsPreviousEnabled ||
                action == MediaAction.Next && !available.IsNextEnabled ||
                action == MediaAction.PlayPause && !available.IsPlayPauseToggleEnabled)
                return new(ActionStatus.Unavailable);

            var operation = action switch
            {
                MediaAction.PlayPause => session.TryTogglePlayPauseAsync(),
                MediaAction.Previous => session.TrySkipPreviousAsync(),
                MediaAction.Next => session.TrySkipNextAsync(),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            return await operation.AsTask().WaitAsync(Timeout) ? new(ActionStatus.Sent) : new(ActionStatus.Declined);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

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
