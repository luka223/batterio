using Batterio.Core;
using Batterio.Core.Abstractions;
using Batterio.Core.Analytics;
using Batterio.Core.Notifications;
using Batterio.Core.Updates;
using Batterio.App.Windows;
using Microsoft.Extensions.Logging;

namespace Batterio.App;

public sealed class BatteryApplication : IAsyncDisposable
{
    private readonly PollingCoordinator _polling;
    private readonly ITrayService _tray;
    private readonly ITaskbarStripService _strip;
    private readonly ICapsLockOverlayService _capsLockOverlay;
    private readonly WindowCoordinator _windows;
    private readonly DeviceSelectionCoordinator _selection;
    private readonly BatteryNotificationCoordinator _batteryNotifications;
    private readonly AnalyticsCoordinator _analytics;
    private readonly IStartupRegistrationService _startupRegistration;
    private readonly IBatterioLog _log;
    private readonly ILogger<BatteryApplication> _logger;
    private readonly RuntimeStartupSequence _startup;
    private readonly UpdateCoordinator _updates;
    private readonly WindowsUpdateNotifier _updateNotifier;
    private readonly IDeviceChangeNotifier _deviceChanges;
    private readonly IBluetoothConnectionMonitor _bluetooth;
    private readonly LogiBoltReceiverManager _boltReceivers;
    private IProcessTerminator _processTerminator = new EnvironmentProcessTerminator();
    private BoundedCleanupProcessExit _boundedExit;
    private bool _isExiting;

    public const int StartupFailureExitCode = 1;
    private static readonly TimeSpan StartupFailureCleanupTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StartupUpdateCheckDelay = TimeSpan.FromSeconds(10);

    public BatteryApplication(
        PollingCoordinator polling,
        DeviceSelectionCoordinator selection,
        BatteryNotificationCoordinator batteryNotifications,
        AnalyticsCoordinator analytics,
        ITrayService tray,
        ITaskbarStripService strip,
        ICapsLockOverlayService capsLockOverlay,
        WindowCoordinator windows,
        IStartupRegistrationService startupRegistration,
        UpdateCoordinator updates,
        WindowsUpdateNotifier updateNotifier,
        IDeviceChangeNotifier deviceChanges,
        IBluetoothConnectionMonitor bluetooth,
        LogiBoltReceiverManager boltReceivers,
        IBatterioLog log,
        ILogger<BatteryApplication> logger)
    {
        _deviceChanges = deviceChanges;
        _bluetooth = bluetooth;
        _boltReceivers = boltReceivers;
        _polling = polling;
        _selection = selection;
        _batteryNotifications = batteryNotifications;
        _analytics = analytics;
        _tray = tray;
        _strip = strip;
        _capsLockOverlay = capsLockOverlay;
        _windows = windows;
        _startupRegistration = startupRegistration;
        _updates = updates;
        _updateNotifier = updateNotifier;
        _log = log;
        _logger = logger;
        _boundedExit = new BoundedCleanupProcessExit(_processTerminator);
        ViewModel = new BatteryViewModel(_polling, _analytics);
        _windows.SetViewModel(ViewModel);
        _tray.ActionRaised += OnTrayAction;
        _tray.SystemResumed += OnSystemResumed;
        // The taskbar strip behaves exactly like a click on the tray icon.
        _strip.ActionRaised += OnTrayAction;
        _polling.SnapshotChanged += OnPollingSnapshotChanged;
        _selection.SnapshotChanged += OnSelectionSnapshotChanged;
        _windows.MenuActionRequested += OnMenuAction;
        _startup = new RuntimeStartupSequence(
            _windows.HidePopup,
            StartTrayAndTaskbarStripAsync,
            () => _batteryNotifications.StartAsync(),
            StartSelectionAndPollingAsync,
            exception => _log.Log(BatterioLogLevel.Critical, "Batterio failed to start.", exception));
    }

    public BatteryViewModel ViewModel { get; }

    public bool IsExiting => _isExiting;

    public async Task StartAsync()
    {
        RefreshStartupRegistration();
        await _startup.StartAsync().ConfigureAwait(false);
        _ = CheckForUpdatesAfterStartupAsync();
    }

    private async Task CheckForUpdatesAfterStartupAsync()
    {
        try
        {
            // Let devices and the tray settle first; the check is not urgent.
            await Task.Delay(StartupUpdateCheckDelay).ConfigureAwait(false);
            if (_isExiting)
            {
                return;
            }

            var snapshot = await _updates.CheckAsync().ConfigureAwait(false);
            if (!_isExiting && snapshot.Status == UpdateStatus.Available && snapshot.Release is { } release)
            {
                _updateNotifier.ShowUpdateAvailable(release.Version);
            }
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Warning, "The startup update check failed.", exception);
        }
    }

    private void RefreshStartupRegistration()
    {
#if !DEBUG
        // Debug runs from the build output must not take over the startup entry of an installed copy.
        try
        {
            if (_startupRegistration.RefreshRegistrationAsync().GetAwaiter().GetResult())
            {
                _log.Log(BatterioLogLevel.Information, "Startup registration was updated to the current executable.");
            }
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Warning, "Startup registration could not be refreshed.", exception);
        }
#endif
    }

    internal void ConfigureProcessTerminator(IProcessTerminator processTerminator)
    {
        _processTerminator = processTerminator ?? throw new ArgumentNullException(nameof(processTerminator));
        _boundedExit = new BoundedCleanupProcessExit(_processTerminator);
    }

    private async Task StartTrayAndTaskbarStripAsync()
    {
        await _tray.StartAsync().ConfigureAwait(false);

        // The strip is optional: if it cannot start, the tray icon and popup keep working.
        try
        {
            await _strip.StartAsync().ConfigureAwait(false);
            UpdateTaskbarStrip();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "The taskbar strip could not be started.", exception);
        }

        // The Caps Lock overlay is optional: if it cannot start, the rest of Batterio keeps working.
        try
        {
            await _capsLockOverlay.StartAsync().ConfigureAwait(false);
            UpdateCapsLockOverlay();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "The Caps Lock overlay could not be started.", exception);
        }
    }

    private void OnPollingSnapshotChanged(object? sender, PollingSnapshotChangedEventArgs e) => UpdateTaskbarStrip();

    private void OnSelectionSnapshotChanged(object? sender, DeviceSelectionSnapshotChangedEventArgs e)
    {
        UpdateTaskbarStrip();
        UpdateCapsLockOverlay();
    }

    private void UpdateCapsLockOverlay()
    {
        try
        {
            var snapshot = _selection.CurrentSnapshot;
            _capsLockOverlay.UpdateSettings(snapshot.CapsLockOverlayEnabled, snapshot.CapsLockOverlayCorner);
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Warning, "Could not update the Caps Lock overlay.", exception);
        }
    }

    private void UpdateTaskbarStrip()
    {
        try
        {
            _strip.Update(TaskbarStripModel.Build(_selection.CurrentSnapshot, _polling.CurrentSnapshot));
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Warning, "Could not update the taskbar strip.", exception);
        }
    }

    private async Task StartSelectionAndPollingAsync()
    {
        // Analytics is optional and off unless the user opted in. It starts before the selection so the first
        // reads are captured, and nothing it does may stop Batterio from starting.
        try
        {
            _analytics.Start();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "Battery analytics could not be started.", exception);
        }

        await _selection.StartAsync().ConfigureAwait(false);
        try
        {
            await _analytics.OnSettingsLoadedAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "Battery analytics could not check its stored history.", exception);
        }

        _logger.LogInformation("Batterio started with receiver discovery enabled.");
    }

    public async Task ExitAsync(int exitCode = 0)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        WindowsToastActivation.Current.Stop();
        _log.Log(BatterioLogLevel.Information, "Exit requested.");
        await _boundedExit.RunAsync(
            CleanupAsync,
            exitCode == StartupFailureExitCode ? StartupFailureCleanupTimeout : TimeSpan.FromSeconds(5),
            exitCode,
            exception => _log.Log(BatterioLogLevel.Warning,
                "Application cleanup exceeded its bounded shutdown time.", exception),
            exception => _log.Log(BatterioLogLevel.Error,
                "Shutdown cleanup encountered an error.", exception)).ConfigureAwait(false);
    }

    private async Task CleanupAsync()
    {
        await _selection.StopAsync().ConfigureAwait(false);
        // Event sources go first: nothing should trigger a scan or a read while polling is winding down.
        _deviceChanges.Dispose();
        _bluetooth.Dispose();
        await _batteryNotifications.StopAsync().ConfigureAwait(false);
        await _polling.StopAsync(TimeSpan.FromMilliseconds(750)).ConfigureAwait(false);
        // Every stored sample is already committed, so running out of the exit budget here loses nothing important.
        try
        {
            await _analytics.StopAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "Battery analytics did not stop cleanly.", exception);
        }

        // The receivers are used by the polling workers, so they are released once those have stopped.
        await _boltReceivers.DisposeAsync().ConfigureAwait(false);
        await _capsLockOverlay.StopAsync().ConfigureAwait(false);
        await _strip.StopAsync().ConfigureAwait(false);
        await _tray.StopAsync().ConfigureAwait(false);
        await _windows.CloseAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        WindowsToastActivation.Current.Stop();
        _tray.ActionRaised -= OnTrayAction;
        _tray.SystemResumed -= OnSystemResumed;
        _strip.ActionRaised -= OnTrayAction;
        _polling.SnapshotChanged -= OnPollingSnapshotChanged;
        _selection.SnapshotChanged -= OnSelectionSnapshotChanged;
        _windows.MenuActionRequested -= OnMenuAction;
        await _batteryNotifications.DisposeAsync().ConfigureAwait(false);
        await _analytics.StopAsync().ConfigureAwait(false);
        await _selection.DisposeAsync().ConfigureAwait(false);
        await _polling.DisposeAsync().ConfigureAwait(false);
        _deviceChanges.Dispose();
        _bluetooth.Dispose();
        await _boltReceivers.DisposeAsync().ConfigureAwait(false);
        await _capsLockOverlay.DisposeAsync().ConfigureAwait(false);
        await _strip.DisposeAsync().ConfigureAwait(false);
        await _tray.DisposeAsync().ConfigureAwait(false);
    }

    private void OnTrayAction(object? sender, TrayAction action)
    {
        _ = MainThread.InvokeOnMainThreadAsync(async () =>
        {
            switch (action)
            {
                case TrayAction.TogglePopup:
                    _windows.TogglePopup();
                    break;
                case TrayAction.ShowPopup:
                    _windows.ShowPopup();
                    break;
                case TrayAction.ShowMenu:
                    _windows.ShowTrayMenu();
                    break;
            }

            await Task.CompletedTask;
        });
    }

    private void OnMenuAction(object? sender, TrayMenuAction action)
    {
        _ = action switch
        {
            TrayMenuAction.ShowPopup => MainThread.InvokeOnMainThreadAsync(() => _windows.ShowPopup()),
            TrayMenuAction.ShowSettings => _windows.ShowSettingsAsync(),
            TrayMenuAction.RefreshAll => _polling.RefreshAllAsync(),
            TrayMenuAction.Exit => ExitAsync(),
            _ => Task.CompletedTask
        };
    }

    private void OnSystemResumed(object? sender, EventArgs e)
    {
        _ = RefreshAfterResumeAsync();
    }

    private async Task RefreshAfterResumeAsync()
    {
        try
        {
            await _selection.RefreshDiscoveryAsync().ConfigureAwait(false);
            await _polling.RefreshAllAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "Resume refresh failed.", exception);
        }
    }
}



