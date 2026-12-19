using System.Globalization;
using System.Windows.Data;

namespace MusicQuality.Desktop;

/// <summary>
/// A height minus the space to keep free below it (the converter parameter), never less than zero. The window uses it
/// to cap the settings so they scroll on a short screen instead of pushing Scan, the progress bar and the results off
/// the bottom.
/// </summary>
public sealed class SpaceLeftConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var height = value is double h && double.IsFinite(h) ? h : double.PositiveInfinity;
        var reserve = double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : 0;
        return Math.Max(0, height - reserve);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
