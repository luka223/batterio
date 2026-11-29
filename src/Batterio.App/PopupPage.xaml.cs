using Batterio.Core.Abstractions;

namespace Batterio.App;

public partial class PopupPage : ContentPage
{
    private CancellationTokenSource? _refreshAnimationCancellation;
    private BatteryViewModel? _viewModel;

    public PopupPage(BatteryViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        BindingContext = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_viewModel?.IsRefreshing == true)
        {
            StartRefreshAnimation();
        }
    }

    protected override void OnDisappearing()
    {
        StopRefreshAnimation();
        base.OnDisappearing();
    }

    protected override void OnHandlerChanged()
    {
        if (Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement previous)
        {
            previous.KeyDown -= OnNativeKeyDown;
        }

        base.OnHandlerChanged();

        if (Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement current)
        {
            current.KeyDown += OnNativeKeyDown;
        }
    }

    private void OnNativeKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key == global::Windows.System.VirtualKey.Escape &&
            Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(Batterio.App.Windows.WindowCoordinator)) is Batterio.App.Windows.WindowCoordinator windows)
        {
            windows.HidePopup();
            args.Handled = true;
        }
    }

    // A tap gesture is stateless, so the row is never left selected. Rows react only while analytics is on.
    private void OnDeviceTapped(object? sender, TappedEventArgs e)
    {
        if (sender is BindableObject { BindingContext: DeviceStateViewModel { CanOpenAnalytics: true } item } &&
            Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(IWindowCoordinator)) is IWindowCoordinator windows)
        {
            _ = windows.ShowAnalyticsAsync(item.Id);
        }
    }

    private void OnDevicePointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Border { BindingContext: DeviceStateViewModel { CanOpenAnalytics: true } } border)
        {
            // Clearly different from the popup background, so the row reads as clickable.
            border.BackgroundColor = Application.Current?.RequestedTheme == AppTheme.Dark
                ? Color.FromArgb("#1E3A5F")
                : Color.FromArgb("#DBEAFE");
            SetHandCursor(border, hand: true);
        }
    }

    private void OnDevicePointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Border border)
        {
            border.BackgroundColor = Colors.Transparent;
            SetHandCursor(border, hand: false);
        }
    }

    // MAUI has no cursor API. WinUI picks the cursor from the element under the pointer, through its protected ProtectedCursor property.
    private static readonly System.Reflection.PropertyInfo? ProtectedCursorProperty =
        typeof(Microsoft.UI.Xaml.UIElement).GetProperty(
            "ProtectedCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static Microsoft.UI.Input.InputCursor? _handCursor;

    private static void SetHandCursor(Border border, bool hand)
    {
        try
        {
            if (border.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement element)
            {
                _handCursor ??= Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
                ProtectedCursorProperty?.SetValue(element, hand ? _handCursor : null);
            }
        }
        catch (Exception)
        {
            // The cursor is cosmetic; never let it break the row.
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(BatteryViewModel.IsRefreshing))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_viewModel?.IsRefreshing == true)
            {
                StartRefreshAnimation();
            }
            else
            {
                StopRefreshAnimation();
            }
        });
    }

    private void StartRefreshAnimation()
    {
        if (_refreshAnimationCancellation is not null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _refreshAnimationCancellation = cancellation;
        _ = AnimateRefreshIconAsync(cancellation.Token);
    }

    private void StopRefreshAnimation()
    {
        _refreshAnimationCancellation?.Cancel();
        _refreshAnimationCancellation?.Dispose();
        _refreshAnimationCancellation = null;
        RefreshIcon.CancelAnimations();
        _ = RefreshIcon.RotateToAsync(0, 180, Easing.CubicOut);
    }

    private async Task AnimateRefreshIconAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await RefreshIcon.RotateToAsync(RefreshIcon.Rotation + 360, 700, Easing.Linear);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
