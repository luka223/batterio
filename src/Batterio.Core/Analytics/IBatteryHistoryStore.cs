namespace Batterio.Core.Analytics;

/// <summary>
/// Durable storage for recorded battery samples. Implementations must never throw from opening or migrating the
/// storage: when it cannot be used, writes become no-ops and reads return nothing.
/// </summary>
public interface IBatteryHistoryStore : IAsyncDisposable
{
    /// <summary>True while any file that holds history exists on disk. Cheap; it does not open the database.</summary>
    bool HasStoredData { get; }

    Task AppendAsync(BatterySample sample, CancellationToken cancellationToken = default);

    /// <summary>The most recent sample of a device, or null when there is none.</summary>
    Task<BatterySample?> GetLatestAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>Every sample of a device recorded at or after <paramref name="since"/>, oldest first.</summary>
    Task<IReadOnlyList<BatterySample>> GetSamplesAsync(string deviceId, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>Removes every sample recorded before <paramref name="olderThan"/>.</summary>
    Task PruneAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);

    /// <summary>Removes the whole history, including the files that hold it. Throws <see cref="IOException"/> when a file cannot be removed.</summary>
    Task DeleteAllAsync(CancellationToken cancellationToken = default);
}
