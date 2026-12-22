using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using OpsVizRework.Core.Analysis;

namespace OpsVizRework.Converters;

public sealed class MarkBrushConverter : IValueConverter
{
    public static readonly MarkBrushConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new SolidColorBrush(Palette.MarkColor(value is int i ? i : -1));
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class MarkForegroundConverter : IValueConverter
{
    public static readonly MarkForegroundConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new SolidColorBrush(Palette.MarkForeground(value is int i ? i : -1));
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SeverityBrushConverter : IValueConverter
{
    public static readonly SeverityBrushConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var severity = value is FindingSeverity s ? s : FindingSeverity.Info;
        var soft = parameter is string p && p.Equals("soft", StringComparison.OrdinalIgnoreCase);
        return new SolidColorBrush(soft ? Palette.SeveritySoftColor(severity) : Palette.SeverityColor(severity));
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolOpacityConverter : IValueConverter
{
    public static readonly BoolOpacityConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? 1.0 : 0.45;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

