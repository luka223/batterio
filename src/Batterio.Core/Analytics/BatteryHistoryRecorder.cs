using System.Threading.Channels;
using Batterio.Core.Abstractions;

namespace Batterio.Core.Analytics;

public sealed class SampleStoredEventArgs(string deviceId) : EventArgs
{
    public string DeviceId { get; } = deviceId;
}

/// <summary>
/// Turns successful battery readings into stored <see cref="BatterySample"/>s while analytics is enabled.
/// </summary>
/// <remarks>
/// <para>
/// It listens to <see cref="PollingCoordinator.StateChanged"/>, which fires after every read. That per-read signal proves a
/// device was online on a day even when its level did not move, which the chart needs to tell "0% used" from "no data".
/// The handler runs on polling threads, so it only filters and queues; one consumer writes to the store.
/// </para>
/// <para>
/// A reading is stored when the device has no earlier sample, its level or charging flag changed, or
/// <see cref="HeartbeatInterval"/> has passed since the last stored sample. Duplicate events and unchanged readings therefore
/// cost no rows, and every change is stored at the time it happened. Offline readings, readings with an error or without a
/// percentage, and the reserve battery are never stored.
/// </para>
/// </remarks>
public sealed class BatteryHistoryRecorder : IAsyncDisposable
{
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan Retention = TimeSpan.FromDays(365);

    private readonly PollingCoordinator _polling;
    private readonly IBatteryHistoryStore _store;
    private readonly TimeProvider _time;
    private readonly IBatterioLog _log;
    private readonly object _gate = new();
    private readonly Channel<QueueItem> _queue = Channel.CreateUnbounded<QueueItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    // Owned by the consumer loop.
    private readonly Dictionary<string, BatterySample> _lastStored = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seeded = new(StringComparer.OrdinalIgnoreCase);
    private DateOnly? _lastPruneDay;
    private bool _writeFailing;
    private Task? _consumer;
    private Task? _stopTask;
    private bool _enabled;
    private bool _accepting;

    public BatteryHistoryRecorder(
        PollingCoordinator polling,
        IBatteryHistoryStore store,
        TimeProvider? timeProvider = null,
        IBatterioLog? log = null)
    {
        _polling = polling ?? throw new ArgumentNullException(nameof(polling));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = timeProvider ?? TimeProvider.System;
        _log = log ?? new NullBatterioLog();
    }

    /// <summary>Raised on the consumer thread after a sample was stored.</summary>
    public event EventHandler<SampleStoredEventArgs>? SampleStored;

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_stopTask is not null || _consumer is not null)
            {
                return;
            }

            _consumer = Task.Run(ConsumeAsync);
            _accepting = true;
            _polling.StateChanged += OnStateChanged;
        }
    }

    /// <summary>
    /// Turns recording on or off. While off, readings are dropped. Turning it off also forgets what was last stored, so a later
    /// start begins from the database again.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_enabled == enabled)
            {
                return;
            }

            _enabled = enabled;
            if (!enabled && _accepting)
            {
                // Queued behind the readings accepted so far, so the consumer forgets after writing them.
                _queue.Writer.TryWrite(QueueItem.ForReset());
            }
        }
    }

    /// <summary>Completes when everything queued before this call has been written.</summary>
    public Task DrainAsync()
    {
        TaskCompletionSource barrier;
        lock (_gate)
        {
            if (!_accepting)
            {
                return Task.CompletedTask;
            }

            barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_queue.Writer.TryWrite(QueueItem.ForBarrier(barrier)))
            {
                return Task.CompletedTask;
            }
        }

        return barrier.Task;
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopTask is not null)
            {
                return _stopTask;
            }

            _accepting = false;
            _polling.StateChanged -= OnStateChanged;
            _queue.Writer.TryComplete();
            return _stopTask = _consumer ?? Task.CompletedTask;
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void OnStateChanged(object? sender, DeviceBatteryStateChangedEventArgs args)
    {
        var state = args.State;
        var reading = state.Reading;
        if (state.Error is not null ||
            !state.Configuration.Enabled ||
            reading.ChargeState == BatteryChargeState.Offline ||
            reading.Percentage is not int percentage)
        {
            return;
        }

        var sample = new BatterySample(
            state.Configuration.Id,
            _time.GetUtcNow(),
            percentage,
            reading.ChargeState == BatteryChargeState.Charging);
        lock (_gate)
        {
            if (_enabled && _accepting)
            {
                _queue.Writer.TryWrite(QueueItem.ForSample(sample));
            }
        }
    }

    private async Task ConsumeAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (item.Barrier is not null)
                {
                    item.Barrier.TrySetResult();
                }
                else if (item.Sample is null)
                {
                    _lastStored.Clear();
                    _seeded.Clear();
                }
                else
                {
                    await HandleAsync(item.Sample).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                // Nothing here may end the loop: analytics must never affect the rest of the app.
                _log.Log(BatterioLogLevel.Warning, "Recording a battery sample failed unexpectedly.", exception);
            }
        }
    }

    private async Task HandleAsync(BatterySample sample)
    {
        var id = sample.DeviceId;
        if (!_lastStored.TryGetValue(id, out var previous) && _seeded.Add(id))
        {
            try
            {
                previous = await _store.GetLatestAsync(id).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogWriteFailure(exception);
            }

            if (previous is not null)
            {
                _lastStored[id] = previous;
            }
        }

        if (!IsDue(previous, sample))
        {
            return;
        }

        await PruneOncePerDayAsync(sample.RecordedAt).ConfigureAwait(false);
        try
        {
            await _store.AppendAsync(sample).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Not remembered, so the next reading is tried again.
            LogWriteFailure(exception);
            return;
        }

        _writeFailing = false;
        _lastStored[id] = sample;
        try
        {
            SampleStored?.Invoke(this, new SampleStoredEventArgs(id));
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Error, "A battery sample listener failed.", exception);
        }
    }

    private static bool IsDue(BatterySample? previous, BatterySample sample)
    {
        if (previous is null ||
            previous.Percentage != sample.Percentage ||
            previous.IsCharging != sample.IsCharging)
        {
            return true;
        }

        // A negative gap means the clock went back; store rather than wait for it to catch up.
        var elapsed = sample.RecordedAt - previous.RecordedAt;
        return elapsed >= HeartbeatInterval || elapsed < TimeSpan.Zero;
    }

    private async Task PruneOncePerDayAsync(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, _time.LocalTimeZone).DateTime);
        if (_lastPruneDay == today)
        {
            return;
        }

        _lastPruneDay = today;
        try
        {
            await _store.PruneAsync(now - Retention).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Log(BatterioLogLevel.Warning, "Removing old analytics history failed.", exception);
        }
    }

    private void LogWriteFailure(Exception exception)
    {
        if (_writeFailing)
        {
            return;
        }

        _writeFailing = true;
        _log.Log(BatterioLogLevel.Warning, "Storing battery analytics failed; it is retried with the next reading.", exception);
    }

    private sealed record QueueItem(BatterySample? Sample, TaskCompletionSource? Barrier)
    {
        public static QueueItem ForSample(BatterySample sample) => new(sample, null);

        public static QueueItem ForBarrier(TaskCompletionSource barrier) => new(null, barrier);

        public static QueueItem ForReset() => new(null, null);
    }
}
