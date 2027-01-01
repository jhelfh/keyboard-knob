using System.Runtime.InteropServices;

namespace KeyboardKnob;

internal sealed class MediaCommandProbe : IDisposable
{
    private const uint SubclassId = 3;
    private const uint WmAppCommand = 0x0319, RidiDeviceInfo = 0x2000000B;
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly Action<ushort, uint> _onCommand;
    private bool _disposed;

    public MediaCommandProbe(nint window, Action<ushort, uint> onCommand)
    {
        _window = window;
        _onCommand = onCommand;
        _callback = WndProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            throw new InvalidOperationException("WM_APPCOMMAND listener could not start.");
    }

    internal static ushort Decode(nint parameter) => (((uint)parameter >> 16) & 0x0FFF) switch
    {
        8 => 0xAD, 9 => 0xAE, 10 => 0xAF, 11 => 0xB0, 12 => 0xB1, 13 => 0xB2, 14 => 0xB3, _ => 0
    };

    private nint WndProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        if (!_disposed && message == WmAppCommand && Decode(lparam) is var key && key != 0)
        {
            try { _onCommand(key, ((uint)lparam >> 16) & 0xF000); }
            catch { /* Diagnostics must not interrupt delivery of the original media command. */ }
        }
        return DefSubclassProc(window, message, wparam, lparam);
    }

    // Expose model IDs and collection types only; never log raw device paths or serial numbers.
    internal static string[] Collections()
    {
        uint count = 0;
        var entrySize = (uint)Marshal.SizeOf<RawDeviceListEntry>();
        if (GetRawInputDeviceList(null, ref count, entrySize) != 0 || count is 0 or > 1024) return [];
        var entries = new RawDeviceListEntry[count];
        var read = GetRawInputDeviceList(entries, ref count, entrySize);
        if (read == uint.MaxValue || read > entries.Length) return [];
        var summary = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < read; i++)
        {
            if (entries[i].Type != 2) continue;
            var size = (uint)Marshal.SizeOf<RawDeviceInfo>();
            var info = new RawDeviceInfo { Size = size };
            if (GetRawInputDeviceInfo(entries[i].Handle, RidiDeviceInfo, ref info, ref size) == uint.MaxValue || info.Type != 2) continue;
            summary.Add($"VID {info.Vendor:X4} PID {info.Product:X4} / page {info.UsagePage:X4} usage {info.Usage:X4}");
        }
        return summary.Take(32).ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveWindowSubclass(_window, _callback, SubclassId);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RawDeviceListEntry { public nint Handle; public uint Type; }
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct RawDeviceInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public uint Vendor;
        [FieldOffset(12)] public uint Product;
        [FieldOffset(20)] public ushort UsagePage;
        [FieldOffset(22)] public ushort Usage;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wparam, nint lparam);
    [DllImport("user32.dll")] private static extern uint GetRawInputDeviceList([Out] RawDeviceListEntry[]? devices, ref uint count, uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] private static extern uint GetRawInputDeviceInfo(nint device, uint command,
        ref RawDeviceInfo data, ref uint size);
}
