using Avalonia;
using System.Reflection;

namespace KeyboardKnob;

internal static class Program
{
    internal static SingleInstance? Instance { get; private set; }
    internal static bool LaunchHidden { get; private set; }
    internal static bool DiagnoseKnob { get; private set; }

    [STAThread]
    private static void Main(string[] args)
    {
        DiagnoseKnob = args.Contains("--diagnose-knob", StringComparer.OrdinalIgnoreCase);
        if (DiagnoseKnob)
        {
            AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            return;
        }
        LaunchHidden = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(Program).Assembly;
        var version = BuildVersion.ForHandoff(assembly.GetName().Version!,
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
        using var instance = SingleInstance.Start(SingleInstance.AppName, version, LaunchHidden, SingleInstance.StopLegacy);
        if (instance == null) return;
        Instance = instance;
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
