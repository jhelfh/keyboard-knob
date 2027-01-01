using System.Runtime.InteropServices;
using System.Text;

namespace KeyboardKnob;

internal sealed class RawKeyboard : IDisposable
{
    private const uint WmInput = 0xff, RidInput = 0x10000003, RidiDeviceName = 0x20000007;
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly Dictionary<nint, string> _devices = new();
    private readonly HashSet<(nint, ushort, ushort)> _pressed = new();
    private readonly Action<KnobSignal> _onSignal;
    private readonly Func<ushort, bool> _accept;
    private bool _disposed;

    public RawKeyboard(nint window, Action<KnobSignal> onSignal, Func<ushort, bool>? accept = null)
    {
        _window = window;
        _onSignal = onSignal;
        _accept = accept ?? KnobSignal.IsSupportedKey;
        _callback = OnMessage;
        if (!SetWindowSubclass(window, _callback, 1, 0))
            throw new InvalidOperationException("Could not attach the keyboard calibration window.");
        var device = new RawInputDevice { UsagePage = 1, Usage = 6, Window = window };
        if (!RegisterRawInputDevices([device], 1, Size<RawInputDevice>()))
        {
            RemoveWindowSubclass(window, _callback, 1);
            throw new InvalidOperationException($"Raw keyboard registration failed ({Marshal.GetLastWin32Error()}).");
        }
    }

    public void Reset() => _pressed.Clear();

    private nint OnMessage(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        if (message == WmInput && !_disposed)
        {
            try { ReadInput(lparam); }
            catch { /* Do not unwind a managed exception through the native window callback. */ }
        }
        return DefSubclassProc(window, message, wparam, lparam);
    }

    private void ReadInput(nint handle)
    {
        uint bytes = 0;
        var headSize = Size<RawHeader>();
        if (GetRawInputData(handle, RidInput, 0, ref bytes, headSize) != 0 ||
            bytes < headSize + Size<RawKey>() || bytes > 8192) return;
        var buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (GetRawInputData(handle, RidInput, buffer, ref bytes, headSize) != bytes) return;
            var header = Marshal.PtrToStructure<RawHeader>(buffer);
            if (header.Type != 1 || header.Device == 0) return;
            var key = Marshal.PtrToStructure<RawKey>(buffer + (int)headSize);
            var ext = (ushort)(key.Flags & 6);
            var identity = (header.Device, key.VKey, ext);
            if ((key.Flags & 1) != 0) { _pressed.Remove(identity); return; }
            if (!_accept(key.VKey) || !_pressed.Add(identity)) return;
            var device = DeviceName(header.Device);
            if (device != null) _onSignal(new KnobSignal(key.VKey, key.MakeCode, ext, device));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private string? DeviceName(nint device)
    {
        if (_devices.TryGetValue(device, out var cached)) return cached;
        uint chars = 0;
        if (GetRawInputDeviceInfo(device, RidiDeviceName, null, ref chars) != 0 || chars is 0 or > 2048) return null;
        var builder = new StringBuilder((int)chars);
        if (GetRawInputDeviceInfo(device, RidiDeviceName, builder, ref chars) == uint.MaxValue) return null;
        return _devices[device] = builder.ToString();
    }

    private static uint Size<T>() where T : struct => (uint)Marshal.SizeOf<T>();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var device = new RawInputDevice { UsagePage = 1, Usage = 6, Flags = 1 };
        RegisterRawInputDevices([device], 1, Size<RawInputDevice>());
        RemoveWindowSubclass(_window, _callback, 1);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RawInputDevice { public ushort UsagePage, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)] private struct RawHeader { public uint Type, Size; public nint Device; public nuint WParam; }
    [StructLayout(LayoutKind.Sequential)] private struct RawKey { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, Extra; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wparam, nint lparam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices([In] RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint raw, uint command, nint buffer, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(nint device, uint command, StringBuilder? value, ref uint size);
}
