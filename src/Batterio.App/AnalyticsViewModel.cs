using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Batterio.Core;
using Batterio.Core.Analytics;

namespace Batterio.App;

/// <summary>One row of the "battery level per day" chart: the range from the first to the last reading of a day.</summary>
public sealed class AnalyticsDayViewModel(
    string dayLabel,
    string rangeText,
    bool hasData,
    double emptyWidth,
    double lostWidth,
    double chargeWidth,
    bool wasCharged,
    string description)
{
    public string DayLabel { get; } = dayLabel;

    /// <summary>For example "100% – 95%", or "–" when nothing was recorded that day.</summary>
    public string RangeText { get; } = rangeText;

    public bool HasData { get; } = hasData;

    /// <summary>The part of the track that was already empty when the day began (100% minus the first reading).</summary>
    public double EmptyWidth { get; } = emptyWidth;

    /// <summary>The red part: what was lost during the day, from the first to the last reading.</summary>
    public double LostWidth { get; } = lostWidth;

    /// <summary>The blue part: the charge left at the last reading of the day.</summary>
    public double ChargeWidth { get; } = chargeWidth;

    public bool WasCharged { get; } = wasCharged;

    /// <summary>Tooltip and screen-reader text, for example "Mon 24 Nov: 100% to 95%".</summary>
    public string Description { get; } = description;
}

/// <summary>The analytics window of one device. One window is reused: <see cref="ShowDevice"/> switches the device.</summary>
public sealed class AnalyticsViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>The width of the track that stands for 0% to 100%.</summary>
    public const double TrackWidth = 240;

    private const string NoData = "–";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    private readonly AnalyticsCoordinator _analytics;
    private readonly object _refreshGate = new();
    private string? _deviceId;
    private string _name = string.Empty;
    private string _photoSource = string.Empty;
    private string _lastChargedText = "Not recorded yet";
    private string _chargedToText = NoData;
    private string _averageLifeText = "Not enough data yet";
    private bool _hasSamples;
    private int _version;
    private int _disposed;
    private long _lastRefreshTimestamp;
    private bool _refreshScheduled;

    public AnalyticsViewModel(AnalyticsCoordinator analytics)
    {
        _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
        _analytics.SampleStored += OnSampleStored;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<AnalyticsDayViewModel> Days { get; } = new();

    public string Name
    {
        get => _name;
        private set => SetField(ref _name, value);
    }

    public string PhotoSource
    {
        get => _photoSource;
        private set => SetField(ref _photoSource, value);
    }

    public string LastChargedText
    {
        get => _lastChargedText;
        private set => SetField(ref _lastChargedText, value);
    }

    public string ChargedToText
    {
        get => _chargedToText;
        private set => SetField(ref _chargedToText, value);
    }

    public string AverageLifeText
    {
        get => _averageLifeText;
        private set => SetField(ref _averageLifeText, value);
    }

    public bool HasSamples
    {
        get => _hasSamples;
        private set
        {
            if (SetField(ref _hasSamples, value))
            {
                OnPropertyChanged(nameof(HasNoSamples));
            }
        }
    }

    public bool HasNoSamples => !HasSamples;

    public string? DeviceId => _deviceId;

    /// <summary>
    /// Shows a device. Its name and photo come from the catalog, so the window works while the device is offline or not polled.
    /// </summary>
    public void ShowDevice(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        if (!string.Equals(_deviceId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            _deviceId = deviceId;
            Days.Clear();
            HasSamples = false;
            LastChargedText = "Not recorded yet";
            ChargedToText = NoData;
            AverageLifeText = "Not enough data yet";
        }

        if (BuiltInDevices.CatalogById.TryGetValue(deviceId, out var definition))
        {
            Name = definition.Name;
            PhotoSource = BatteryImageHelper.ResolveSource(definition.CreateConfiguration(), offline: false);
        }
        else
        {
            Name = deviceId;
            PhotoSource = BatteryImageHelper.ResolveSource(new DeviceConfiguration { Id = deviceId, Name = deviceId }, offline: false);
        }

        _ = RefreshAsync();
    }

    /// <summary>Reads the report again. The result of an older call that finishes late is dropped.</summary>
    public async Task RefreshAsync()
    {
        var deviceId = _deviceId;
        if (deviceId is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        lock (_refreshGate)
        {
            _lastRefreshTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        var version = Interlocked.Increment(ref _version);
        BatteryAnalyticsReport report;
        try
        {
            report = await Task.Run(() => _analytics.GetReportAsync(deviceId)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || version != Volatile.Read(ref _version))
            {
                return;
            }

            Apply(report);
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _analytics.SampleStored -= OnSampleStored;
        }
    }

    private void OnSampleStored(object? sender, SampleStoredEventArgs args)
    {
        if (!string.Equals(args.DeviceId, _deviceId, StringComparison.OrdinalIgnoreCase) ||
            Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        TimeSpan wait;
        lock (_refreshGate)
        {
            if (_refreshScheduled)
            {
                return;
            }

            wait = RefreshInterval - System.Diagnostics.Stopwatch.GetElapsedTime(_lastRefreshTimestamp);
            if (wait > TimeSpan.Zero)
            {
                _refreshScheduled = true;
            }
        }

        if (wait <= TimeSpan.Zero)
        {
            _ = RefreshAsync();
            return;
        }

        // At most one refresh every RefreshInterval: a burst of samples is answered by one trailing refresh.
        _ = Task.Run(async () =>
        {
            await Task.Delay(wait).ConfigureAwait(false);
            lock (_refreshGate)
            {
                _refreshScheduled = false;
            }

            await RefreshAsync().ConfigureAwait(false);
        });
    }

    private void Apply(BatteryAnalyticsReport report)
    {
        HasSamples = report.HasSamples;

        var rows = new List<AnalyticsDayViewModel>(report.Days.Count);
        for (var index = 0; index < report.Days.Count; index++)
        {
            rows.Add(CreateDay(report.Days[index], isToday: index == report.Days.Count - 1));
        }

        Days.Clear();
        foreach (var row in rows)
        {
            Days.Add(row);
        }

        var today = report.Days[^1].Date;
        LastChargedText = FormatLastCharged(report.LastCharge, today);
        ChargedToText = FormatChargedTo(report.LastCharge);
        AverageLifeText = FormatAverageLife(report.AverageDaysPerFullBattery);
    }

    internal static AnalyticsDayViewModel CreateDay(DailyUsage day, bool isToday)
    {
        var culture = CultureInfo.CurrentCulture;
        var date = day.Date.ToDateTime(TimeOnly.MinValue);
        var dayLabel = isToday ? "Today" : date.ToString("ddd d", culture);
        var fullDate = date.ToString("ddd d MMM", culture);
        var charged = day.WasCharged ? ", charged" : string.Empty;
        if (day.FirstPercent is not int first || day.LastPercent is not int last)
        {
            return new AnalyticsDayViewModel(dayLabel, NoData, hasData: false, 0, 0, 0, day.WasCharged,
                $"{fullDate}: No data{charged}");
        }

        // The track is 0% to 100%, drawn as empty, then red (lost during the day), then blue (charge left at the end of the day).
        first = Math.Clamp(first, 0, 100);
        last = Math.Clamp(last, 0, 100);
        var lost = Math.Max(0, first - last);
        var empty = 100 - Math.Max(first, last);
        var lostWidth = lost == 0 ? 0 : Math.Max(2, TrackWidth * lost / 100d);
        var emptyWidth = TrackWidth * empty / 100d;
        var chargeWidth = Math.Max(0, TrackWidth - emptyWidth - lostWidth);
        var description = first == last
            ? $"{fullDate}: {first}%{charged}"
            : lost > 0
                ? $"{fullDate}: {first}% to {last}%, {lost}% used{charged}"
                : $"{fullDate}: {first}% to {last}%{charged}";
        return new AnalyticsDayViewModel(
            dayLabel, FormatRange(first, last), hasData: true, emptyWidth, lostWidth, chargeWidth, day.WasCharged, description);
    }

    /// <summary>"100% – 95%", or just "95%" when the first and the last reading are the same.</summary>
    internal static string FormatRange(int first, int last) =>
        first == last ? $"{first}%" : $"{first}% – {last}%";

    internal static string FormatLastCharged(ChargeInfo? charge, DateOnly today)
    {
        if (charge is null)
        {
            return "Not recorded yet";
        }

        if (charge.IsChargingNow)
        {
            return "Charging now";
        }

        var local = TimeZoneInfo.ConvertTime(charge.EndedAt, TimeZoneInfo.Local);
        var daysAgo = today.DayNumber - DateOnly.FromDateTime(local.DateTime).DayNumber;
        var relative = daysAgo switch
        {
            <= 0 => "today",
            1 => "yesterday",
            _ => $"{daysAgo} days ago"
        };
        return $"{local.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture)} ({relative})";
    }

    internal static string FormatChargedTo(ChargeInfo? charge) => charge switch
    {
        null => NoData,
        { IsChargingNow: true } => $"{charge.ChargedTo}% so far",
        _ => $"{charge.ChargedTo}%"
    };

    internal static string FormatAverageLife(double? days)
    {
        if (days is not double value)
        {
            return "Not enough data yet";
        }

        var oneDecimal = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        if (oneDecimal >= 10)
        {
            var whole = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            return $"{whole} days";
        }

        return oneDecimal == 1 ? "1 day" : $"{oneDecimal.ToString("0.0", CultureInfo.CurrentCulture)} days";
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
