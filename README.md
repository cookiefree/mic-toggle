# Mic Toggle

![Mic Toggle: the tray menu](docs/hero.png)

A Windows tray icon that turns your microphone on and off with one click or a hotkey (`Alt+M` by default).

Useful for Bluetooth headsets: while the headset mic is on, Windows plays everything in muffled call
quality. Turn the mic off for full sound, and back on when you need to talk.

## Install

1. Download `MicToggle.exe` from the [latest release](../../releases/latest).
2. Run it. If SmartScreen warns, click **More info > Run anyway**.
3. The icon appears next to the clock (possibly behind the **^** arrow).

To check that the exe was built from this repo by GitHub Actions:

```powershell
gh attestation verify MicToggle.exe --repo cookiefree/mic-toggle
```

Right-click the icon for options: microphone, hotkey, icon style, sound and **Start with Windows**.

![Icon styles](docs/styles.png)

![Change the shortcut](docs/shortcut.png)

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

## License

[MIT](LICENSE)
