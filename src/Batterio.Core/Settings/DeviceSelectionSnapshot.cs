namespace Batterio.Core;

public sealed record DeviceSelectionState
{
    public required BuiltInDeviceDefinition Device { get; init; }

    public bool IsPresent { get; init; }

    public bool IsSelected { get; init; }

    /// <summary>The user opted in to show this device on the taskbar strip.</summary>
    public bool IsOnTaskbar { get; init; }

    public string? Error { get; init; }

    public string DeviceId => Device.Id;

    public string Name => Device.Name;

    public DeviceKind Kind => Device.Kind;
}

public sealed record DeviceSelectionSnapshot
{
    public DeviceSelectionSnapshot(
        long revision,
        bool isLoading,
        IReadOnlyList<DeviceSelectionState> devices,
        string? error = null,
        bool analyticsEnabled = false,
        string? settingsLoadError = null,
        bool capsLockOverlayEnabled = false,
        CapsLockOverlayCorner capsLockOverlayCorner = CapsLockOverlayCorner.TopRight)
    {
        SettingsLoadError = settingsLoadError;
        Revision = revision;
        IsLoading = isLoading;
        Devices = devices.ToArray();
        Error = error;
        AnalyticsEnabled = analyticsEnabled;
        CapsLockOverlayEnabled = capsLockOverlayEnabled;
        CapsLockOverlayCorner = Enum.IsDefined(capsLockOverlayCorner)
            ? capsLockOverlayCorner
            : CapsLockOverlayCorner.TopRight;
    }

    public long Revision { get; }

    public bool IsLoading { get; }

    public IReadOnlyList<DeviceSelectionState> Devices { get; }

    public string? Error { get; }

    /// <summary>The user opted in to battery analytics.</summary>
    public bool AnalyticsEnabled { get; }

    /// <summary>The user opted in to the on-screen Caps Lock overlay.</summary>
    public bool CapsLockOverlayEnabled { get; }

    /// <summary>Corner where the Caps Lock overlay is shown.</summary>
    public CapsLockOverlayCorner CapsLockOverlayCorner { get; }

    /// <summary>
    /// Set for the whole run when the settings file existed but could not be loaded, so every value here is a default and not what
    /// the user chose. Null when the settings loaded, or there was no file yet.
    /// </summary>
    public string? SettingsLoadError { get; }
}

public sealed class DeviceSelectionSnapshotChangedEventArgs(DeviceSelectionSnapshot snapshot) : EventArgs
{
    public DeviceSelectionSnapshot Snapshot { get; } = snapshot;
}
