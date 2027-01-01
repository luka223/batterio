using System.Reflection;

namespace Batterio.App;

public partial class SettingsPage : ContentPage
{
    private SettingsViewModel? ViewModel => BindingContext as SettingsViewModel;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        VersionLabel.Text = $"Version {GetDisplayVersion()}";
    }

    private static string GetDisplayVersion()
    {
        var version = typeof(SettingsPage).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var metadataStart = version.IndexOf('+');
        return metadataStart >= 0 ? version[..metadataStart] : version;
    }

    private void OnCheckForUpdatesClicked(object? sender, EventArgs e)
    {
        if (ViewModel is { CanCheckForUpdates: true } viewModel)
        {
            _ = viewModel.CheckForUpdatesAsync();
        }
    }

    private void OnDownloadUpdateClicked(object? sender, EventArgs e)
    {
        if (ViewModel is { CanDownloadUpdate: true } viewModel)
        {
            _ = viewModel.DownloadUpdateAsync();
        }
    }

    private void OnInstallUpdateClicked(object? sender, EventArgs e)
    {
        if (ViewModel is { CanInstallUpdate: true } viewModel)
        {
            _ = viewModel.InstallUpdateAsync();
        }
    }

    private void OnOpenReleasesPageClicked(object? sender, EventArgs e)
    {
        _ = SettingsViewModel.OpenReleasesPageAsync();
    }

    private void OnStartupCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (ViewModel is not null && !ViewModel.IsStartupPending && !ViewModel.IsApplyingStartup)
        {
            _ = ViewModel.SetStartupRegisteredAsync(e.Value);
        }
    }

    private async void OnAnalyticsCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        // CheckedChanged also fires for changes made by code (the initial binding, a revert); only the user's click is acted on.
        if (ViewModel is not { IsApplyingAnalytics: false, IsAnalyticsPending: false } viewModel ||
            e.Value == viewModel.IsAnalyticsCommitted)
        {
            return;
        }

        try
        {
            if (e.Value)
            {
                // Turning it on deletes nothing, so it needs no confirmation.
                await viewModel.EnableAnalyticsAsync();
                return;
            }

            var confirmed = await DisplayAlertAsync(
                "Turn off analytics?",
                "Batterio will stop recording battery levels and permanently delete all analytics history stored on this PC. This can't be undone.",
                "Turn off and delete",
                "Cancel");
            if (confirmed)
            {
                await viewModel.DisableAnalyticsAsync();
            }
            else
            {
                viewModel.RevertAnalyticsToggle();
            }
        }
        catch (Exception)
        {
            // The view model reports its own failures; never let an exception escape an async void handler.
            viewModel.RevertAnalyticsToggle();
        }
    }

    private async void OnDeleteAnalyticsHistoryClicked(object? sender, EventArgs e)
    {
        if (ViewModel is not { CanDeleteAnalyticsHistory: true } viewModel)
        {
            return;
        }

        try
        {
            var confirmed = await DisplayAlertAsync(
                "Delete analytics history?",
                "This permanently deletes analytics.db, the battery history stored on this PC. This can't be undone.",
                "Delete",
                "Cancel");
            if (confirmed)
            {
                await viewModel.DeleteAnalyticsHistoryAsync();
            }
        }
        catch (Exception)
        {
            // The view model reports its own failures; never let an exception escape an async void handler.
        }
    }

    private void OnCapsLockOverlayCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (ViewModel is not { IsApplyingCapsLockOverlay: false, IsCapsLockOverlayPending: false } viewModel ||
            e.Value == viewModel.IsCapsLockOverlayCommitted)
        {
            return;
        }

        _ = viewModel.SetCapsLockOverlayEnabledAsync(e.Value);
    }

    private void OnCapsLockCornerSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not { IsApplyingCapsLockOverlay: false, IsCapsLockOverlayPending: false } viewModel ||
            sender is not Picker { SelectedIndex: >= 0 } picker)
        {
            return;
        }

        _ = viewModel.SetCapsLockOverlayCornerByIndexAsync(picker.SelectedIndex);
    }

    private void OnDeviceCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        var viewModel = ViewModel;
        if (viewModel?.IsApplyingSnapshot == true ||
            sender is not CheckBox { BindingContext: DeviceSelectionItemViewModel item })
        {
            return;
        }

        if (viewModel is not null)
        {
            _ = viewModel.SetDeviceSelectedAsync(item, e.Value);
        }
    }

    private void OnTaskbarCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        var viewModel = ViewModel;
        if (viewModel?.IsApplyingSnapshot == true ||
            sender is not CheckBox { BindingContext: DeviceSelectionItemViewModel item })
        {
            return;
        }

        if (viewModel is not null)
        {
            _ = viewModel.SetDeviceOnTaskbarAsync(item, e.Value);
        }
    }
}
