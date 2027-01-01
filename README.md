<p align="center"><img src="docs/images/icon.png" width="88" alt="Keyboard Knob icon: a green rotary dial"></p>

<h1 align="center">Keyboard Knob</h1>

<p align="center"><strong>Your keyboard knob. Your shortcuts. Your app.</strong></p>

<p align="center">
  <a href="https://github.com/jhelfh/keyboard-knob/releases/latest"><img src="https://img.shields.io/badge/download-Windows_11_x64-9bea8b?labelColor=101a12" alt="Download for Windows 11 x64"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-9bea8b?labelColor=101a12" alt="MIT license"></a>
</p>

Keyboard Knob turns a keyboard's rotary encoder into a controller for one app. Use it to change Spotify's volume without touching the rest of the system, switch tracks without leaving a game, or run a local script with a long press. It runs in the Windows system tray and defaults to an ASCII terminal look.

<p align="center"><img src="docs/images/configurator.png" width="760" alt="Keyboard Knob configurator with signal capture, a demo player selected, and action settings for five gestures"></p>
<p align="center">Demo profile shown. The portable download does not contain a saved profile.</p>

## Quick start

1. Download the [latest Windows x64 ZIP](https://github.com/jhelfh/keyboard-knob/releases/latest) and extract it to a writable folder. Run `KeyboardKnob.Desktop.exe`. No installer or separate .NET runtime is required.
2. Under **Signal Map**, click **Capture** in each row and do the matching motion: press the knob, turn left, turn right. Try the stock bindings first. The app can read supported HID Consumer Control buttons, such as Mute, directly from the keyboard without VIA.
3. In **Target App**, pick the running desktop app you want to control. If it's not listed, start it first and click **Refresh**.
4. Choose a preset under **Gesture Actions** or set the five actions yourself, then click **Save Profile**. Close the window to keep the bindings active in the tray. To stop the app completely, choose **Exit** from its tray menu.

## Gestures and presets

| Preset | Single press | Double press | Long press | Turn left / right |
| --- | --- | --- | --- | --- |
| Music / track control | Play / pause | Next track | Previous track | Volume down / up |
| Music / quick mute | Play / pause | Next track | Mute / unmute | Volume down / up |
| Volume only | Mute / unmute | None | None | Volume down / up |

Presets only fill the action rows. They don't select an app, change calibration, or include local files. The second press must begin within **280 ms** after the first release. A hold fires once at **550 ms** and does not also trigger a single press. You can also assign **Run File / Script** to a gesture and choose a local `.exe` or `.ps1` with optional arguments. Files run under your account without elevation; the app does not bypass PowerShell's execution policy.

To make your own preset, set the five action rows and click **Save as Preset**. Your named presets appear under **My presets** in the same selector; you can update or remove them without changing your active profile. **Test** on any row tries the draft action without saving. A custom file or command is shown for confirmation before a manual test launch. To switch the active background bindings, click **Save Profile**.

## Compatibility

- **System:** Windows 11 x64. The wired Royal Kludge **RK R87 Pro** has been tested. Other keyboards can work if the knob emits three distinct Windows key signals that can be registered globally; other models have not been verified yet.
- **Input:** Standard HID Consumer Control button reports can bind Mute, Volume Down/Up, Previous/Next Track, Stop, and Play/Pause directly. If Windows also handles the original media command, it may still toggle system mute or change system volume; the app shows a warning for such bindings. Long press needs hardware that reports separate press and release events. Rebindable knobs can also use `F13`–`F24`. Unlike device-specific HID bindings, keyboard hotkeys are keyed by the virtual key, so another keyboard sending the same key can trigger the action too.
- **Apps:** Track and playback commands require a controllable [Windows media session](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager). Per-app volume and mute use [Windows Core Audio](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nn-audioclient-isimpleaudiovolume) and require an audio session. Spotify desktop has been tested. A closed target is not launched by media or volume actions.

## Appearance

Select **Theme** next to RU/EN to preview Terminal Green, Graphite, Light, Amber Terminal, or Sakura. Sakura uses a light pink palette with darker rose accents and no artwork. Pick an accent from the swatches or open the color picker for more shades. Choose an interface font or keep the theme default. **Apply** saves your choices in `data/theme.json`, independently of the knob profile. **Cancel** restores the previously saved appearance, and **Reset** previews the original green terminal style.

## Diagnose an undetected knob

Exit Keyboard Knob from the tray, then run **Knob-Diagnostics.cmd** from the extracted portable folder. Click **Start**, press the knob once, and turn one notch each way without switching windows. Then click **Stop** and **Copy**. Include your keyboard model and connection mode with the report. Diagnostics only records media-control events and HID collection model IDs; it does not record typed keys, serial numbers, or your profile, and does not send anything automatically.

## Portable data and startup

Settings and personal presets are stored in `data/` next to the executable. Click **Data Folder** to open it. Copy the executable and `data/` together if you want to bring your own settings to another writable folder. If you're sharing the app with someone else, give them the clean release ZIP, not your personal `data/` folder. Scripts kept inside `data/` use relative paths; external files keep their absolute paths. On a new machine, you may need to select the target or recalibrate the keyboard.

To start at sign-in, press `Win+R`, enter `shell:startup`, and add a shortcut whose target is `"C:\Path\To\KeyboardKnob.Desktop.exe" --background`. The flag starts the tray app without opening the editor. If you move the folder later, update the shortcut path. Launching the same or an older version normally reopens the running window. Launching a newer version normally replaces the tray instance, including v0.4.3 with its original executable name. Background launches never replace a running instance. Settings stay in their portable folder; save any pending profile edits before upgrading.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows. The app is written in C# with [Avalonia](https://avaloniaui.net/).

```powershell
dotnet build .\src\KeyboardKnob.Desktop\KeyboardKnob.Desktop.csproj
dotnet run --project .\tests\KeyboardKnob.Smoke\KeyboardKnob.Smoke.csproj
dotnet run --project .\src\KeyboardKnob.Desktop\KeyboardKnob.Desktop.csproj
```

The smoke suite covers calibration, portable profiles, presets, gesture timing, localization and custom launches. For an optional live target-discovery check, open Spotify desktop and pass `-- --live-spotify` to the smoke project. The project is MIT-licensed; see [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).

To reproduce the release ZIP, run `.\tools\Publish-Portable.ps1`. It publishes a self-contained executable and includes licensing text and a SHA-256 checksum, without importing local data.
