using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;

namespace KeyboardKnob;

internal sealed class SingleInstance : IDisposable
{
    internal const string AppName = @"Local\KeyboardKnob.Configurator";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private readonly Mutex _owner;
    private readonly MemoryMappedFile _identity;
    internal EventWaitHandle ShowRequest { get; }
    internal EventWaitHandle ExitRequest { get; }

    private SingleInstance(string name, Mutex owner, Version version)
    {
        _owner = owner;
        ShowRequest = new(false, EventResetMode.AutoReset, name + ".Show");
        try
        {
            ExitRequest = new(false, EventResetMode.AutoReset, name + ".Exit");
            try
            {
                _identity = MemoryMappedFile.CreateNew(name + ".Version", sizeof(ulong));
                try
                {
                    using var view = _identity.CreateViewAccessor();
                    view.Write(0, VersionNumber(version));
                }
                catch { _identity.Dispose(); throw; }
            }
            catch { ExitRequest.Dispose(); throw; }
        }
        catch { ShowRequest.Dispose(); throw; }
    }

    internal static SingleInstance? Start(string name, Version version, bool background,
        Func<Version, bool>? stopLegacy = null)
    {
        // Keep version discovery and handoff indivisible across concurrent launches.
        using var launch = new Mutex(false, name + ".Launch");
        if (!Acquire(launch, Wait)) return null;
        try
        {
            var owner = new Mutex(false, name);
            var acquired = false;
            var transferred = false;
            try
            {
                acquired = Acquire(owner, TimeSpan.Zero);
                if (!acquired && !background)
                {
                    var active = ReadVersion(name);
                    var replacing = active is { } number
                        ? VersionNumber(version) > number && Signal(name + ".Exit")
                        : stopLegacy?.Invoke(version) == true;
                    if (replacing) acquired = Acquire(owner, Wait);

                    // Legacy builds do not take the launch lock and may still be starting.
                    if (!acquired)
                    {
                        for (var attempt = 0; attempt < 20; attempt++)
                        {
                            if (Signal(name + ".Show")) break;
                            if (acquired = Acquire(owner, TimeSpan.FromMilliseconds(50))) break;
                        }
                    }
                }
                if (!acquired) return null;
                var instance = new SingleInstance(name, owner, version);
                transferred = true;
                return instance;
            }
            finally
            {
                if (!transferred)
                {
                    if (acquired) owner.ReleaseMutex();
                    owner.Dispose();
                }
            }
        }
        finally { launch.ReleaseMutex(); }
    }

    private static bool Acquire(Mutex mutex, TimeSpan timeout)
    {
        try { return mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var request)) return false;
        using (request) return request.Set();
    }

    private static ulong? ReadVersion(string name)
    {
        try
        {
            using var identity = MemoryMappedFile.OpenExisting(name + ".Version", MemoryMappedFileRights.Read);
            using var view = identity.CreateViewAccessor(0, sizeof(ulong), MemoryMappedFileAccess.Read);
            return view.ReadUInt64(0);
        }
        catch (FileNotFoundException) { return null; }
    }

    private static ulong VersionNumber(Version version) =>
        ((ulong)version.Major << 48) | ((ulong)version.Minor << 32) |
        ((ulong)Math.Max(0, version.Build) << 16) | (uint)Math.Max(0, version.Revision);

    internal static bool StopLegacy(Version currentVersion)
    {
        const string product = "KeyboardKnob.Desktop";
        using var current = Process.GetCurrentProcess();
        var matches = new List<Process>();
        var candidates = Process.GetProcessesByName(product);
        try
        {
            foreach (var candidate in candidates)
            {
                try
                {
                    if (candidate.Id == current.Id || candidate.SessionId != current.SessionId) continue;
                    var info = candidate.MainModule?.FileVersionInfo;
                    // v0.4.3 ships only a Show event, and closing its window just hides it.
                    if (info?.ProductName == product && info.OriginalFilename == product + ".dll" &&
                        Version.TryParse(info.FileVersion, out var version) &&
                        version == new Version(0, 4, 3, 0) && version < currentVersion)
                        matches.Add(candidate);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
            if (matches.Count != 1) return false;
            try
            {
                if (!matches[0].HasExited) matches[0].Kill();
                return matches[0].WaitForExit((int)Wait.TotalMilliseconds);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
        }
        finally { foreach (var candidate in candidates) candidate.Dispose(); }
    }

    public void Dispose()
    {
        _identity.Dispose();
        ExitRequest.Dispose();
        ShowRequest.Dispose();
        _owner.ReleaseMutex();
        _owner.Dispose();
    }
}
