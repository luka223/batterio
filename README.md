<p>
  <img src="https://img.shields.io/badge/Windows%2011-x64%20only-0078D4?logo=windows11&logoColor=white" alt="Windows 11 only">
</p>

<h1>
  <img src="src/Batterio.App/Resources/AppIcon/appicon.svg" alt="Batterio icon" width="40" height="40" align="absmiddle">
  Batterio
</h1>

A Windows 11 x64 system tray app that shows the battery level of wireless gaming peripherals.

Supported devices:

- **Keychron Q1 HE**: battery through the **Keychron Link** 2.4 GHz receiver. This requires **custom firmware** that makes the keyboard report its battery; with the stock firmware, or while the keyboard is asleep or off, it shows as offline. The firmware is available in [luka223/qmk_firmware](https://github.com/luka223/qmk_firmware). **Flash it at your own risk**: flashing custom firmware can brick your keyboard and may void its warranty.
- **Logitech G Pro X2 Superstrike**: over USB-C cable or Lightspeed receiver
- **Logitech G Pro X2 Lightspeed**: through its receiver
- **SteelSeries Arctis Nova Pro Omni**: headset and reserve battery through the GameHub (hub must be in **USB-1** mode)
- **Logitech MX Master 3S** and **Logitech MX Keys Mechanical**: over **Bluetooth** (verified on hardware) or through their **Logi Bolt** receiver (*experimental, unverified on hardware*). Each device is handled on its own, so the mouse can be on Bolt and the keyboard on Bluetooth, and a device you do not own is not listed. A sleeping device, or one switched to another Easy-Switch channel, shows as offline, and is read again within moments of waking up or being switched back.

Plugging in or unplugging a cable, receiver or hub, or a device changing transport (for example the Superstrike going from its Lightspeed receiver to its cable to charge), updates its battery right away instead of at the next poll. Devices coming back from sleep are also read right away where the device, its receiver or Windows announces it: the MX devices (Bluetooth and Bolt), the Keychron Q1 HE (Batterio listens for the report the firmware pushes every couple of seconds, so a wake shows within about 2 seconds), the SteelSeries Arctis Nova Pro Omni (the hub announces the headset connecting, about 5 seconds after you switch it on, once it has connected to GameHub) and the Superstrike on its Lightspeed receiver (the receiver announces the mouse waking up after it went to sleep). Going away is noticed the same way: when the Omni is switched off, the Superstrike falls asleep on its receiver, or the Keychron stops reporting, the device shows as offline about 3 seconds after its hub or receiver announces it (about 9 seconds for the Keychron, which is noticed by its silence), instead of keeping its last battery level until the next poll. The short wait means a brief dropout does not flash offline, and a device that still answers is never shown as offline. The MX devices show offline at the next poll for now, because their Bluetooth and Bolt "disconnected" signals have not been checked on hardware yet. Batterio only listens to what is announced and never sends a request just to find out whether a device is awake. For the Lightspeed headset a wake-up is not announced in a way that has been verified on hardware, so it shows at the next poll, when the popup opens, or on Refresh. If a device has several matching receivers plugged in, the first one that answers is used. The Superstrike is read through its receiver first; its cable is used when the receiver reports the mouse as gone or does not answer.

Left-click the tray icon to open the popup, right-click it for the menu (Settings, Close). Batterio sends a Windows notification once per run when a device drops below 30% and when it is fully charged.

### Taskbar strip

Devices can also show their battery level on the taskbar, next to the system tray: a mouse, keyboard or headphones glyph, the percentage, and an amber lightning bolt while charging. It is off by default. In **Settings**, tick the **Taskbar** box of a device (it needs the **Popup** box ticked as well). The number turns yellow from 20% to 40% and red below 20%, as in the popup (it stays in the normal colour while charging, like the popup's green battery). A device that is offline or disconnected stays on the strip, dimmed, with `--` instead of a percentage. For the SteelSeries Arctis Nova Pro Omni only the main battery is shown. Clicking the strip works like clicking the tray icon: left-click toggles the popup, right-click opens the menu.

The strip is shown on the primary taskbar only, and only while the taskbar is at the bottom of the screen. On a crowded, left-aligned taskbar it can overlap pinned apps.

### Analytics

Batterio can keep a history of your devices' battery levels and show how fast each one drains. It is **opt-in and off by default**: nothing is recorded, and no file is created, until you tick **Battery analytics** in **Settings**.

While it is on, click a device in the popup to open its analytics window: the battery range of each of the last 10 days (its first to its last reading, for example `100% – 95%`), **Last charged on**, **Charged to** and **Average battery life** (how many days a full battery lasts).

- **What is recorded:** each device's battery percentage and charging flag, with a time, whenever it changes and at least every 30 minutes while Batterio runs and the device answers. Only the headset battery of the SteelSeries Arctis Nova Pro Omni is recorded, not the reserve battery.
- **Where:** `%LocalAppData%\Batterio\analytics.db`, a local SQLite file. It is never sent anywhere.
- **How long:** one year. Older samples are removed automatically.
- **Turning it off:** unticking the box asks for confirmation, then stops recording and permanently deletes the analytics file. If a file is in use at that moment, it is removed the next time Batterio starts. Analytics being off at start also removes any file left behind, except when `settings.json` could not be loaded: Batterio then uses default settings (and says so at the top of Settings), cannot tell whether you had analytics on, and keeps `analytics.db`. Settings then offers a **Delete analytics.db** button.

How the numbers are worked out:

- Days are local days. Each day shows its first and its last reading (`100% – 95%`, or one value when they are the same). A day with no readings, such as one the PC was off, shows `–`. Today counts as a day so far. A lightning bolt marks a day with a charge.
- Each day's bar is the whole battery: empty for what was already used when the day began, **red** for what was used during the day (first minus last reading), and **blue** for the charge left at the end of the day.
- On a day with a charge the bar shows amounts instead: **red** for everything discharged that day, **green** for everything charged, and **blue** for the rest. Every plug-in of the day is added up: `30% → 100% → 95% → 100% → 97%` is 8% discharged and 75% charged. Red comes first, then green, so `30% → 100% → 50%` (50% discharged, 70% charged) is drawn half red and half green. The text still shows the first and the last reading (`30% – 97%`), and the change between one day's last reading and the next day's first belongs to neither day.
- **Last charged on** is when the latest charge ended, or **Charging now**. **Charged to** is the highest level of that charge (**so far** while it is still charging). A rise of 10 points or more between two readings while not charging is treated as a charge that happened unseen, for example on another PC. After a gap of 6 hours or more, a rise of 3 points is enough.
- **Average battery life** is a rate over elapsed time, so days the PC was off still count: the battery drains whether or not Batterio is running. A reading of 100% on Monday and 70% on Saturday is 30 points over five days, 6 a day. The last 30 days are split at every charge, and the time spent charging, or before a charge that was not seen, is left out. If the device is first seen charging after a gap, at a level below its last reading (80% on Monday, then charging at 30% on Friday), the drop down to that level still counts. A small bounce up (voltage-based levels move by a point or two) is ignored, so `50 → 51 → 50` counts as no use. The result is `100 / points lost per day`. It shows **Not enough data yet** until at least 3 days and 5 percentage points of discharge have been measured.

## Screenshots

- **Popup**

  ![Popup](docs/screenshots/popup3.png)

- **Taskbar strip**

  ![Taskbar strip](docs/screenshots/taskbar.png)

- **Disabled (turned off) device**

  ![Disabled device](docs/screenshots/disabled-device.png)

- **Tray menu**

  ![Tray menu](docs/screenshots/tray-menu.png)

- **Settings**

  ![Settings](docs/screenshots/settings4.png)

- **Analytics**

  ![Analytics](docs/screenshots/analytics3.png)

## Technologies

- .NET 10 (SDK pinned in `global.json`) and .NET MAUI on WinUI / Windows App SDK
- Raw HID communication (Logitech HID++, SteelSeries vendor protocol)
- NativeAOT launcher that starts and supervises the WinUI runtime process

## Project layout

| Path | Purpose |
| --- | --- |
| `src/Batterio.Core` | Device adapters, polling, notifications logic, settings |
| `src/Batterio.App` | MAUI/WinUI tray app, popup and native taskbar strip (`Batterio.Runtime.exe`) |
| `src/Batterio.Startup` | NativeAOT launcher (`Batterio.App.exe` / `Batterio.exe`) |
| `tests/` | Unit tests plus manual startup and notification probes |
| `eng/` | Publish scripts |

New devices are added by implementing `IBatteryAdapterFactory` / `IBatteryAdapter` and registering them in `MauiProgram` and `BuiltInDevices.Create()`.

## Prerequisites

**Running**: nothing to install. Both publish outputs are self-contained: the .NET runtime and the Windows App Runtime are bundled, the launcher is compiled with NativeAOT, and devices are read through the HID APIs built into Windows. Logitech G HUB, Logi Options+ and SteelSeries GG are not needed; Batterio opens devices in shared mode, so it also runs alongside them.

**Building** requires:

- **.NET 10 SDK**, the version pinned in `global.json`, to build and publish the solution.
- **.NET MAUI Windows workload** (`dotnet workload install maui-windows`), because the tray app and popup are a MAUI/WinUI project.
- **Visual Studio C++ x64 build tools** (the "Desktop development with C++" workload, or the Build Tools equivalent with the Windows SDK), because NativeAOT compiles the launcher to native code and needs the MSVC linker and Windows SDK libraries.
- **Windows App Runtime 2.x**, only for Debug runs (`dotnet run`, or F5 in Visual Studio). Only Release builds bundle the Windows App SDK, so a Debug build loads the runtime installed on the machine and fails to start without it. Published builds do not need it.

## Build and run

```powershell
dotnet restore Batterio.sln --configfile NuGet.Config --runtime win-x64
dotnet build Batterio.sln -c Release --no-restore
dotnet test Batterio.sln -c Release --no-build
dotnet run --project src/Batterio.App/Batterio.App.csproj -c Debug
```

Hardware tests are opt-in: set `BATTERIO_HARDWARE_TESTS=1` with the devices connected.

## Publish

Both scripts produce a self-contained `win-x64` build; no .NET or Windows App Runtime install is needed on the target machine.

**Folder build**: outputs the `publish` folder. Copy the whole folder and run `Batterio.App.exe` from it.

```powershell
.\eng\Publish-Batterio.ps1
& .\publish\Batterio.App.exe
```

**Single-file build**: outputs a single `publish-self-contained\Batterio.exe`. On first start it unpacks itself to `%LocalAppData%\Batterio\Runtime`.

```powershell
.\eng\Publish-Batterio-self-contained.ps1
& .\publish-self-contained\Batterio.exe
```

## Updating

New versions are published as a single `Batterio.exe` on the GitHub releases page. The installed version is shown at the bottom of the Settings page.

Batterio checks for a newer release shortly after it starts and shows a notification when one is available; clicking it opens Settings. The **Updates** section of Settings can also check on demand:

1. **Check for updates** asks GitHub for the latest release. If there is none newer, it shows **✓ Batterio is up to date**.
2. **Download** fetches the new `Batterio.exe` next to the current one (as `Batterio.exe.download`) with a progress bar, and verifies it against the release's SHA-256 checksum.
3. **Update now** replaces `Batterio.exe` in its folder and restarts Batterio into the new version. The previous file is kept as `Batterio.exe.old` until the new version has started, and is restored if the new one cannot be launched.

The folder that holds `Batterio.exe` must be writable by you; otherwise Settings explains why the update failed and you can update by hand: close Batterio (right-click the tray icon and choose **Close**), replace `Batterio.exe` with the one from the releases page, and run it. The folder build cannot update itself and only links to the releases page.

Settings and device selections are kept, since they live in `%LocalAppData%\Batterio`, not next to the exe. If **Start automatically when Windows starts** was on, it is pointed at the new exe on its first start, even if it is in a different folder or has a different name. The unpacked copy of the previous version in `%LocalAppData%\Batterio\Runtime` is removed automatically.

For the folder build, close Batterio and replace the whole folder with the new one; do not mix files from different versions.

To release a new version, bump `<Version>` in `Directory.Build.props`.
There is GitHub Actions pipeline that checks if version in `Directory.Build.props` is newer than the latest release and automatically publishes new release.

For manual release, run the single-file publish script, and attach the resulting `Batterio.exe` to a GitHub release whose tag is the version (for example `1.2.0`). Running copies only see published releases; drafts and prereleases are ignored.

## Data and diagnostics

- Settings: `%LocalAppData%\Batterio\settings.json`
- Battery analytics history (only while analytics is on): `%LocalAppData%\Batterio\analytics.db`
- Logs: `%LocalAppData%\Batterio\Logs\` (`batterio.log`, `startup.log`)
- Set `BATTERIO_TRACE_HID=1` to log raw HID packets.
- To fully remove the app, also delete `%AppData%\Microsoft\Windows\Start Menu\Programs\Batterio.lnk` and `HKCU\Software\Classes\CLSID\{B68D18D7-6B67-4C24-993C-B597D789E895}`.
