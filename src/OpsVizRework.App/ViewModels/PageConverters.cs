using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Formatting;

namespace OpsVizRework.ViewModels;

// Локальные конвертеры для визуальных состояний строк таблицы операций.
// ---------------------------------------------------------------------------
// Локальные конвертеры для визуальных состояний строк (обзор + таблица операций).
// ---------------------------------------------------------------------------

/// <summary>Цветная точка продукта в строке (по стабильному хешу названия).</summary>
public sealed class ProductDotConverter : IValueConverter
{
    public static readonly ProductDotConverter Instance = new();
    private static readonly IBrush Empty = new SolidColorBrush(Palette.Faint);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? Palette.ProductBrush(s) : Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Цветная полоса важности слева от строки очереди: красная/янтарная для проблем, синяя для заметок.</summary>
public sealed class QueueStripeConverter : IMultiValueConverter
{
    public static readonly QueueStripeConverter Instance = new();
    private static readonly IBrush Danger = new SolidColorBrush(Palette.Danger);
    private static readonly IBrush Warning = new SolidColorBrush(Palette.Warning);
    private static readonly IBrush Info = new SolidColorBrush(Palette.Info);
    private static readonly IBrush None = Brushes.Transparent;

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var attention = First<bool>(values, 0);
        var normal = First<bool>(values, 1);
        var severity = First<FindingSeverity>(values, 2);
        if (attention) return severity == FindingSeverity.Critical ? Danger : Warning;
        return normal ? None : Info;
    }

    private static T First<T>(IList<object?> values, int index) =>
        index < values.Count && values[index] is T t ? t : default!;
}

/// <summary>Подпись признака: пустая строка у массово нормальной операции превращается в «массы в норме».</summary>
public sealed class FlagLabelConverter : IValueConverter
{
    public static readonly FlagLabelConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? s : "массы в норме";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>«210 000 → 196 000 т»; отсутствующая масса аккуратно превращается в «—».</summary>
public sealed class MassPairLineConverter : IMultiValueConverter
{
    public static readonly MassPairLineConverter Instance = new();
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var src = values.Count > 0 ? values[0] as string ?? "" : "";
        var dst = values.Count > 1 ? values[1] as string ?? "" : "";
        var srcMissing = string.IsNullOrEmpty(src) || src == "—";
        var dstMissing = string.IsNullOrEmpty(dst) || dst == "—";
        if (srcMissing && dstMissing) return "массы нет";
        return $"{(srcMissing ? "—" : src)} → {(dstMissing ? "—" : dst)} т";
    }
}

/// <summary>
/// Знаковая разница масс для таблицы/очереди: «+14 000», «−3», «0»; null — «—».
/// Форматируем из числового Operation.Delta, не полагаясь на OperationRow.DeltaText.
/// </summary>
public sealed class DeltaSignedConverter : IValueConverter
{
    public static readonly DeltaSignedConverter Instance = new();
    public const string SignedFormat = "+#,##0.###;-#,##0.###;0";

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double d && !double.IsNaN(d) && !double.IsInfinity(d) ? Num.Signed(d, SignedFormat) : "—";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Строка «Δ +14 000 т» для очереди; при отсутствии разницы — «Δ —».</summary>
public sealed class DeltaLineConverter : IValueConverter
{
    public static readonly DeltaLineConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double d || double.IsNaN(d) || double.IsInfinity(d)) return "Δ —";
        var text = Num.Signed(d, DeltaSignedConverter.SignedFormat);
        return text == "0" ? "Δ 0 т" : $"Δ {text} т";
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Цвет знакового Δ / Δ%: красный для критичных, янтарный для разбаланса, иначе чернильный.</summary>
public sealed class DeltaBrushConverter : IMultiValueConverter
{
    public static readonly DeltaBrushConverter Instance = new();
    private static readonly IBrush Danger = new SolidColorBrush(Palette.Danger);
    private static readonly IBrush Warning = new SolidColorBrush(Palette.Warning);
    private static readonly IBrush Ink = new SolidColorBrush(Palette.InkSoft);
    private static readonly IBrush Muted = new SolidColorBrush(Palette.Muted);

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var critical = values.Count > 0 && values[0] is true;
        var warning = values.Count > 1 && values[1] is true;
        if (critical) return Danger;
        if (warning) return Warning;
        return parameter is string p && p.Equals("queue", StringComparison.OrdinalIgnoreCase) ? Muted : Ink;
    }
}

/// <summary>Насыщенная точка отметки в очереди: цвет выбранной отметки; без отметки — прозрачная.</summary>
public sealed class MarkDotBrushConverter : IValueConverter
{
    public static readonly MarkDotBrushConverter Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && i >= 0 && i < Palette.MarkCount
            ? new SolidColorBrush(Palette.MarkForeground(i))
            : Brushes.Transparent;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Числовая масса: значение — тёмным, прочерк «—» — приглушённым.</summary>
public sealed class MassForegroundConverter : IValueConverter
{
    public static readonly MassForegroundConverter Instance = new();
    private static readonly IBrush Ink = new SolidColorBrush(Palette.Ink);
    private static readonly IBrush Muted = new SolidColorBrush(Palette.Muted);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double ? Ink : Muted;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
