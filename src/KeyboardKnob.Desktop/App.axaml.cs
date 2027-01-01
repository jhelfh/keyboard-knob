using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace KeyboardKnob;

public sealed partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _window;
    private BackgroundController? _background;
    private readonly ProfileStore _store = ProfileStore.Default();
    private readonly ITargetActions _actions = new WindowsTargetActions();
    private Locale _locale = new(UiLanguage.Russian);
    private TrayIcon? _tray;
    private WindowIcon? _icon;
    private NativeMenuItem? _open, _pause, _exit;
    private RegisteredWaitHandle? _showWait, _exitWait;
    private BackgroundStatus _status = new(BackgroundState.Incomplete);
    private bool _exiting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.DiagnoseKnob)
            {
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                desktop.MainWindow = new KnobDiagnosticWindow { Icon = LoadIcon() };
                base.OnFrameworkInitializationCompleted();
                return;
            }
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => Cleanup();
            try { _locale = new Locale(_store.LoadLanguage()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            CreateTray();
            if (Program.Instance is { } instance)
            {
                _showWait = ThreadPool.RegisterWaitForSingleObject(instance.ShowRequest,
                    (_, _) => Dispatcher.UIThread.Post(ShowEditor), null, Timeout.Infinite, executeOnlyOnce: false);
                _exitWait = ThreadPool.RegisterWaitForSingleObject(instance.ExitRequest,
                    (_, _) => Dispatcher.UIThread.Post(Exit), null, Timeout.Infinite, executeOnlyOnce: true);
            }

            try
            {
                _background = new BackgroundController(_actions, _store);
                _background.Changed += ChangeBackgroundStatus;
                _background.ActionChanged += feedback => _window?.UpdateLastAction(feedback);
                _background.Reload();
            }
            catch (InvalidOperationException ex)
            {
                var failure = new BackgroundStatus(BackgroundState.Error, ex.Message);
                _store.WriteBackgroundStatus(failure);
                ChangeBackgroundStatus(failure);
            }

            if (!Program.LaunchHidden || _tray == null) desktop.MainWindow = CreateEditor();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private MainWindow CreateEditor()
    {
        var editor = new MainWindow(_actions, _store, nativeCapture: true);
        editor.Icon = LoadIcon();
        editor.UpdateBackgroundStatus(_status);
        editor.UpdateLastAction(_background?.LastAction);
        editor.CalibrationChanged += active => _background?.SetCalibrating(active);
        editor.ProfileSaved += () => _background?.Reload();
        editor.LanguageChanged += language => { _locale = new(language); UpdateTray(); };
        editor.Closing += (_, e) =>
        {
            if (_exiting || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) return;
            if (_tray == null) { _desktop?.Shutdown(); return; }
            e.Cancel = true;
            editor.Hide();
        };
        _window = editor;
        return editor;
    }

    private void ShowEditor()
    {
        if (_exiting || _desktop == null) return;
        if (_window == null) _desktop.MainWindow = CreateEditor();
        if (_window == null) return;
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Show();
        _window.Activate();
    }

    private void CreateTray()
    {
        _open = new NativeMenuItem();
        _pause = new NativeMenuItem();
        _exit = new NativeMenuItem();
        _open.Click += (_, _) => ShowEditor();
        _pause.Click += (_, _) =>
        {
            if (_background is { } bg) bg.SetEnabled(bg.Status.State == BackgroundState.Paused);
            UpdateTray();
        };
        _exit.Click += (_, _) => Exit();
        var menu = new NativeMenu();
        menu.Add(_open);
        menu.Add(_pause);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_exit);
        _tray = new TrayIcon { Icon = LoadIcon(), ToolTipText = "Keyboard Knob", IsVisible = true, Menu = menu };
        _tray.Clicked += (_, _) => ShowEditor();
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
        UpdateTray();
    }

    private void ChangeBackgroundStatus(BackgroundStatus status)
    {
        _status = status;
        _window?.UpdateBackgroundStatus(status);
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_open == null || _pause == null || _exit == null) return;
        _open.Header = _locale.Get(TextId.TrayOpen);
        _pause.Header = _locale.Get(_background?.Status.State == BackgroundState.Paused ? TextId.TrayResume : TextId.TrayPause);
        _pause.IsEnabled = _background != null;
        _exit.Header = _locale.Get(TextId.TrayExit);
        if (_tray != null)
            _tray.ToolTipText = _status.Video?.ProcessName is { } process ? $"Keyboard Knob | {process}" : "Keyboard Knob";
    }

    private void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        _desktop?.Shutdown();
    }

    private void Cleanup()
    {
        _exiting = true;
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _background?.Dispose();
        _tray?.Dispose();
    }

    private WindowIcon LoadIcon()
    {
        if (_icon != null) return _icon;
        using var stream = AssetLoader.Open(new Uri("avares://KeyboardKnob.Desktop/Assets/AppIcon.ico"));
        return _icon = new WindowIcon(stream);
    }
}
