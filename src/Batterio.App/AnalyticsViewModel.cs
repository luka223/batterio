using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Batterio.Core;
using Batterio.Core.Analytics;

namespace Batterio.App;

/// <summary>
/// One row of the "battery per day" chart. The track, left to right, is empty, red, blue, then green. On a day without a
/// charge it shows the level: empty for what was used before the day, red for what the day used, blue for what was left. On a day
/// with a charge it shows amounts: red for everything discharged, green for everything charged, blue for the rest of the 100%.
/// </summary>
public sealed class AnalyticsDayViewModel(
    string dayLabel,
    string rangeText,
    bool hasData,
    double emptyWidth,
    double lostWidth,
    double leftWidth,
    double chargedWidth,
    bool wasCharged,
    string description)
{
    public string DayLabel { get; } = dayLabel;

    /// <summary>For example "100% – 95%", or "–" when nothing was recorded that day.</summary>
    public string RangeText { get; } = rangeText;

    public bool HasData { get; } = hasData;

    /// <summary>The part of the track that was already empty when the day began. Only on a day without a charge.</summary>
    public double EmptyWidth { get; } = emptyWidth;

    /// <summary>The red part: what was discharged during the day.</summary>
    public double LostWidth { get; } = lostWidth;

    /// <summary>The blue part: the level left at the end of the day, or on a day with a charge, the rest of the track.</summary>
    public double LeftWidth { get; } = leftWidth;

    /// <summary>The green part: what was charged during the day.</summary>
    public double ChargedWidth { get; } = chargedWidth;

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
            return new AnalyticsDayViewModel(dayLabel, NoData, hasData: false, 0, 0, 0, 0, day.WasCharged,
                $"{fullDate}: No data{charged}");
        }

        first = Math.Clamp(first, 0, 100);
        last = Math.Clamp(last, 0, 100);
        var range = FormatRange(first, last);
        if (day.Charged > 0)
        {
            // Amounts, in this order of priority: red for what was discharged, green for what was charged, blue for the rest.
            // 30 charged to 100, then down to 50, is 50 red and 70 green, so green gets the 50 that are left and blue none.
            var discharged = Math.Clamp(day.Discharged, 0, 100);
            var chargedPoints = Math.Min(day.Charged, 100 - discharged);
            var redWidth = Segment(discharged);
            var greenWidth = Math.Min(Segment(chargedPoints), TrackWidth - redWidth);
            return new AnalyticsDayViewModel(
                dayLabel, range, hasData: true, 0, redWidth, Math.Max(0, TrackWidth - redWidth - greenWidth), greenWidth,
                day.WasCharged,
                $"{fullDate}: {first}% to {last}%, {day.Discharged}% used, {day.Charged}% charged");
        }

        // The level: empty for what was used before the day, red for what the day used, blue for what was left at its end.
        var lost = Math.Max(0, first - last);
        var lostWidth = Segment(lost);
        var emptyWidth = TrackWidth * (100 - Math.Max(first, last)) / 100d;
        var leftWidth = Math.Max(0, TrackWidth - emptyWidth - lostWidth);
        var description = first == last
            ? $"{fullDate}: {first}%{charged}"
            : lost > 0
                ? $"{fullDate}: {first}% to {last}%, {lost}% used{charged}"
                : $"{fullDate}: {first}% to {last}%{charged}";
        return new AnalyticsDayViewModel(
            dayLabel, range, hasData: true, emptyWidth, lostWidth, leftWidth, 0, day.WasCharged, description);
    }

    /// <summary>The width of a part of the track. A part that is not zero is at least 2 pixels wide, so 1% stays visible.</summary>
    private static double Segment(int points) => points <= 0 ? 0 : Math.Max(2, TrackWidth * points / 100d);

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
