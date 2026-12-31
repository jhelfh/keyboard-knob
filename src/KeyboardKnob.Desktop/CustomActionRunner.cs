using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KeyboardKnob;

public static class CustomActionRunner
{
    public static bool IsSupportedFile(string? file) => !string.IsNullOrWhiteSpace(file) && Path.IsPathFullyQualified(file) &&
        !file.StartsWith(@"\\", StringComparison.Ordinal) &&
        (Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
         Path.GetExtension(file).Equals(".ps1", StringComparison.OrdinalIgnoreCase));

    public static void Launch(ActionBinding binding)
    {
        if (!IsSupportedFile(binding.File)) throw new InvalidOperationException("Expected a local .exe or .ps1 file.");
        var file = Path.GetFullPath(binding.File!);
        if (!File.Exists(file)) throw new FileNotFoundException("Selected file not found.", file);
        bool script = Path.GetExtension(file).Equals(".ps1", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo
        {
            FileName = script ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe") : file,
            WorkingDirectory = Path.GetDirectoryName(file)!,
            UseShellExecute = false,
            CreateNoWindow = script
        };
        if (script)
        {
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-File");
            start.ArgumentList.Add(file);
        }
        if (!string.IsNullOrWhiteSpace(binding.Arguments))
        {
            var argv = CommandLineToArgvW("knob " + binding.Arguments, out var count);
            if (argv == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                for (int i = 1; i < count; i++)
                    start.ArgumentList.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "");
            }
            finally { LocalFree(argv); }
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the configured file.");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}
