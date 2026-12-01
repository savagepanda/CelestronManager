using System.Globalization;
using System.Windows.Data;

namespace CelestronManager.App.ViewModels;

/// <summary>MultiBinding converter: true only when every bound value is true.</summary>
public sealed class AllTrueConverter : IMultiValueConverter
{
    public static AllTrueConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.All(v => v is true);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
