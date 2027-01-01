using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace KeyboardKnob;

internal sealed class KnobDiagnosticWindow : Window
{
    private readonly List<IDisposable> _listeners = [];
    private readonly List<string> _lines = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly Stopwatch _clock = new();
    private readonly TextBox _report = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas") };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _start = new() { Content = "Начать / Start" };
    private readonly Button _stop = new() { Content = "Остановить / Stop", IsEnabled = false };
    private readonly Button _copy = new() { Content = "Скопировать / Copy", IsEnabled = false };
    private int _events;

    public KnobDiagnosticWindow()
    {
        Title = "Keyboard Knob // Диагностика / Diagnostics";
        Width = 725; Height = 535; MinWidth = 540; MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _start.Click += (_, _) => Start();
        _stop.Click += (_, _) => Stop();
        _copy.Click += async (_, _) =>
        {
            if (Clipboard == null) return;
            try { await Clipboard.SetTextAsync(_report.Text ?? ""); _status.Text = "Отчёт скопирован / Report copied."; }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            { _status.Text = "Выдели отчёт и скопируй вручную / Select the report and copy manually."; }
        };
        _timer.Tick += (_, _) => Stop();
        Deactivated += (_, _) => { if (_clock.IsRunning) Stop(); };
        Closed += (_, _) => Stop();
        _status.Text = "Полностью выйди из Keyboard Knob через трей, если он запущен. / Exit Keyboard Knob from the tray if running.";
        var header = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Штатные медиасигналы / Stock media input", FontSize = 21, FontWeight = FontWeight.Bold },
                new TextBlock
                {
                    Text = "Нажми «Начать», затем один раз нажми крутилку и поверни по одному щелчку влево и вправо. " +
                        "Не переключай окно. / Click Start, press the knob once, then turn one notch each way. Keep this window focused.",
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _start, _stop, _copy } },
                _status
            }
        };
        _report.Margin = new Thickness(0, 12, 0, 0);
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(header);
        Grid.SetRow(_report, 1);
        layout.Children.Add(_report);
        Content = layout;
    }

    private void Start()
    {
        if (_clock.IsRunning || TryGetPlatformHandle()?.Handle is not { } handle) return;
        _lines.Clear();
        _events = 0;
        _clock.Restart();
        _start.IsEnabled = false; _stop.IsEnabled = true; _copy.IsEnabled = false;
        _status.Text = "Слушаю медиасигналы до 20 секунд / Listening for media signals for up to 20 seconds.";
        Add($"Keyboard Knob {Assembly.GetExecutingAssembly().GetName().Version} | Windows {Environment.OSVersion.Version}");
        if (Mutex.TryOpenExisting(SingleInstance.AppName, out var app))
        {
            app.Dispose();
            Add("WARNING: Keyboard Knob is still running; exit it from the tray for an uncontested test.");
        }
        var collections = MediaCommandProbe.Collections();
        Add($"Raw HID collections (model IDs only): {collections.Length}");
        foreach (var collection in collections) Add("  " + collection);

        static bool MediaOnly(ushort key) => key is >= 0xAD and <= 0xB3;
        static string MediaLabel(ushort key) => new KnobSignal(key, 0, 0, "").Label;
        Attach("WM_APPCOMMAND", () => new MediaCommandProbe(handle, (key, source) =>
            Event($"WM_APPCOMMAND: {MediaLabel(key)} (source 0x{source:X4})")));
        Attach("Raw keyboard", () => new RawKeyboard(handle, signal => Event("RAW KEYBOARD: " + signal.Label), MediaOnly));
        Attach("Keyboard hook", () => new CalibrationKeyboardHook(handle, signal =>
        {
            Event("KEYBOARD HOOK: " + signal.Label);
            return false;
        }, MediaOnly));
        Attach("Raw consumer", () => new RawConsumerInput(handle, background: false, (signal, down) =>
            Event($"RAW CONSUMER: {signal.Label} ({(down ? "down" : "up")})"), probe: Event));
        _timer.Start();
    }

    private void Attach(string name, Func<IDisposable> factory)
    {
        try { _listeners.Add(factory()); Add(name + ": ready"); }
        catch (InvalidOperationException ex) { Add(name + ": " + ex.Message); }
    }

    private void Event(string line)
    {
        if (!_clock.IsRunning) return;
        if (_events++ < 80) Add($"{_clock.Elapsed.TotalSeconds:F2}s  {line}");
        else if (_events == 81) Add("Additional events omitted.");
    }

    private void Add(string line)
    {
        _lines.Add(line);
        _report.Text = string.Join(Environment.NewLine, _lines);
    }

    private void Stop()
    {
        if (!_clock.IsRunning) return;
        _clock.Stop();
        _timer.Stop();
        foreach (var listener in _listeners.AsEnumerable().Reverse()) listener.Dispose();
        _listeners.Clear();
        if (_events == 0) Add("No media events observed on the monitored input paths.");
        _start.IsEnabled = true; _stop.IsEnabled = false; _copy.IsEnabled = true;
        _status.Text = "Готово. Скопируй отчёт. / Finished. Copy the report.";
    }
}
