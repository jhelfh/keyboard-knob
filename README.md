<p align="center"><img src="docs/images/icon.png" width="88" alt="Keyboard Knob rotary dial icon"></p>

<h1 align="center">Keyboard Knob</h1>
<p align="center"><strong>Make your keyboard knob control the app you choose.</strong></p>

<p align="center">
  <a href="https://github.com/jhelfh/keyboard-knob/releases/latest"><img src="https://img.shields.io/badge/Download-Windows_11_x64-9bea8b?labelColor=101a12" alt="Download for Windows 11 x64"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-9bea8b?labelColor=101a12" alt="MIT license"></a>
</p>
<p align="center"><strong>English</strong> · <a href="README.ru.md">Русский</a></p>

Adjust Spotify's volume without touching system volume, switch tracks while a game has focus, or run a local script with a long press. Keyboard Knob is a portable Windows tray app with an English and Russian interface.

<p align="center"><img src="docs/images/configurator.png" width="760" alt="Keyboard Knob in Terminal Green: signal map, demo player and gesture assignments"></p>

## Get started

1. Download the [latest Windows x64 ZIP](https://github.com/jhelfh/keyboard-knob/releases/latest), extract it to a writable folder and run `KeyboardKnob.Desktop.exe`. No installer or separate .NET runtime is required.
2. In **Signal Map**, use **Capture** to record a press, one notch left and one notch right.
3. In **Target App**, select the running app you want to control. If it's missing, start it and choose **Refresh**.
4. Choose a preset or assign the gestures yourself. Select **Save Profile** to activate the bindings. Closing the window keeps the app in the tray; **Exit** in the tray menu stops it.

## Gestures

| Built-in preset | Single press | Double press | Long press | Turn left / right |
| --- | --- | --- | --- | --- |
| Music / track control | Play / pause | Next track | Previous track | Volume down / up |
| Music / quick mute | Play / pause | Next track | Mute / unmute | Volume down / up |
| Volume only | Mute / unmute | None | None | Volume down / up |

Presets fill the action rows without changing the target or calibration. Save your own via **Save as Preset**. The second press must begin within **280 ms** of the first release; a hold fires once at **550 ms** and does not also trigger a single press. A volume step is **3 percentage points**.

**Run File / Script** can launch a user-selected local `.exe` or `.ps1` with optional arguments. The **Test** button checks a draft action without saving it and asks for confirmation before launching a custom command. Scripts run under your account without elevation or bypassing the PowerShell execution policy.

## Compatibility

| Area | What to expect |
| --- | --- |
| **Verified setup** | Windows 11 x64, wired Royal Kludge **RK R87 Pro** and Spotify desktop. Do not assume the same result on every model, firmware or connection mode. |
| **Rebindable knobs** | Three distinct keys such as `F22`, `F23` and `F24` work if Windows makes them available. Hotkeys match the key, not the physical keyboard. |
| **Stock media knobs** | Supported HID Consumer Control reports can be captured directly. Windows may also handle the original media command and change system volume or mute. Long press needs hardware that reports both press and release. |
| **Target apps** | Playback and track changes need a Windows media session; volume and mute need an active audio session. Media commands do not start a closed target. |

**Nothing captured?** Exit Keyboard Knob from the tray, then run `Knob-Diagnostics.cmd`. Select **Start**, press once and turn one notch each way without switching windows, then select **Stop → Copy**. The report stays local until you share it and does not include typed text, device serial numbers or your profile. When [reporting a problem](https://github.com/jhelfh/keyboard-knob/issues/new), include the version, keyboard model, connection mode and the report.

## Make it yours

**Theme** opens a live preview of Terminal Green, Graphite, Light, Amber Terminal and the light-pink Sakura theme. You can also change the accent color and font. **Apply** saves the appearance separately from your gesture settings; **Cancel** restores the previous appearance.

<details>
<summary>Preview the Sakura theme</summary>

<img src="docs/images/sakura.png" width="760" alt="Keyboard Knob in the light-pink Sakura theme">

</details>

## Updates and portable settings

- **Back up:** use **Data Folder** to locate `data/`. It holds your profile, calibration, presets and appearance. Release ZIPs never include personal settings.
- **Update:** save pending edits, replace the program files with those from the new ZIP and keep `data/`. If Windows reports that the executable is in use, exit from the tray before replacing it. Launching a newer build from a different folder replaces a supported older tray instance but does not copy its settings to the new folder.
- **Start at sign-in:** open `shell:startup` and add a shortcut targeting `"C:\Path\To\KeyboardKnob.Desktop.exe" --background`. A background launch does not replace a running instance.

## Project

[Build and contribute](CONTRIBUTING.md) · [Roadmap to 1.0](docs/ROADMAP.md) · [Original MVP spec (Russian)](SPEC.md) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Keyboard Knob is built with C# and Avalonia and distributed under the [MIT License](LICENSE).
