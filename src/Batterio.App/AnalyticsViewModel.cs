using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Batterio.Core;
using Batterio.Core.Analytics;

namespace Batterio.App;

/// <summary>One column of the "battery used per day" chart.</summary>
public sealed class AnalyticsBarViewModel(
    string value,
    double barHeight,
    bool hasData,
    string dayLabel,
    string dateLabel,
    bool wasCharged,
    string description)
{
    public string Value { get; } = value;

    public double BarHeight { get; } = barHeight;

    public bool HasData { get; } = hasData;

    public bool HasNoData => !HasData;

    public string DayLabel { get; } = dayLabel;

    public string DateLabel { get; } = dateLabel;

    public bool WasCharged { get; } = wasCharged;

    /// <summary>Tooltip and screen-reader text, for example "Mon 24 Nov: 12% used".</summary>
    public string Description { get; } = description;
}

/// <summary>The analytics window of one device. One window is reused: <see cref="ShowDevice"/> switches the device.</summary>
public sealed class AnalyticsViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>The height of a bar that used 100% of the battery in a day.</summary>
    public const double ChartHeight = 120;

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

    public ObservableCollection<AnalyticsBarViewModel> Bars { get; } = new();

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
            Bars.Clear();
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

        var bars = new List<AnalyticsBarViewModel>(report.Days.Count);
        for (var index = 0; index < report.Days.Count; index++)
        {
            bars.Add(CreateBar(report.Days[index], isToday: index == report.Days.Count - 1));
        }

        Bars.Clear();
        foreach (var bar in bars)
        {
            Bars.Add(bar);
        }

        var today = report.Days[^1].Date;
        LastChargedText = FormatLastCharged(report.LastCharge, today);
        ChargedToText = FormatChargedTo(report.LastCharge);
        AverageLifeText = FormatAverageLife(report.AverageDaysPerFullBattery);
    }

    private static AnalyticsBarViewModel CreateBar(DailyUsage day, bool isToday)
    {
        var culture = CultureInfo.CurrentCulture;
        var date = day.Date.ToDateTime(TimeOnly.MinValue);
        var dayLabel = isToday ? "Today" : date.ToString("ddd", culture);
        var dateLabel = date.ToString("%d", culture);
        var fullDate = date.ToString("ddd d MMM", culture);
        var charged = day.WasCharged ? ", charged" : string.Empty;
        if (day.PercentUsed is not int used)
        {
            return new AnalyticsBarViewModel(NoData, 0, hasData: false, dayLabel, dateLabel, day.WasCharged,
                $"{fullDate}: No data{charged}");
        }

        // The full height is 100% of the battery, so 8% used fills 8% of the bar's track.
        var height = used == 0 ? 0 : Math.Max(2, ChartHeight * Math.Min(used, 100) / 100d);
        return new AnalyticsBarViewModel(
            $"{used}%", height, hasData: true, dayLabel, dateLabel, day.WasCharged,
            $"{fullDate}: {used}% used{charged}");
    }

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
