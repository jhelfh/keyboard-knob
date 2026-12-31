using Avalonia;

namespace KeyboardKnob;

internal static class Program
{
    private const string ShowEventName = @"Local\KeyboardKnob.Configurator.Show";
    internal static EventWaitHandle? ShowRequest { get; private set; }
    internal static bool LaunchHidden { get; private set; }

    [STAThread]
    private static void Main(string[] args)
    {
        LaunchHidden = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        using var instance = new Mutex(true, @"Local\KeyboardKnob.Configurator", out var first);
        if (!first)
        {
            if (LaunchHidden) return;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try { using var other = EventWaitHandle.OpenExisting(ShowEventName); other.Set(); return; }
                catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(50); }
            }
            return;
        }
        using var request = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ShowRequest = request;
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
