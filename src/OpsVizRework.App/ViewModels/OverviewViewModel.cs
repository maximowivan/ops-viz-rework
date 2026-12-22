using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Formatting;

namespace OpsVizRework.ViewModels;

/// <summary>Фильтр очереди на «Обзоре смены». Карточки KPI и чипы ставят один и тот же фильтр.</summary>
public enum QueueFilter
{
    Attention,
    ZeroMissing,
    Imbalance,
    Manual,
    Open,
    All
}

/// <summary>
/// Состояние обзора смены: счётчики KPI и отфильтрованная очередь, отсортированная
/// по важности (Priority desc), затем по времени начала. Пересчитывается из
/// <see cref="MainViewModel.Operations"/> при каждом DataChanged.
/// </summary>
public sealed class OverviewViewModel
{
    private readonly MainViewModel _vm;

    public OverviewViewModel(MainViewModel vm)
    {
        _vm = vm;
        _vm.DataChanged += Refresh;
        Refresh();
    }

    public QueueFilter Filter { get; private set; } = QueueFilter.Attention;
    public ObservableCollection<OperationRow> Rows { get; } = new();

    public int TotalCount { get; private set; }
    public int AttentionCount { get; private set; }
    public int CriticalMassCount { get; private set; }
    public int ImbalanceCount { get; private set; }
    public int ManualCount { get; private set; }
    public int OpenCount { get; private set; }
    public int NormalCount { get; private set; }
    public int MarkedCount { get; private set; }
    public double ThresholdPct => _vm.ThresholdPct;

    /// <summary>Данные (очередь, счётчики, активный фильтр) пересчитаны.</summary>
    public event Action? Changed;

    public void Refresh()
    {
        var ops = _vm.Operations;
        TotalCount = ops.Count;
        AttentionCount = ops.Count(r => r.IsAttention);
        CriticalMassCount = ops.Count(r => r.HasMissing || r.HasZero);
        ImbalanceCount = ops.Count(r => r.HasImbalance);
        ManualCount = ops.Count(r => r.HasManual);
        OpenCount = ops.Count(r => r.IsOpen);
        NormalCount = ops.Count(r => r.IsNormal);
        MarkedCount = ops.Count(r => r.IsMarked);
        RebuildRows();
        Changed?.Invoke();
    }

    public void SetFilter(QueueFilter filter)
    {
        if (Filter == filter) return;
        Filter = filter;
        RebuildRows();
        Changed?.Invoke();
    }

    public int CountFor(QueueFilter filter) => filter switch
    {
        QueueFilter.Attention => AttentionCount,
        QueueFilter.ZeroMissing => CriticalMassCount,
        QueueFilter.Imbalance => ImbalanceCount,
        QueueFilter.Manual => ManualCount,
        QueueFilter.Open => OpenCount,
        _ => TotalCount
    };

    private void RebuildRows()
    {
        IEnumerable<OperationRow> query = Filter switch
        {
            QueueFilter.Attention => _vm.Operations.Where(r => r.IsAttention),
            QueueFilter.ZeroMissing => _vm.Operations.Where(r => r.HasMissing || r.HasZero),
            QueueFilter.Imbalance => _vm.Operations.Where(r => r.HasImbalance),
            QueueFilter.Manual => _vm.Operations.Where(r => r.HasManual),
            QueueFilter.Open => _vm.Operations.Where(r => r.IsOpen),
            _ => _vm.Operations
        };
        var ordered = query
            .OrderByDescending(r => r.Priority)
            .ThenBy(r => r.Start)
            .ThenBy(r => r.Operation.RowNumber)
            .ToList();
        Rows.Clear();
        foreach (var row in ordered) Rows.Add(row);
    }
}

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
