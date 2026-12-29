# ASIO Rate Monitor

A lightweight Windows utility that displays the current sample rate reported by the Dreamus USB Audio Device driver, even when its control panel is hidden.

- Persistent tray indicator and optional taskbar text, such as **44.1 kHz** or **48 kHz**.
- Event-driven updates, with selectable 1, 2, or 5 second polling and automatic fallback when notifications are unavailable.
- Reads driver status without creating audio streams or changing audio settings.

![48 kHz displayed beside the weather widget on the Windows taskbar](figs/preview.png)

[Download for Windows x64](https://github.com/JunyuFan/asio-rate-monitor/releases/latest)

## Updates

### v1.1.9

- **v1.1.9 eliminates the main source of memory growth we identified in the taskbar positioning code. Under normal conditions, memory usage should stabilize over time.**
- **0 bytes allocated** on the managed heap by the layout thread across 10,000 unchanged-layout checks and 10,000 native window geometry reads after warm-up.
- The monitor reuses the current text position when the taskbar layout is unchanged. When needed, a short-lived helper checks for space and exits without opening the audio device.
- Routine automatic positioning queries are at least five seconds apart. Sample rate updates still follow driver notifications or the selected polling interval.
- Added a positioning query count to the status window. Closing the tray menu no longer triggers a new query.

### v1.1.8

- **Private memory growth fell from 44.06 MiB to 0.18 MiB** compared with v1.1.7. The isolated test measured private committed memory over 3,000 taskbar scans after 1,000 warm-up scans.
- Limited UI Automation queries to the taskbar button area to avoid querying the monitor’s own window. Reused the same root element and read button properties in batches.
- Cancelled pending layout updates when taskbar text was disabled and added a memory regression test for repeated positioning.

### v1.1.7

Added a waveform icon for the Windows executable and shortcuts. The system tray icon continues to display the current sample rate.

## Requirements

Windows 10 (1607 or later) or Windows 11 on x64, with .NET Framework 4.8.

Only the Astell&Kern (Dreamus) USB Audio Device driver is supported. Connect one device at a time. The interface is in Simplified Chinese.

## Usage

Extract the release to a writable folder and run `ASIORateMonitor.exe`. Keep `ASIORateMonitor.exe.config` beside it. To upgrade, exit the previous version from the tray menu and extract the new release into the same folder. Keep `settings.ini` to preserve your preferences.

Right-click the tray icon to choose the update mode or toggle taskbar text. Double-click to view status. If event updates stop, select polling. `-- kHz` means the rate is unavailable.

On the primary horizontal taskbar, the readout appears to the left of the weather widget. **If Widgets is off**, the monitor looks for space immediately to the left of the notification area, beside the hidden icons arrow when visible. If there is too little space, the tray icon still shows the sample rate.

If you toggle Widgets and the text stays in its old position, select **重新定位任务栏文字** from the tray menu.

## Build

Exit any instance running from the output folder, then run the build script in PowerShell.

```powershell
.\build.ps1
```

The script uses the C# compiler supplied with .NET Framework, runs 48 automated checks, and creates source and portable release archives in `dist/`. No NuGet packages, ASIO SDK, or vendor header files are required.

For an optional memory regression test, run `.\artifacts\tests\RateTests.exe --layout-stress` on a Windows desktop with room for the readout.

Driver extensions implement `ISampleRateProvider`. Event-capable providers also implement `IChangeNotifications`.

## License

Licensed under the [MIT License](LICENSE). See [NOTICE](NOTICE) for the scope of this license and external runtime components.
