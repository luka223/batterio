# Batterio Agent Instructions

Batterio is a Windows 11 x64 system tray application (.NET 10, .NET MAUI / WinUI 3, NativeAOT launcher) that monitors battery levels of wireless peripherals via raw HID / HID++ / vendor protocols.

## Project Structure

Solution file: `Batterio.sln`  
Shared MSBuild configuration:
- `Directory.Build.props` — shared `<Version>`, `TreatWarningsAsErrors=true`, `LangVersion=preview`, `Nullable=enable`, `ImplicitUsings=enable`.
- `Directory.Build.targets` — enforces Windows-only target (`net10.0-windows10.0.19041.0`) for `Batterio.App`.
- `global.json` — pins the .NET 10 SDK version.
- `NuGet.Config` — NuGet package source configuration.

### Projects (`src/`)

- **`src/Batterio.Core`** (`net10.0`) — Platform-independent core library:
  - `Abstractions/` — core interfaces (`IBatteryAdapter`, `IBatteryAdapterFactory`, `IHidCollectionProvider`, `IUserSettingsStore`, `ITrayService`, etc.).
  - `Adapters/` — built-in device catalog (`BuiltInDevices.cs`, `BuiltInDeviceDefinition.cs`, `AdapterRegistry.cs`) and vendor-specific protocol/device implementations (`Keychron/`, `Logitech/`, `SteelSeries/`).
  - `Routing/` — transport routing framework (`RoutedDeviceProfile`, `RoutedAdapterFactory`, `RoutedBatteryAdapter`, `DeviceRouteDescriptor`, `DeviceRouteTable`, `IBatteryRoute`, `IUsbRouteStateSource`).
  - `Discovery/` — device and transport discovery (`DeviceDiscoveryService`).
  - `Polling/` — background polling and refresh coalescing (`PollingCoordinator`, `RefreshCoalescer`).
  - `Analytics/` — opt-in SQLite battery history recording and analytics calculations.
  - `Notifications/` — low-battery and full-charge notification logic (`BatteryNotificationCoordinator`).
  - `Settings/` — user settings persistence (`JsonUserSettingsStore`, `DeviceSelectionCoordinator`).
  - `Updates/` — GitHub release checking, downloading, SHA-256 verification, and update coordination.
  - `Taskbar/`, `Interaction/`, `State/`, `Startup/`, `Configuration/`, `Diagnostics/` — taskbar strip model, tray click handling, state models, single-instance coordination, and logging.
- **`src/Batterio.App`** (`net10.0-windows10.0.19041.0`, output `Batterio.Runtime.exe`) — .NET MAUI / WinUI 3 tray app, popup, settings, and analytics UI:
  - Root XAML/ViewModels (`PopupPage`, `SettingsPage`, `AnalyticsPage`, `MauiProgram.cs`, `BatteryImageHelper.cs`).
  - `Windows/` — Win32/WinRT platform implementations (tray icon, taskbar strip renderer, HID collection provider, Bluetooth monitor, device change notifier, toast notifications, auto-update restarter).
  - `Resources/Images/` — built-in device images (auto-included as `MauiImage`).
- **`src/Batterio.Startup`** (`net10.0-windows10.0.19041.0`, `PublishAot=true`, output `Batterio.App.exe` / `Batterio.exe`) — NativeAOT launcher that unpacks (in single-file mode), starts, and supervises `Batterio.Runtime.exe`, and handles self-update exe swaps.

### Tests & Scripts (`tests/`, `eng/`, `.github/`)

- **`tests/Batterio.Core.Tests`** — unit tests for adapters, routing, discovery, polling, analytics, notifications, settings, and updates.
- **`tests/Batterio.Startup.Tests`** — unit tests for the NativeAOT launcher, single-instance coordination, and update handoff.
- **`tests/Batterio.Windows.Tests`** — Windows-specific tests for tray, toasts, taskbar renderer, and runtime startup.
- **`tests/Batterio.NotificationProbe`** & **`tests/Batterio.StartupProbe`** — manual diagnostic probes (not automated test projects).
- **`eng/`** — PowerShell scripts for testing (`Test-Batterio.ps1`), publishing (`Publish-Batterio.ps1`, `Publish-Batterio-self-contained.ps1`), and release notes (`Write-ReleaseNotes.ps1`).
- **`.github/workflows/`** — `tests.yml` (runs `eng/Test-Batterio.ps1` on PRs to `main`) and `release.yml` (auto-releases on version bump in `main`).

## Adding Support for a New Device

Batterio uses a unified routed-adapter architecture (`RoutedDeviceProfile` + `RoutedAdapterFactory`). Follow these steps to add a new built-in device:

1. **Implement the transport route(s)** under `src/Batterio.Core/Adapters/<Vendor>/`:
   - Implement `IBatteryRoute` (`ReadAsync(ResolvedRoute, CancellationToken)`) for the device's protocol, or reuse an existing route implementation (for example, `LogitechHidppRoutes.Create(...)` for standard Logitech HID++ Bluetooth/Bolt devices).
   - Throw `BatteryAdapterException` with `BatteryAdapterErrorKind.DeviceOffline` when the device does not answer.
2. **Define the device class and profile** (e.g., `src/Batterio.Core/Adapters/<Vendor>/<DeviceName>.cs`):
   - Define a stable kebab-case `AdapterId` (also used as the catalog device `Id`).
   - Declare `Routes` as an `IReadOnlyList<DeviceRouteDescriptor>` ordered by preference using:
     - `UsbHidRouteDescriptor(DeviceRouteKind.UsbReceiver | DeviceRouteKind.UsbCable, HidCollectionQuery)`
     - `HidppBluetoothRouteDescriptor(ushort productId)`
     - `LogiBoltRouteDescriptor(ushort wirelessProductId, IReadOnlySet<string>? names)`
   - Expose a `RoutedDeviceProfile Profile` that wires `AdapterId`, display name, missing-device message, `Routes`, and the `CreateRoutes(RouteContext)` factory delegate.
3. **Register the device in `BuiltInDevices`** (`src/Batterio.Core/Adapters/BuiltInDevices.cs`):
   - Add a `BuiltInDeviceDefinition` entry to `BuiltInDevices.Catalog` with `Id`, `Name`, `AdapterId`, `Kind` (`DeviceKind`), `Routes`, and optional flags:
     - `HasReserveBattery = true` if the device reports a secondary/reserve battery.
     - `ShowsOfflineOnLinkLoss = false` if the device's disconnect/link-loss signal is **not** hardware-verified (defaults to `true`).
   - Add `<DeviceName>.Profile` to `BuiltInDevices.Profiles`.
   - `MauiProgram.CreateMauiApp()` automatically registers a `RoutedAdapterFactory` for every entry in `BuiltInDevices.Profiles`—no separate factory registration is needed unless you introduce a new `IUsbRouteStateSource`.
4. **Optional: Passive wake / link-loss monitoring (`IUsbRouteStateSource`)**:
   - If the device's USB receiver or hub passively announces wake/sleep/disconnect events (without polling), implement `IUsbRouteStateSource` (or extend an existing vendor monitor such as `KeychronLinkMonitor`, `LightspeedReceiverMonitor`, or `SteelSeriesHubMonitor`).
   - Register the monitor as a singleton in `src/Batterio.App/MauiProgram.cs` and include it in `DeviceDiscoveryService`'s `usbSources` array (and pass it through `RouteContext` if the route reads cached state from it).
5. **Add the device image & fallback mapping**:
   - Place the device image in `src/Batterio.App/Resources/Images/` (automatically included by `<MauiImage Include="Resources\Images\*" />` in `Batterio.App.csproj`).
   - Add the `AdapterId => "<filename>"` mapping in `BatteryImageHelper.GetFallbackImageSource` (`src/Batterio.App/BatteryImageHelper.cs`).
   - If the device requires a new `DeviceKind`, add it to `src/Batterio.Core/DeviceKind.cs` and update the taskbar strip glyph rendering accordingly.
6. **Add tests**:
   - Add protocol decoding and route/adapter unit tests in `tests/Batterio.Core.Tests/` (use `RouteHarness` and fake HID/HID++ transports for offline/hardware-free testing).
   - Update `tests/Batterio.Core.Tests/BuiltInDeviceTests.cs` (catalog count, adapter IDs, `DeviceKind` mapping, route descriptors, and cancellation tests).
7. **Update documentation**:
   - Document the new device (and any firmware/receiver caveats) in `README.md`.

## Versioning & Releases

- **Single source of truth**: `<Version>` in `Directory.Build.props` (e.g., `1.3.3`, semantic version `Major.Minor.Patch` with **no** `v` prefix).
- `Batterio.App.csproj` derives `<ApplicationDisplayVersion>` from `$(Version)`, and the in-app auto-updater compares `AppUpdateEnvironment.CurrentVersion` against published GitHub release tags.
- **Automated release pipeline** (`.github/workflows/release.yml`):
  - Triggers on every push to `main`.
  - Compares `<Version>` in `Directory.Build.props` to the latest published GitHub release tag.
  - When `<Version>` is strictly greater than the latest release (and no release with that tag exists), the workflow:
    1. Builds the single-file executable via `./eng/Publish-Batterio-self-contained.ps1` (`publish-self-contained/Batterio.exe`).
    2. Runs `./eng/Test-Batterio.ps1` (any failure aborts the release).
    3. Generates release notes from first-parent git history since the previous tag via `./eng/Write-ReleaseNotes.ps1`.
    4. Creates a GitHub release tagged `<Version>` (without a `v` prefix) with the asset named exactly `Batterio.exe` (required by `GitHubUpdateReleaseSource`).
- **Rule for version bumps**: Do **not** bump `<Version>` in `Directory.Build.props` unless the user explicitly asks to prepare a release, because merging a version bump to `main` automatically publishes a new GitHub release.

## Mandatory Rule: Run Tests After Development

**After any new development or code change, you MUST run the automated test suite and verify that all tests pass before considering the work done.**

Run the same script used by CI:

```powershell
.\eng\Test-Batterio.ps1
```

Notes:
- `eng/Test-Batterio.ps1` builds and runs `Batterio.Core.Tests`, `Batterio.Startup.Tests`, and `Batterio.Windows.Tests` (defaulting to `-Configuration Release`; `-Configuration Debug` is also supported).
- `TreatWarningsAsErrors` is enabled globally in `Directory.Build.props`—fix all compiler warnings as well as test failures.
- Keep `BATTERIO_HARDWARE_TESTS` and `BATTERIO_ANALYTICS_SEED` unset during standard test runs (`Test-Batterio.ps1` enforces this so opt-in hardware/seed tests stay skipped).
- If you modify `Batterio.App` or `Batterio.Startup` directly, also verify that the solution builds cleanly (`dotnet build Batterio.sln -c Release`).
