using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace KeyboardKnob;

// Short-lived fallback for an armed calibration row; never blocks or logs input.
internal sealed class CalibrationKeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const uint KeyDown = 0x100, SysKeyDown = 0x104;
    private const uint FlagExtended = 1, FlagInjected = 0x10;
    private readonly nint _window;
    private readonly Func<KnobSignal, bool> _onSignal;
    private readonly Func<ushort, bool> _accept;
    private readonly HookProc _proc;
    private nint _hook;
    private bool _queued;

    public CalibrationKeyboardHook(nint window, Func<KnobSignal, bool> onSignal, Func<ushort, bool>? accept = null)
    {
        _window = window;
        _onSignal = onSignal;
        _accept = accept ?? KnobSignal.IsSupportedKey;
        _proc = Observe;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
        if (_hook == 0)
            throw new InvalidOperationException($"Extra calibration input unavailable ({Marshal.GetLastWin32Error()}).");
    }

    private nint Observe(int code, nuint message, nint data)
    {
        if (code >= 0 && !_queued && (message == KeyDown || message == SysKeyDown) && GetForegroundWindow() == _window)
        {
            var input = Marshal.PtrToStructure<KeyData>(data);
            var key = (ushort)input.VirtualKey;
            // Treat only the keys this milestone can represent. Do not retain or record other input.
            if ((input.Flags & FlagInjected) == 0 && _accept(key))
            {
                _queued = true;
                var signal = new KnobSignal(key, (ushort)input.ScanCode, (ushort)((input.Flags & FlagExtended) != 0 ? 2 : 0), "");
                Dispatcher.UIThread.Post(() =>
                {
                    if (_hook != 0 && !_onSignal(signal)) _queued = false;
                }, DispatcherPriority.Background);
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    public void Dispose()
    {
        if (_hook != 0) { UnhookWindowsHookEx(_hook); _hook = 0; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct KeyData { public uint VirtualKey, ScanCode, Flags, Time; public nuint Extra; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint HookProc(int code, nuint message, nint data);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint SetWindowsHookEx(int type, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
