# Mic Toggle

A tiny Windows tray app that turns your microphone on and off with one click or a hotkey.

Made for Bluetooth headsets. When an app uses a Bluetooth headset's microphone, Windows switches the
headset into "hands-free" mode and everything you hear turns muffled and mono. Turning the headset mic
**off** keeps it in high-quality stereo mode, which is great for gaming solo. Turn it back **on** when you
need to talk.

It works with any microphone, not just Bluetooth ones.

## Features

- **One click** on the tray icon toggles the mic
- **Global hotkey:** `Ctrl+Alt+M`, works in-game
- **Pick which mic** to control (right-click > Microphone)
- **Start with Windows** option
- Optional notifications when the mic switches
- Icon follows the real state, even if you change it in Windows Sound settings or the headset disconnects
- Single small `.exe`, no installer, no dependencies (uses .NET Framework 4, built into Windows 10/11)

| Icon | Meaning |
|---|---|
| Green mic | Mic on |
| Red crossed-out mic | Mic off |
| Gray mic | Selected mic not connected |

## Download

Grab `MicToggle.exe` from the [latest release](../../releases/latest) and run it. Because the exe isn't
code-signed, Windows SmartScreen may warn you the first time: click **More info > Run anyway**, or build it
yourself (below).

The icon appears next to the clock. Windows 11 often hides new icons behind the **^** arrow; drag it onto
the taskbar to keep it visible.

## Usage

- **Left-click** the icon or press **Ctrl+Alt+M** to toggle the mic.
- **Right-click** for the menu: choose the microphone, start with Windows, notifications, hotkey,
  Windows Sound settings, and Exit.

Some apps (games, Discord) only notice a mic change when they restart. If the sound stays muffled after
turning the mic off, restart that app.

## Build from source

No Visual Studio or SDK needed. In the project folder run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This compiles `MicToggle.cs` into `MicToggle.exe` using the C# compiler that ships with Windows.

## How it works

Turning the mic "off" disables the recording device, exactly like right-clicking it in
**Sound settings > Recording > Disable**. It uses the `IPolicyConfig` COM interface, which is undocumented
but has been stable since Windows 7 and is used by many audio tools. A future Windows update could break it.

## Uninstall

1. Right-click the icon, untick **Start with Windows**, then **Exit**.
2. Delete `MicToggle.exe` and the settings folder `%APPDATA%\MicToggle`.

If you exit while the mic is off, it stays off: turn it back on first, or re-enable it in Sound settings.

## License

[MIT](LICENSE)
