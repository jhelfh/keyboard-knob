using System.Runtime.InteropServices;

namespace KeyboardKnob;

internal static class WindowsAudio
{
    private static readonly Guid DeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    public static int Apply(HashSet<uint> pids, MediaAction action, VolumeAdjustment? adjustment)
    {
        if (action != MediaAction.Mute) adjustment ??= VolumeAdjustment.One(action);
        var devices = (IDevices)Activator.CreateInstance(Type.GetTypeFromCLSID(DeviceEnumerator, true)!)!;
        IDeviceCollection? collection = null;
        var matched = new List<(object Reference, IVolume Volume)>();
        try
        {
            devices.EnumAudioEndpoints(0, 1, out collection);
            collection.GetCount(out var count);
            for (var i = 0; i < count; i++)
                Collect(collection, i, pids, matched);

            var anyUnmuted = action == MediaAction.Mute && matched.Any(session =>
            {
                session.Volume.GetMute(out var muted);
                return !muted;
            });
            foreach (var session in matched)
            {
                var context = Guid.Empty;
                if (action == MediaAction.Mute) session.Volume.SetMute(anyUnmuted, ref context);
                else
                {
                    session.Volume.GetMasterVolume(out var current);
                    session.Volume.SetMasterVolume(adjustment!.Value.Apply(current), ref context);
                }
            }
            return matched.Count;
        }
        finally
        {
            foreach (var session in matched) Release(session.Reference);
            Release(collection);
            Release(devices);
        }
    }

    private static void Collect(IDeviceCollection collection, int index, HashSet<uint> pids,
        List<(object, IVolume)> matched)
    {
        IDevice? device = null;
        object? manager = null;
        ISessionEnumerator? sessions = null;
        try
        {
            collection.Item(index, out device);
            var iid = typeof(ISessionManager).GUID;
            device.Activate(ref iid, 23, 0, out manager);
            ((ISessionManager)manager).GetSessionEnumerator(out sessions);
            sessions.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                object? session = null;
                try
                {
                    sessions.GetSession(i, out session);
                    ((ISessionControl)session).GetProcessId(out var pid);
                    if (!pids.Contains(pid)) continue;
                    matched.Add((session, (IVolume)session));
                    session = null;
                }
                finally { Release(session); }
            }
        }
        finally { Release(sessions); Release(manager); Release(device); }
    }

    private static void Release(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices { void EnumAudioEndpoints(int flow, int state, out IDeviceCollection devices); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection { void GetCount(out int n); void Item(int i, out IDevice d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice { void Activate(ref Guid iid, int cls, nint p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager { void GetAudioSessionControl(); void GetSimpleAudioVolume(); void GetSessionEnumerator(out ISessionEnumerator e); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator { void GetCount(out int n); void GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl
    {
        void GetState(); void GetDisplayName(); void SetDisplayName(); void GetIconPath();
        void SetIconPath(); void GetGroupingParam(); void SetGroupingParam();
        void RegisterAudioSessionNotification(); void UnregisterAudioSessionNotification();
        void GetSessionIdentifier(); void GetSessionInstanceIdentifier(); void GetProcessId(out uint pid);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVolume
    {
        void SetMasterVolume(float v, ref Guid context); void GetMasterVolume(out float v);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
