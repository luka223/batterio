namespace Batterio.Core.Abstractions;

public interface IWindowCoordinator
{


    void TogglePopup();

    void ShowPopup();

    void HidePopup();

    void ShowTrayMenu();

    Task ShowSettingsAsync();

    /// <summary>Opens the analytics window on a device, or switches the open one to it.</summary>
    Task ShowAnalyticsAsync(string deviceId);

    void ReportStartupError(string message);

    Task CloseAsync();
}

