namespace Batterio.Core.Analytics;

/// <summary>One recorded battery level of a device at a moment in time.</summary>
public sealed record BatterySample(string DeviceId, DateTimeOffset RecordedAt, int Percentage, bool IsCharging);
