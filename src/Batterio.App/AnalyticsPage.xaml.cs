using System.Globalization;

namespace Batterio.App;

public partial class AnalyticsPage : ContentPage
{
    public AnalyticsPage(AnalyticsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}

/// <summary>Keeps the room of the charge glyph in every column, so the columns line up, and shows it only on days with a charge.</summary>
public sealed class ChargedOpacityConverter : IValueConverter
{
    public static ChargedOpacityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? 1d : 0d;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
