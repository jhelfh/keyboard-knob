# Contributing to Keyboard Knob

Build and test on Windows 11 with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The portable release does not need the SDK.

```powershell
dotnet build .\src\KeyboardKnob.Desktop\KeyboardKnob.Desktop.csproj -c Release
dotnet run --project .\tests\KeyboardKnob.Smoke\KeyboardKnob.Smoke.csproj -c Release
dotnet run --project .\src\KeyboardKnob.Desktop\KeyboardKnob.Desktop.csproj
```

- **Reporting input bugs:** include the app version, Windows version, keyboard/firmware, connection mode, expected and actual gesture, and whether the knob uses factory media keys or remapped keys. For input detection failures, follow the diagnostics steps in the [README](README.md). Do not attach your personal `data/` folder.
- **Testing hardware changes:** check both directions, single/double/long press as supported, another audio stream, target relaunch, and closing/reopening the tray app. In automated tests use fake targets rather than driving a real player; the opt-in `-- --live-spotify` smoke check validates session discovery.
- **Maintaining documentation:** update both READMEs when changing setup, features, or limitations. Record only hardware and modes actually verified.
- **Packaging:** run `.\tools\Publish-Portable.ps1`. The output under `artifacts/` is a Windows x64 ZIP plus its SHA-256 file. Never add personal profiles, scripts or diagnostics captures to a release.
