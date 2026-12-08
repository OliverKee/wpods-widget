# WPods Widget

A small always-on-top window for Windows that shows the state of your AirPods: battery, heart rate, listening mode and volume. It is an unofficial companion to [WPods](https://github.com/FPNDev/wpods) and does nothing without it.

| Full card | Compact |
|---|---|
| ![Full card with battery, heart rate, volume and listening mode](docs/full.png) | ![Compact ring with battery, heart rate and mode button](docs/compact.png) |

## What it shows

- **Battery** of the left bud, the right bud and the case. A ring turns red at 20 % or less.
- **Heart rate** with a short history line, while WPods is streaming it.
- **Volume** of the AirPods in Windows, while they are a playback device.
- **Listening mode**: Noise Cancellation, Adaptive or Transparency.

In the compact view the outer white ring is the volume, the inner green ring is the average battery of the buds, and the button at the bottom shows the listening mode.

## Requirements

- Windows 10 or 11, 64-bit
- [WPods](https://github.com/FPNDev/wpods), installed and running
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

Tested only with WPods 0.4.5 and AirPods Pro 3.

## Download

Download `WPodsWidget.exe` from the [latest release](https://github.com/olivierisKee/wpods-widget/releases/latest) and run it. There is nothing to install.

The file is not signed, so Windows SmartScreen may warn you the first time. Choose **More info**, then **Run anyway**.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet publish src/WPods.Widget/WPods.Widget.csproj -c Release -o publish
publish\WPodsWidget.exe
```

Close the widget before you build it again, otherwise the build cannot replace the running file.

To run the tests:

```powershell
dotnet test tests/WPods.Widget.Tests/WPods.Widget.Tests.csproj
```

## Set up mode switching

WPods has no public interface, so the widget switches the listening mode by pressing the keyboard shortcuts you set in WPods.

1. Open the keyboard shortcuts settings in WPods.
2. Assign a shortcut to each of Noise Cancellation, Adaptive and Transparency.

The widget reads the shortcuts from the WPods settings on its own. A mode without a shortcut cannot be selected from the widget; the other modes still work.

## Controls

| Action | What it does |
|---|---|
| Drag the widget | Moves it. On release it snaps to the nearest screen corner. |
| Minimize button | Switches to the compact view. |
| Double-click the compact view | Switches back to the full card. |
| Right-click, or the gear button | Opens the menu: Compact view, Don't snap to corner, Start with Windows, Close. |
| Click a mode button | Switches to that listening mode. |
| Click the mode button in the compact view | Steps to the next mode: Noise Cancellation, Adaptive, Transparency. |
| Drag the volume bar | Sets the volume. |
| Mouse wheel over the volume row or the compact view | Changes the volume by 2 % per notch. |
| Click the volume percentage | Mutes or unmutes. |

The widget keeps its position and view in `%LOCALAPPDATA%\WPodsWidget\settings.json`.

## How it works

- **State** comes from the WPods log, `%LOCALAPPDATA%\WPods\logs\wpods.log`. The widget follows the file and decodes the AirPods packets that WPods writes into it.
- **Mode switching** sends the key presses of the shortcuts stored in `%LOCALAPPDATA%\WPods\settings.json`.
- **Volume** is read and set directly in Windows, without WPods.

The widget sends nothing over the network.

## Known limitations

- The widget depends on the format of the WPods log, which is undocumented and can change with any WPods release.
- The data is about 0.5 to 1 second behind, because WPods writes its log in batches.
- Each mode switch makes WPods show its own notification.
- The case reports its battery only while it is open. After that the widget shows the last known level, dimmed.
- After you take the buds out and put them back in, WPods 0.4.5 does not resume the heart rate. Turn heart rate off and on in WPods. This is a WPods issue, not a widget one.

## License

[GPL-3.0](LICENSE). The heart-rate decoding is derived from the heart-rate parser in [WPods](https://github.com/FPNDev/wpods), which is licensed under GPL-3.0.

WPods Widget is not affiliated with WPods or with Apple. AirPods is a trademark of Apple Inc.
