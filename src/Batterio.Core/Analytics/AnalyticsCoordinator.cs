using Batterio.Core.Abstractions;

namespace Batterio.Core.Analytics;

public enum AnalyticsClearResult
{
    /// <summary>Analytics is off and the recorded history is gone.</summary>
    Cleared,

    /// <summary>Analytics is off, but a file could not be removed; the next start removes it.</summary>
    DeletionDeferred
}

/// <summary>
/// Owns the lifecycle of the opt-in battery analytics: the setting, the recorder and the stored history.
/// </summary>
/// <remarks>
/// The setting lives in <see cref="DeviceSelectionCoordinator"/>, the only writer of <c>settings.json</c>. Turning analytics
/// off stops and drains the recorder first, saves "off" second and deletes the files last. A crash half way therefore leaves
/// "off plus a leftover file", which <see cref="OnSettingsLoadedAsync"/> removes at the next start; the app never ends up
/// "on but empty". The same sweep removes a database orphaned by a downgrade followed by an upgrade.
/// </remarks>
public sealed class AnalyticsCoordinator
{
    private readonly DeviceSelectionCoordinator _selection;
    private readonly BatteryHistoryRecorder _recorder;
    private readonly IBatteryHistoryStore _store;
    private readonly TimeProvider _time;
    private readonly IBatterioLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateGate = new();
    private bool _clearing;
    private bool _published;
    private bool _started;
    private bool _stopped;

    public AnalyticsCoordinator(
        DeviceSelectionCoordinator selection,
        BatteryHistoryRecorder recorder,
        IBatteryHistoryStore store,
        TimeProvider? timeProvider = null,
        IBatterioLog? log = null)
    {
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = timeProvider ?? TimeProvider.System;
        _log = log ?? new NullBatterioLog();
    }

    /// <summary>True while analytics is on and not being cleared. Rows are clickable only then.</summary>
    public bool IsEnabled
    {
        get
        {
            lock (_stateGate)
            {
                return _selection.CurrentSnapshot.AnalyticsEnabled && !_clearing;
            }
        }
    }

    /// <summary>True while a recorded history exists on disk.</summary>
    public bool HasStoredHistory => _store.HasStoredData;

    /// <summary>Raised when <see cref="IsEnabled"/> changed, on whichever thread caused it.</summary>
    public event EventHandler? EnabledChanged;

    /// <summary>Raised after a sample of a device was stored.</summary>
    public event EventHandler<SampleStoredEventArgs>? SampleStored;

    public void Start()
    {
        lock (_stateGate)
        {
            if (_started || _stopped)
            {
                return;
            }

            _started = true;
        }

        _selection.SnapshotChanged += OnSelectionChanged;
        _recorder.SampleStored += OnSampleStored;
        _recorder.Start();
        Reconcile();
    }

    /// <summary>
    /// Called once the settings are loaded. When analytics is off, any history left on disk is removed: a crash while turning it
    /// off, or a downgrade followed by an upgrade, can leave a file behind, and off means no analytics data on disk.
    /// </summary>
    public async Task OnSettingsLoadedAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = _selection.CurrentSnapshot;
            if (snapshot.AnalyticsEnabled)
            {
                return;
            }

            if (snapshot.SettingsLoadError is not null)
            {
                // "Off" is only the default here: the settings could not be read, so the user may well have analytics on. The history
                // is kept, and the user can delete it from Settings.
                _log.Log(BatterioLogLevel.Warning,
                    "The settings could not be loaded; the analytics history on disk was left in place.");
                return;
            }

            try
            {
                await _store.DeleteAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                _log.Log(BatterioLogLevel.Warning, "Leftover analytics files could not be removed.", exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Turns analytics on. Recording starts with the next reading; nothing is deleted, so no confirmation is needed.</summary>
    public async Task EnableAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _selection.SetAnalyticsEnabledAsync(true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Turns analytics off and deletes everything recorded. When saving the setting fails the exception is rethrown, analytics
    /// stays on and nothing is deleted.
    /// </summary>
    public async Task<AnalyticsClearResult> DisableAndClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SetClearing(true);
            try
            {
                await _recorder.DrainAsync().ConfigureAwait(false);
                await _selection.SetAnalyticsEnabledAsync(false, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                SetClearing(false);
                throw;
            }

            try
            {
                await _store.DeleteAllAsync(CancellationToken.None).ConfigureAwait(false);
                return AnalyticsClearResult.Cleared;
            }
            catch (IOException exception)
            {
                _log.Log(BatterioLogLevel.Warning,
                    "The analytics history could not be fully deleted; it is removed the next time Batterio starts.", exception);
                return AnalyticsClearResult.DeletionDeferred;
            }
            finally
            {
                SetClearing(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Deletes the stored history while analytics is off, without changing the setting. Used when the settings could not be loaded and
    /// the history was therefore kept. Throws <see cref="IOException"/> when a file cannot be removed.
    /// </summary>
    public async Task DeleteHistoryAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsEnabled)
            {
                throw new InvalidOperationException("Turn analytics off before deleting its history.");
            }

            await _recorder.DrainAsync().ConfigureAwait(false);
            await _store.DeleteAllAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The analytics of one device, calculated off the calling thread. Empty while analytics is off or unreadable.</summary>
    public async Task<BatteryAnalyticsReport> GetReportAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        var now = _time.GetUtcNow();
        var zone = _time.LocalTimeZone;
        if (!IsEnabled)
        {
            return BatteryAnalyticsReport.Empty(now, zone);
        }

        try
        {
            var samples = await _store.GetSamplesAsync(deviceId, now - BatteryHistoryRecorder.Retention, cancellationToken)
                .ConfigureAwait(false);
            return await Task.Run(() => BatteryAnalyticsCalculator.Calculate(samples, now, zone), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, $"Analytics for device '{deviceId}' could not be read.", exception);
            return BatteryAnalyticsReport.Empty(now, zone);
        }
    }

    /// <summary>Stops recording and releases the database. Every stored sample is already committed, so nothing depends on this finishing.</summary>
    public async Task StopAsync()
    {
        lock (_stateGate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
        }

        _selection.SnapshotChanged -= OnSelectionChanged;
        _recorder.SampleStored -= OnSampleStored;
        await _recorder.StopAsync().ConfigureAwait(false);
        await _store.DisposeAsync().ConfigureAwait(false);
    }

    private void SetClearing(bool clearing)
    {
        lock (_stateGate)
        {
            _clearing = clearing;
        }

        Reconcile();
    }

    private void OnSelectionChanged(object? sender, DeviceSelectionSnapshotChangedEventArgs args) => Reconcile();

    private void OnSampleStored(object? sender, SampleStoredEventArgs args)
    {
        try
        {
            SampleStored?.Invoke(this, args);
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Error, "An analytics listener failed.", exception);
        }
    }

    /// <summary>Brings the recorder in line with <see cref="IsEnabled"/> and announces a change.</summary>
    private void Reconcile()
    {
        bool enabled;
        lock (_stateGate)
        {
            enabled = _selection.CurrentSnapshot.AnalyticsEnabled && !_clearing;
            if (enabled == _published)
            {
                return;
            }

            _published = enabled;
            _recorder.SetEnabled(enabled);
        }

        try
        {
            EnabledChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Error, "An analytics listener failed.", exception);
        }
    }
}
