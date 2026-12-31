using System.Runtime.InteropServices;

namespace KeyboardKnob;

internal sealed class GlobalHotkeys : IDisposable
{
    private const uint HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly Dictionary<int, Gesture?> _registered = new();
    private readonly SubclassProc _callback;
    private readonly Action<Gesture> _onHotkey;
    private nint _handle;
    public nint Window => _handle;

    public GlobalHotkeys(Action<Gesture> onHotkey)
    {
        _onHotkey = onHotkey;
        _callback = WndProc;
        _handle = CreateWindowEx(0, "STATIC", "Keyboard Knob Message Sink", 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
        if (_handle == 0) throw new InvalidOperationException($"Message window: {Marshal.GetLastWin32Error()}");
        if (!SetWindowSubclass(_handle, _callback, 1, 0))
        {
            DestroyWindow(_handle);
            _handle = 0;
            throw new InvalidOperationException("Could not attach global input handler.");
        }
    }

    public bool TryRegister(IReadOnlyDictionary<Gesture, KnobSignal> signals, out KnobSignal? conflict)
    {
        Clear();
        foreach (var (gesture, signal) in signals.OrderBy(binding => binding.Key))
        {
            int id = (int)gesture + 1;
            if (!RegisterHotKey(_handle, id, gesture == Gesture.Press ? NoRepeat : 0, signal.VirtualKey))
            {
                // Raw HID still works without this best-effort reservation of the translated media key.
                if (signal.Source == SignalSource.Consumer) continue;
                Clear();
                conflict = signal;
                return false;
            }
            _registered[id] = signal.Source == SignalSource.Consumer ? null : gesture;
        }
        conflict = null;
        return true;
    }

    public void Clear()
    {
        foreach (var id in _registered.Keys) UnregisterHotKey(_handle, id);
        _registered.Clear();
    }

    private nint WndProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        if (message == HotkeyMessage && _registered.TryGetValue((int)wparam, out var gesture))
        {
            try { if (gesture is { } key) _onHotkey(key); }
            catch { /* Do not unwind a managed exception into Win32. */ }
            return 0;
        }
        return DefSubclassProc(window, message, wparam, lparam);
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        Clear();
        RemoveWindowSubclass(_handle, _callback, 1);
        DestroyWindow(_handle);
        _handle = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wparam, nint lparam);
}
