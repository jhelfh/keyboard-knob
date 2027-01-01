using System.Runtime.InteropServices;
using System.Text;

namespace KeyboardKnob;

// Separate top-level HID collection from RawKeyboard. Windows allows one registration per collection type per process.
internal sealed class RawConsumerInput : IDisposable
{
    private const ushort ConsumerPage = 0x0C, ConsumerControl = 0x01;
    private const uint WmInput = 0xFF, WmInputDeviceChange = 0xFE, RidInput = 0x10000003;
    private const uint RidiPreparsedData = 0x20000005, RidiDeviceName = 0x20000007;
    private const uint InputSink = 0x100, DeviceNotify = 0x2000, Remove = 1;
    private const int HidpSuccess = 0x00110000;
    private const uint SubclassId = 2;
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RawHeader>();
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly Action<KnobSignal, bool> _onEdge;
    private readonly Action<string>? _onDisconnect;
    private readonly Action<string>? _probe;
    private readonly ConsumerInput _edges = new();
    private readonly Dictionary<nint, DeviceInfo> _devices = new();
    private bool _disposed;

    public RawConsumerInput(nint window, bool background, Action<KnobSignal, bool> onEdge, Action<string>? onDisconnect = null,
        Action<string>? probe = null)
    {
        _window = window;
        _onEdge = onEdge;
        _onDisconnect = onDisconnect;
        _probe = probe;
        _callback = WndProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            throw new InvalidOperationException("Could not attach the HID consumer input handler.");
        if (!RegisterRawInputDevices([Registration(DeviceNotify | (background ? InputSink : 0), window)],
                1, (uint)Marshal.SizeOf<RawInputDevice>()))
        {
            var error = Marshal.GetLastWin32Error();
            RemoveWindowSubclass(window, _callback, SubclassId);
            throw new InvalidOperationException($"Raw consumer input registration failed ({error}).");
        }
    }

    private static RawInputDevice Registration(uint flags, nint window) =>
        new() { Page = ConsumerPage, Usage = ConsumerControl, Flags = flags, Window = window };

    private nint WndProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        if (!_disposed)
        {
            try
            {
                if (message == WmInput) ReadInput(lparam);
                else if (message == WmInputDeviceChange && wparam == 2 && _devices.Remove(lparam, out var device))
                {
                    _edges.RemoveDevice(lparam);
                    Marshal.FreeHGlobal(device.PreparsedData);
                    _onDisconnect?.Invoke(device.Name);
                }
            }
            catch { /* Do not unwind a managed exception into Win32. */ }
        }
        return DefSubclassProc(window, message, wparam, lparam);
    }

    private void ReadInput(nint input)
    {
        uint bytes = 0;
        if (GetRawInputData(input, RidInput, 0, ref bytes, HeaderSize) != 0 ||
            bytes < HeaderSize + 8 || bytes > 65536) return;
        var buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (GetRawInputData(input, RidInput, buffer, ref bytes, HeaderSize) != bytes) return;
            var header = Marshal.PtrToStructure<RawHeader>(buffer);
            if (header.Type != 2) return;
            if (header.Device == 0 || header.Size != bytes) { _probe?.Invoke("RAW HID: invalid header"); return; }
            var hid = buffer + (int)HeaderSize;
            var reportLength = Marshal.ReadInt32(hid);
            var reportCount = Marshal.ReadInt32(hid, 4);
            if (reportLength <= 0 || reportCount <= 0 ||
                (long)reportLength * reportCount > bytes - HeaderSize - 8)
            { _probe?.Invoke("RAW HID: invalid report length/count"); return; }
            _probe?.Invoke($"RAW HID: {reportCount} report(s), length {reportLength}");
            var device = GetDevice(header.Device);
            if (device == null) { _probe?.Invoke("RAW HID: device descriptor or button usages unavailable"); return; }
            for (var i = 0; i < reportCount && !_disposed; i++)
            {
                var report = hid + 8 + i * reportLength;
                var count = (uint)device.Usages.Length;
                var result = HidP_GetUsages(0, ConsumerPage, 0, device.Usages, ref count, device.PreparsedData, report, (uint)reportLength);
                if (result != HidpSuccess || count > device.Usages.Length)
                {
                    _probe?.Invoke($"HID parser: status 0x{result:X8}");
                    continue;
                }
                _probe?.Invoke($"HID parser: {count} active usage(s), report ID {Marshal.ReadByte(report):X2}");
                foreach (var (key, down) in _edges.Update(header.Device, Marshal.ReadByte(report), device.Usages.AsSpan(0, (int)count)))
                {
                    if (_disposed) break;
                    _onEdge(new KnobSignal(key, 0, 0, device.Name) { Source = SignalSource.Consumer }, down);
                }
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private DeviceInfo? GetDevice(nint handle)
    {
        if (_devices.TryGetValue(handle, out var cached)) return cached;
        uint chars = 0, bytes = 0;
        if (GetRawInputDeviceName(handle, RidiDeviceName, null, ref chars) != 0 || chars is 0 or > 2048 ||
            GetRawInputDeviceInfo(handle, RidiPreparsedData, 0, ref bytes) != 0 || bytes is 0 or > 65536) return null;
        var name = new StringBuilder((int)chars);
        if (GetRawInputDeviceName(handle, RidiDeviceName, name, ref chars) == uint.MaxValue || name.Length == 0) return null;
        var prep = Marshal.AllocHGlobal((int)bytes);
        var keep = false;
        try
        {
            if (GetRawInputDeviceInfo(handle, RidiPreparsedData, prep, ref bytes) == uint.MaxValue) return null;
            var max = HidP_MaxUsageListLength(0, ConsumerPage, prep);
            if (max is 0 or > 4096) return null;
            var device = new DeviceInfo(name.ToString(), prep, new ushort[max]);
            _devices.Add(handle, device);
            keep = true;
            return device;
        }
        finally { if (!keep) Marshal.FreeHGlobal(prep); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RegisterRawInputDevices([Registration(Remove, 0)], 1, (uint)Marshal.SizeOf<RawInputDevice>());
        RemoveWindowSubclass(_window, _callback, SubclassId);
        foreach (var device in _devices.Values) Marshal.FreeHGlobal(device.PreparsedData);
        _devices.Clear();
    }

    private sealed record DeviceInfo(string Name, nint PreparsedData, ushort[] Usages);
    [StructLayout(LayoutKind.Sequential)] private struct RawInputDevice { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)] private struct RawHeader { public uint Type, Size; public nint Device; public nuint WParam; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wparam, nint lparam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices([In] RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint raw, uint command, nint buffer, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] private static extern uint GetRawInputDeviceInfo(nint device, uint command, nint value, ref uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceName(nint device, uint command, StringBuilder? value, ref uint size);
    [DllImport("hid.dll")] private static extern uint HidP_MaxUsageListLength(int reportType, ushort usagePage, nint preparsedData);
    [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
        [Out] ushort[] usageList, ref uint usageLength, nint preparsedData, nint report, uint reportLength);
}
