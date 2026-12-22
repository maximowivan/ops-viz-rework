using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Controls;

/// <summary>Ось значений, к которой привязана серия в совмещённом режиме.</summary>
public enum TrendAxis
{
    Left,
    Right
}

public enum TrendChartMode
{
    Combined,
    Panels
}

/// <summary>Серия для отрисовки на тренде (готовится страницей/ViewModel).</summary>
public sealed class TrendSeriesData
{
    private bool? _hasValues;

    public string Tag { get; init; } = "";
    public Color Color { get; init; } = Palette.SeriesColor(0);
    public TrendAxis Axis { get; set; } = TrendAxis.Left;
    public bool Visible { get; set; } = true;
    public IReadOnlyList<PiPoint> Points { get; init; } = Array.Empty<PiPoint>();
    /// <summary>Серия была прочитана из PI (даже если точек нет или пришла ошибка).</summary>
    public bool Loaded { get; init; }
    public string? Error { get; init; }
    public TagKind Kind { get; init; }

    public bool HasValues => _hasValues ??= Points.Any(p => p.Value.HasValue);
    public bool HasPoints => Points.Count > 0;
}

/// <summary>Отметка сброса суточного сумматора: точка, на которой значение резко упало.</summary>
public sealed record TrendResetMarker(string Tag, DateTime Time, double FromValue, double ToValue);

/// <summary>Значение одной видимой серии в точке курсора.</summary>
public sealed record TrendCursorValue(
    string Tag,
    Color Color,
    double? Value,
    bool Loaded,
    DateTime RequestedAt,
    DateTime? ActualTime,
    bool IsStale,
    bool IsReset,
    string? Error)
{
    public bool HasValue => Value.HasValue;
}

/// <summary>Снимок перекрестия: ближайший момент выборки и значения всех видимых серий.</summary>
public sealed record TrendCursorReadout(DateTime Time, IReadOnlyList<TrendCursorValue> Values);

/// <summary>Результат расчёта шкалы Y: границы, шаг и подписи.</summary>
public readonly record struct AxisScale(double Min, double Max, double Step, IReadOnlyList<double> Ticks);

/// <summary>
/// Интерактивный график тренда без сторонних библиотек.
///  • <see cref="TrendChartMode.Combined"/> — одна ось X, левая и правая оси Y (правая только
///    если на неё назначены серии с данными); каждая серия выбирает ось через <see cref="TrendSeriesData.Axis"/>.
///  • <see cref="TrendChartMode.Panels"/> — у каждого видимого тега своя панель и шкала Y,
///    общая ось X и синхронное перекрестие.
///  • Перекрестие: ближайший момент выборки, вертикаль, точки на линиях; всплывающая
///    карточка в совмещённом режиме, значение в заголовке панели в режиме панелей.
///  • Окно операции: полупрозрачная заливка [начало, конец] и подписи «начало»/«конец».
///  • Сбросы сумматоров: янтарные треугольники у нижней границы графика/панели.
///  • Мышь: колесо — масштаб X вокруг курсора; левая кнопка с протяжкой — зум по выделению;
///    правая кнопка с протяжкой — сдвиг; двойной клик — сброс масштаба.
/// </summary>
public sealed class TrendChart : Control
{
    // ------------------------------------------------------------------ размеры/шрифты/цвета

    private const double CombinedHeight = 410;
    private const double PanelStep = 148;
    private const double PanelTop = 8;
    private const double PanelHeaderHeight = 28;
    private const double PanelPlotHeight = 92;
    private const double PanelLeftGutter = 68;
    private const double PanelRightMargin = 16;
    private const double CombinedTop = 24;
    private const double CombinedBottom = 34;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly Typeface UiRegular = new(FontFamily.Parse("Segoe UI"), FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface UiSemiBold = new(FontFamily.Parse("Segoe UI"), FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface MonoRegular = new(FontFamily.Parse("Cascadia Mono, Consolas, monospace"), FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface MonoSemiBold = new(FontFamily.Parse("Cascadia Mono, Consolas, monospace"), FontStyle.Normal, FontWeight.SemiBold);

    private static readonly Color InkColor = Color.Parse("#14212B");
    private static readonly Color SoftColor = Color.Parse("#35485A");
    private static readonly Color TickColor = Color.Parse("#5B6B7A");
    private static readonly Color MutedColor = Color.Parse("#8794A2");
    private static readonly Color FaintColor = Color.Parse("#A7B2BE");
    private static readonly Color PlotBgColor = Color.Parse("#FAFBFD");
    private static readonly Color GridColor = Color.Parse("#E8EEF3");
    private static readonly Color TimeGridColor = Color.Parse("#EDF2F6");
    private static readonly Color AxisColor = Color.Parse("#C3CED9");
    private static readonly Color AccentColor = Color.Parse("#0B8A8F");
    private static readonly Color AccentDarkColor = Color.Parse("#086F73");
    private static readonly Color AccentSoftColor = Color.Parse("#E2F4F4");
    private static readonly Color AccentBorderColor = Color.Parse("#B3E1E1");
    private static readonly Color AmberColor = Color.Parse("#D97706");
    private static readonly Color AmberTextColor = Color.Parse("#B45309");
    private static readonly Color AmberSoftColor = Color.Parse("#FFF4E0");
    private static readonly Color DangerColor = Color.Parse("#C93636");
    private static readonly Color DangerSoftColor = Color.Parse("#FDECEB");
    private static readonly Color CardBorderColor = Color.Parse("#D2DBE4");
    private static readonly Color ShadowColor = Color.Parse("#1A0F172A");

    private static readonly IBrush WhiteBrush = new SolidColorBrush(Colors.White);
    private static readonly IBrush InkBrush = new SolidColorBrush(InkColor);
    private static readonly IBrush SoftBrush = new SolidColorBrush(SoftColor);
    private static readonly IBrush TickBrush = new SolidColorBrush(TickColor);
    private static readonly IBrush MutedBrush = new SolidColorBrush(MutedColor);
    private static readonly IBrush FaintBrush = new SolidColorBrush(FaintColor);
    private static readonly IBrush PlotBgBrush = new SolidColorBrush(PlotBgColor);
    private static readonly IBrush AmberBrush = new SolidColorBrush(AmberColor);
    private static readonly IBrush AmberTextBrush = new SolidColorBrush(AmberTextColor);
    private static readonly IBrush AmberSoftBrush = new SolidColorBrush(AmberSoftColor);
    private static readonly IBrush DangerBrush = new SolidColorBrush(DangerColor);
    private static readonly IBrush DangerSoftBrush = new SolidColorBrush(DangerSoftColor);
    private static readonly IBrush AccentBrush = new SolidColorBrush(AccentColor);
    private static readonly IBrush AccentSoftBrush = new SolidColorBrush(AccentSoftColor);
    private static readonly IBrush CardBorderBrush = new SolidColorBrush(CardBorderColor);
    private static readonly IBrush ShadowBrush = new SolidColorBrush(ShadowColor);

    private static readonly Pen GridPen = new(new SolidColorBrush(GridColor), 1);
    private static readonly Pen TimeGridPen = new(new SolidColorBrush(TimeGridColor), 1);
    private static readonly Pen AxisPen = new(new SolidColorBrush(AxisColor), 1.2);
    private static readonly Pen TickPen = new(new SolidColorBrush(AxisColor), 1);
    private static readonly Pen CursorPen = new(new SolidColorBrush(Color.Parse("#64748B")), 1);
    private static readonly Pen WindowLinePen = new(new SolidColorBrush(Color.Parse("#990B8A8F")), 1.5);
    private static readonly Pen WindowLabelBorderPen = new(new SolidColorBrush(AccentBorderColor), 1);
    private static readonly Pen WhiteOutlinePen = new(WhiteBrush, 1.6);
    private static readonly Pen ResetOutlinePen = new(WhiteBrush, 1.1);
    private static readonly Pen SelectionPen = new(new SolidColorBrush(AccentColor), 1, new DashStyle(new double[] { 4, 3 }, 0));
    private static readonly IBrush SelectionFill = new SolidColorBrush(Color.FromArgb(0x24, 0x0B, 0x8A, 0x8F));
    private static readonly IBrush WindowFill = new SolidColorBrush(Color.FromArgb(0x16, 0x0B, 0x8A, 0x8F));

    private static readonly Dictionary<Color, IBrush> BrushCache = new();

    private static IBrush BrushOf(Color color)
    {
        lock (BrushCache)
        {
            if (BrushCache.TryGetValue(color, out var brush)) return brush;
            brush = new SolidColorBrush(color);
            BrushCache[color] = brush;
            return brush;
        }
    }

    // ------------------------------------------------------------------ состояние

    private readonly record struct HoverPlot(Rect Rect, TrendSeriesData? Series);

    private List<TrendSeriesData> _series = new();
    private List<TrendResetMarker> _resets = new();
    private List<TrendResetMarker>? _resetsOverride;
    private TrendChartMode _mode = TrendChartMode.Combined;

    private DateTime _fullFrom = DateTime.Today;
    private DateTime _fullTo = DateTime.Today.AddHours(1);
    private DateTime _viewFrom = DateTime.Today;
    private DateTime _viewTo = DateTime.Today.AddHours(1);

    private DateTime? _opStart;
    private DateTime? _opEnd;
    private string _opStartLabel = "начало";
    private string _opEndLabel = "конец";

    private TimeSpan _staleAfter = TimeSpan.FromMinutes(15);
    private string? _emptyHint;

    private Point? _hover;
    private bool _draggingZoom;
    private Point _dragStart;
    private Point _dragCurrent;
    private Rect _dragPlot;
    private bool _panning;
    private Point _panStart;
    private Rect _panPlot;
    private DateTime _panViewFrom;
    private DateTime _panViewTo;

    private TrendCursorReadout? _readout;
    private DateTime? _cursorTime;

    public TrendChart()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        Focusable = false;
    }

    // ------------------------------------------------------------------ события и свойства

    /// <summary>Изменилось окно X (зум/пан/сброс/новый диапазон).</summary>
    public event Action? ViewChanged;

    /// <summary>Изменилось состояние перекрестия; null — курсор вне графика.</summary>
    public event Action<TrendCursorReadout?>? CursorChanged;

    public TrendChartMode Mode => _mode;
    public DateTime FullFrom => _fullFrom;
    public DateTime FullTo => _fullTo;
    public DateTime ViewFrom => _viewFrom;
    public DateTime ViewTo => _viewTo;
    public bool IsZoomed => _viewFrom != _fullFrom || _viewTo != _fullTo;

    public DateTime? CursorTime => _cursorTime;
    public TrendCursorReadout? CursorReadout => _readout;

    /// <summary>Активные отметки сбросов (для видимых серий либо заданные через SetResets).</summary>
    public IReadOnlyList<TrendResetMarker> Resets => _resets;

    public IReadOnlyList<TrendSeriesData> Series => _series;

    /// <summary>Текст пустого состояния; можно задать из страницы («Читаю из PI…» и т.п.).</summary>
    public string? EmptyHint
    {
        get => _emptyHint;
        set
        {
            if (_emptyHint == value) return;
            _emptyHint = value;
            InvalidateVisual();
        }
    }

    /// <summary>Порог устаревания архивного значения для пометки в readout.</summary>
    public TimeSpan StaleAfter
    {
        get => _staleAfter;
        set
        {
            if (_staleAfter == value) return;
            _staleAfter = value;
            UpdateCursor();
            InvalidateVisual();
        }
    }

    // ------------------------------------------------------------------ публичный API

    /// <summary>
    /// Задать серии и полный диапазон X. Если <paramref name="resetView"/> = true или диапазон
    /// изменился — окно X сбрасывается на полный диапазон; иначе текущий зум сохраняется.
    /// </summary>
    public void SetData(IReadOnlyList<TrendSeriesData>? series, DateTime from, DateTime to, bool resetView = false)
    {
        _series = series is null ? new List<TrendSeriesData>() : series.Where(s => s is not null).ToList();
        if (to <= from) to = from.AddHours(1);
        var rangeChanged = from != _fullFrom || to != _fullTo;
        _fullFrom = from;
        _fullTo = to;
        if (resetView || rangeChanged || _viewTo <= _viewFrom)
        {
            _viewFrom = _fullFrom;
            _viewTo = _fullTo;
        }
        else
        {
            ClampView();
        }
        RecomputeResets();
        UpdateCursor();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>Показать только перечисленные теги (остальные серии скрываются).</summary>
    public void SetVisible(IEnumerable<string>? visibleTags)
    {
        var set = new HashSet<string>(visibleTags ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var s in _series) s.Visible = set.Contains(s.Tag);
        RecomputeResets();
        UpdateCursor();
        InvalidateVisual();
    }

    /// <summary>Назначить серии ось Y (в совмещённом режиме).</summary>
    public void SetAxis(string tag, TrendAxis axis)
    {
        foreach (var s in _series)
            if (string.Equals(s.Tag, tag, StringComparison.OrdinalIgnoreCase)) s.Axis = axis;
        UpdateCursor();
        InvalidateVisual();
    }

    /// <summary>Переключить режим отображения (совмещённый / по панелям).</summary>
    public void SetMode(TrendChartMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        UpdateCursor();
        InvalidateVisual();
    }

    /// <summary>Окно операции [start, end] для заливки и подписей; null — не показывать.</summary>
    public void SetOperationWindow(DateTime? start, DateTime? end, string startLabel = "начало", string endLabel = "конец")
    {
        _opStart = start;
        _opEnd = end;
        _opStartLabel = string.IsNullOrWhiteSpace(startLabel) ? "начало" : startLabel;
        _opEndLabel = string.IsNullOrWhiteSpace(endLabel) ? "конец" : endLabel;
        InvalidateVisual();
    }

    /// <summary>Явно задать отметки сбросов; null — определять автоматически по сериям.</summary>
    public void SetResets(IReadOnlyList<TrendResetMarker>? resets)
    {
        _resetsOverride = resets?.ToList();
        RecomputeResets();
        UpdateCursor();
        InvalidateVisual();
    }

    /// <summary>Сбросить масштаб к полному диапазону.</summary>
    public void ResetZoom()
    {
        _viewFrom = _fullFrom;
        _viewTo = _fullTo;
        UpdateCursor();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>Установить окно X (с ограничением по полному диапазону и минимальной ширине).</summary>
    public void ZoomTo(DateTime from, DateTime to)
    {
        if (to <= from) return;
        var fullTicks = (_fullTo - _fullFrom).Ticks;
        if (fullTicks <= 0) return;
        var fromTicks = Math.Clamp((from - _fullFrom).Ticks, 0, fullTicks);
        var toTicks = Math.Clamp((to - _fullFrom).Ticks, 0, fullTicks);
        if (toTicks <= fromTicks) return;
        var minTicks = Math.Min(fullTicks, TimeSpan.FromSeconds(10).Ticks);
        if (toTicks - fromTicks < minTicks)
        {
            var mid = (fromTicks + toTicks) / 2;
            fromTicks = mid - minTicks / 2;
            toTicks = fromTicks + minTicks;
            if (fromTicks < 0) { fromTicks = 0; toTicks = minTicks; }
            if (toTicks > fullTicks) { toTicks = fullTicks; fromTicks = toTicks - minTicks; }
        }
        _viewFrom = _fullFrom.AddTicks(fromTicks);
        _viewTo = _fullFrom.AddTicks(toTicks);
        UpdateCursor();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    // ------------------------------------------------------------------ статические помощники (тестируемые без окна)

    /// <summary>Высота контрола для режима: совмещённый — фиксированная, по панелям — по числу видимых.</summary>
    public static double ComputeHeight(TrendChartMode mode, int visibleCount)
    {
        if (mode == TrendChartMode.Combined) return CombinedHeight;
        if (visibleCount <= 0) return 240;
        return PanelTop + visibleCount * PanelStep + 6;
    }

    /// <summary>«Короткое» имя тега для readout/легенды: полное, без общего префикса или с усечением середины.</summary>
    public static string ShortTag(string? tag, int maxLength = 34)
    {
        var t = (tag ?? "").Trim();
        if (maxLength < 6) maxLength = 6;
        if (t.Length <= maxLength) return t;
        var colon = t.IndexOf(':');
        if (colon > 0 && colon <= 14 && t.Length - colon - 1 <= maxLength) return t[(colon + 1)..];
        var tail = Math.Max(maxLength * 2 / 3, 4);
        var head = maxLength - tail - 1;
        if (head < 2) return "…" + t[^Math.Min(t.Length, maxLength - 1)..];
        return t[..head] + "…" + t[^tail..];
    }

    /// <summary>Построить «красивую» шкалу Y (1/2/2.5/5 × 10^n), покрывающую min..max.</summary>
    public static AxisScale ComputeAxis(double min, double max, int targetCount = 5)
    {
        if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max))
            return new AxisScale(0, 1, 0.2, new[] { 0.0, 0.2, 0.4, 0.6, 0.8, 1.0 });
        if (max < min) (min, max) = (max, min);
        targetCount = Math.Clamp(targetCount, 2, 10);
        var nonNegative = min >= 0;
        if (max - min < 1e-9)
        {
            var center = (min + max) / 2.0;
            var pad = Math.Max(Math.Abs(center) * 0.05, nonNegative ? 0.5 : 0.5);
            min = Math.Max(nonNegative ? 0 : double.NegativeInfinity, center - pad);
            max = center + pad;
        }
        else
        {
            var pad = (max - min) * 0.04;
            min -= pad;
            max += pad;
        }

        var range = max - min;
        var rawStep = range / Math.Max(1, targetCount - 1);
        var step = NiceStep(rawStep);
        double lo = 0, hi = 1;
        var tickLo = 0.0;
        var count = 2;
        var minTicks = Math.Min(targetCount, 5);
        var guard = 0;
        while (guard++ < 32)
        {
            lo = Math.Floor(min / step + 1e-9) * step;
            hi = Math.Ceiling(max / step - 1e-9) * step;
            // Для неотрицательных величин (тонны, счётчики) не подписываем отрицательные деления:
            // нижний запас остаётся только как поле под линией на нуле (там же маркеры сброса).
            tickLo = nonNegative && lo < 0 ? 0 : lo;
            count = (int)Math.Round((hi - tickLo) / step) + 1;
            if (count > targetCount + 2)
            {
                step = NextNiceStep(step);
                continue;
            }
            if (count < minTicks)
            {
                var prev = PrevNiceStep(step);
                if (prev > 0 && prev < step * 0.999)
                {
                    var pl = Math.Floor(min / prev + 1e-9) * prev;
                    var ph = Math.Ceiling(max / prev - 1e-9) * prev;
                    var ptl = nonNegative && pl < 0 ? 0 : pl;
                    var prevCount = (int)Math.Round((ph - ptl) / prev) + 1;
                    if (prevCount <= targetCount + 2)
                    {
                        step = prev;
                        continue;
                    }
                }
            }
            break;
        }
        if (hi <= tickLo) hi = tickLo + step;
        if (count < 2) count = 2;
        var ticks = new double[count];
        for (var i = 0; i < count; i++)
        {
            var v = tickLo + step * i;
            if (Math.Abs(v) < step * 1e-9) v = 0;
            ticks[i] = v;
        }
        return new AxisScale(Math.Min(lo, ticks[0]), Math.Max(hi, ticks[^1]), step, ticks);
    }

    /// <summary>Подписи шкалы Y для min..max (границы — первая/последняя метка).</summary>
    public static IReadOnlyList<double> ComputeNiceTicks(double min, double max, int targetCount = 5) =>
        ComputeAxis(min, max, targetCount).Ticks;

    private static double NiceStep(double raw)
    {
        if (!(raw > 0) || double.IsInfinity(raw)) return 1;
        var exp = Math.Floor(Math.Log10(raw));
        var pow = Math.Pow(10, exp);
        var frac = raw / pow;
        var mantissa = frac <= 1 + 1e-9 ? 1 : frac <= 2 + 1e-9 ? 2 : frac <= 2.5 + 1e-9 ? 2.5 : frac <= 5 + 1e-9 ? 5 : 10;
        return mantissa * pow;
    }

    private static double NextNiceStep(double step)
    {
        var exp = Math.Floor(Math.Log10(step) + 1e-9);
        var pow = Math.Pow(10, exp);
        var frac = step / pow;
        if (frac < 1.5) return 2 * pow;
        if (frac < 2.25) return 2.5 * pow;
        if (frac < 3.75) return 5 * pow;
        if (frac < 7.5) return 10 * pow;
        return 20 * pow;
    }

    private static double PrevNiceStep(double step)
    {
        var exp = Math.Floor(Math.Log10(step) + 1e-9);
        var pow = Math.Pow(10, exp);
        var frac = step / pow;
        if (frac <= 1 + 1e-6) return 0.5 * pow;
        if (frac <= 2 + 1e-6) return 1 * pow;
        if (frac <= 2.5 + 1e-6) return 2 * pow;
        if (frac <= 5 + 1e-6) return 2.5 * pow;
        if (frac <= 10 + 1e-6) return 5 * pow;
        return 10 * pow;
    }

    /// <summary>Подпись деления оси Y: разряды/дробная часть подбираются по шагу.</summary>
    public static string FormatAxisValue(double value, double step)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "";
        if (!(step > 0) || double.IsNaN(step) || double.IsInfinity(step)) step = Math.Abs(value) < 1 ? 0.001 : 1;
        if (Math.Abs(value) < step * 1e-9) value = 0;
        var abs = Math.Abs(value);
        if (abs >= 100000 || (abs >= 10000 && step >= 1000)) return value.ToString("N0", Ru);
        var decimals = 0;
        if (step < 0.999999)
        {
            var s = step;
            while (s < 0.999999 && decimals < 6) { s *= 10; decimals++; }
            while (decimals < 6 && Math.Abs(step * Math.Pow(10, decimals) - Math.Round(step * Math.Pow(10, decimals))) > 1e-6) decimals++;
        }
        else
        {
            var nearest = Math.Round(step);
            if (Math.Abs(step - nearest) > 1e-6)
            {
                var s = step;
                while (decimals < 4 && Math.Abs(s - Math.Round(s)) > 1e-6) { s *= 10; decimals++; }
            }
        }
        return value.ToString(decimals == 0 ? "N0" : "N" + decimals, Ru);
    }

    /// <summary>Равномерные «круглые» отметки времени внутри [from, to] (сетка от местной полуночи).</summary>
    public static IReadOnlyList<DateTime> ComputeTimeTicks(DateTime from, DateTime to, int targetCount = 6)
    {
        var ticks = new List<DateTime>();
        if (to <= from) return ticks;
        targetCount = Math.Clamp(targetCount, 2, 12);
        var rawMs = (to - from).TotalMilliseconds / targetCount;
        var candidates = new List<TimeSpan>();
        foreach (var s in new double[] { 1, 2, 5, 10, 15, 30 }) candidates.Add(TimeSpan.FromSeconds(s));
        foreach (var m in new double[] { 1, 2, 5, 10, 15, 30 }) candidates.Add(TimeSpan.FromMinutes(m));
        foreach (var h in new double[] { 1, 2, 3, 4, 6, 8, 12 }) candidates.Add(TimeSpan.FromHours(h));
        foreach (var d in new double[] { 1, 2, 7, 14, 30, 90, 180, 365 }) candidates.Add(TimeSpan.FromDays(d));
        var step = candidates[^1];
        foreach (var c in candidates)
        {
            if (c.TotalMilliseconds >= rawMs - 1e-6) { step = c; break; }
        }

        if (step < TimeSpan.FromDays(1))
        {
            var dayStart = from.Date;
            var stepMs = step.TotalMilliseconds;
            var offsetMs = (from - dayStart).TotalMilliseconds;
            var k = Math.Ceiling(offsetMs / stepMs - 1e-9);
            var first = dayStart.AddMilliseconds(k * stepMs);
            for (var t = first; t <= to && ticks.Count < 400; t = t.Add(step)) ticks.Add(t);
        }
        else
        {
            var stepDays = (int)Math.Round(step.TotalDays);
            if (stepDays < 1) stepDays = 1;
            var baseDate = new DateTime(2000, 1, 1);
            var days = (from.Date - baseDate).TotalDays;
            var k = (long)Math.Ceiling(days / stepDays - 1e-9);
            var first = baseDate.AddDays(k * stepDays);
            for (var t = first; t <= to && ticks.Count < 400; t = t.AddDays(stepDays)) ticks.Add(t);
        }
        return ticks;
    }

    /// <summary>Подпись отметки времени по диапазону: HH:mm / dd.MM HH:mm (и секунды при мелком шаге).</summary>
    public static string FormatTimeTick(DateTime time, DateTime viewFrom, DateTime viewTo, TimeSpan step)
    {
        if (step >= TimeSpan.FromDays(1)) return time.ToString("dd.MM", Ru);
        var sameDay = viewFrom.Date == viewTo.Date;
        if (sameDay)
            return step > TimeSpan.Zero && step < TimeSpan.FromMinutes(1)
                ? time.ToString("HH:mm:ss", Ru)
                : time.ToString("HH:mm", Ru);
        return time.ToString("dd.MM HH:mm", Ru);
    }

    /// <summary>
    /// Определить сбросы сумматора по ряду: только для <see cref="TagKind.Totalizer"/>
    /// (запас/уровень не считаем), когда предыдущее значение &gt; 0 и следующее меньше половины предыдущего.
    /// </summary>
    public static IReadOnlyList<TrendResetMarker> DetectResets(TrendSeriesData series)
    {
        var result = new List<TrendResetMarker>();
        if (series is null) return result;
        var kind = series.Kind != TagKind.Unknown ? series.Kind : TagSemantics.Infer(series.Tag);
        if (kind != TagKind.Totalizer) return result;
        var prevTime = default(DateTime);
        var prevValue = 0.0;
        var hasPrev = false;
        foreach (var p in series.Points)
        {
            if (p.Value is not { } v || double.IsNaN(v) || double.IsInfinity(v)) continue;
            if (hasPrev && prevValue > 0.05 && v < prevValue * 0.5)
                result.Add(new TrendResetMarker(series.Tag, p.RequestedAt, prevValue, v));
            prevTime = p.RequestedAt;
            prevValue = v;
            hasPrev = true;
        }
        _ = prevTime;
        return result;
    }

    /// <summary>Человекочитаемая пометка к значению в точке курсора (фактическое время, устаревание, сброс).</summary>
    public static string DescribeNote(TrendCursorValue value)
    {
        var parts = new List<string>();
        if (!value.Loaded) parts.Add("не загружено");
        else if (!value.HasValue && !string.IsNullOrWhiteSpace(value.Error)) parts.Add("ошибка чтения");
        if (value.HasValue && value.ActualTime is { } actual &&
            (actual - value.RequestedAt).Duration() > TimeSpan.FromSeconds(1))
        {
            var sameDate = actual.Date == value.RequestedAt.Date;
            var fmt = sameDate ? "HH:mm:ss" : "dd.MM HH:mm:ss";
            var note = "факт. " + actual.ToString(fmt, Ru);
            if (value.IsStale) note += " · устар.";
            parts.Add(note);
        }
        if (value.IsReset) parts.Add("▲ сброс");
        return string.Join(" · ", parts);
    }

    /// <summary>Полный текст значения для readout: «5 120,000» или «нет данных».</summary>
    public static string FormatValue(double? value) => value is { } v ? Num.Mass(v) : "нет данных";

    private static string FormatCursorTime(DateTime time, DateTime viewFrom, DateTime viewTo)
    {
        if (viewFrom.Date == viewTo.Date) return time.ToString("HH:mm:ss", Ru);
        if (viewFrom.Year == viewTo.Year) return time.ToString("dd.MM HH:mm:ss", Ru);
        return time.ToString("dd.MM.yy HH:mm:ss", Ru);
    }

    // ------------------------------------------------------------------ геометрия

    private static Rect CombinedPlotRect(double w, double h, bool hasLeft, bool hasRight)
    {
        var left = hasLeft ? 68 : 16;
        var right = hasRight ? 68 : 16;
        return new Rect(left, CombinedTop, Math.Max(10, w - left - right), Math.Max(10, h - CombinedTop - CombinedBottom));
    }

    private static Rect PanelPlotRect(double w, int index) =>
        new(PanelLeftGutter, PanelTop + index * PanelStep + PanelHeaderHeight, Math.Max(10, w - PanelLeftGutter - PanelRightMargin), PanelPlotHeight);

    private List<HoverPlot> GetHoverPlots()
    {
        var result = new List<HoverPlot>();
        var w = Bounds.Width;
        var h = Bounds.Height;
        var visible = _series.Where(s => s.Visible).ToList();
        if (visible.Count == 0 || w < 100 || h < 80 || !visible.Any(s => s.HasValues)) return result;
        if (_mode == TrendChartMode.Combined)
        {
            var hasLeft = visible.Any(s => s.HasValues && s.Axis == TrendAxis.Left);
            var hasRight = visible.Any(s => s.HasValues && s.Axis == TrendAxis.Right);
            var plot = CombinedPlotRect(w, h, hasLeft, hasRight);
            if (plot.Width >= 20 && plot.Height >= 20) result.Add(new HoverPlot(plot, null));
        }
        else
        {
            for (var i = 0; i < visible.Count; i++)
            {
                var plot = PanelPlotRect(w, i);
                if (plot.Width >= 20 && plot.Height >= 20) result.Add(new HoverPlot(plot, visible[i]));
            }
        }
        return result;
    }

    private static HoverPlot? FindPlot(List<HoverPlot> plots, Point pos)
    {
        foreach (var p in plots)
            if (p.Rect.Contains(pos)) return p;
        return null;
    }

    private DateTime XToTime(double x, Rect plot)
    {
        var frac = plot.Width <= 0 ? 0 : Math.Clamp((x - plot.X) / plot.Width, 0, 1);
        var ticks = (_viewTo - _viewFrom).Ticks;
        var offset = (long)Math.Round(ticks * frac);
        offset = Math.Clamp(offset, 0, Math.Max(0, ticks));
        return _viewFrom.AddTicks(offset);
    }

    private double TimeToX(DateTime time, Rect plot)
    {
        var span = (_viewTo - _viewFrom).TotalSeconds;
        if (span <= 0) return plot.X;
        return plot.X + (time - _viewFrom).TotalSeconds / span * plot.Width;
    }

    private static double YFor(double value, AxisScale axis, Rect plot)
    {
        var span = axis.Max - axis.Min;
        if (span <= 0) return plot.Y + plot.Height / 2;
        return plot.Bottom - (value - axis.Min) / span * plot.Height;
    }

    private static AxisScale AxisFor(TrendSeriesData s, AxisScale? left, AxisScale? right)
    {
        if (s.Axis == TrendAxis.Right && right is { } r) return r;
        if (left is { } l) return l;
        if (right is { } rr) return rr;
        return ComputeAxis(0, 1, 4);
    }

    private (int Start, int End) ViewRange(IReadOnlyList<PiPoint> pts, DateTime from, DateTime to)
    {
        if (pts.Count == 0) return (0, -1);
        var start = 0;
        while (start < pts.Count && pts[start].RequestedAt < from) start++;
        var end = pts.Count - 1;
        while (end >= 0 && pts[end].RequestedAt > to) end--;
        start = Math.Max(0, start - 1);
        end = Math.Min(pts.Count - 1, end + 1);
        if (start > pts.Count - 1) start = pts.Count - 1;
        if (end < 0) end = 0;
        if (start > end) return (start, start);
        return (start, end);
    }

    private List<double> ValuesInView(TrendSeriesData s)
    {
        var values = new List<double>();
        var pts = s.Points;
        if (pts.Count == 0) return values;
        PiPoint? before = null;
        PiPoint? after = null;
        foreach (var p in pts)
        {
            if (p.Value is not { } v || double.IsNaN(v) || double.IsInfinity(v)) continue;
            if (p.RequestedAt < _viewFrom) { before = p; continue; }
            if (p.RequestedAt > _viewTo) { if (after is null) after = p; continue; }
            values.Add(v);
        }
        if (before is { Value: { } bv } && values.Count > 0) values.Add(bv);
        if (after is { Value: { } av } && values.Count > 0) values.Add(av);
        if (values.Count == 0)
        {
            if (before is { Value: { } b2 }) values.Add(b2);
            if (after is { Value: { } a2 }) values.Add(a2);
        }
        return values;
    }

    private List<double> ValuesInView(IEnumerable<TrendSeriesData> series)
    {
        var values = new List<double>();
        foreach (var s in series) values.AddRange(ValuesInView(s));
        return values;
    }

    private void ClampView()
    {
        var fullTicks = (_fullTo - _fullFrom).Ticks;
        if (fullTicks <= 0) { _viewFrom = _fullFrom; _viewTo = _fullTo; return; }
        var span = (_viewTo - _viewFrom).Ticks;
        if (span <= 0 || span > fullTicks) { _viewFrom = _fullFrom; _viewTo = _fullTo; return; }
        if (_viewFrom < _fullFrom) { _viewFrom = _fullFrom; _viewTo = _fullFrom.AddTicks(span); }
        if (_viewTo > _fullTo) { _viewTo = _fullTo; _viewFrom = _fullTo.AddTicks(-span); }
    }

    private void RecomputeResets()
    {
        if (_resetsOverride is not null)
        {
            _resets = _resetsOverride.ToList();
            return;
        }
        var list = new List<TrendResetMarker>();
        foreach (var s in _series)
        {
            if (!s.Visible) continue;
            list.AddRange(DetectResets(s));
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        _resets = list;
    }

    // ------------------------------------------------------------------ курсор/readout

    private void UpdateCursor()
    {
        TrendCursorReadout? next = null;
        if (_hover is { } hp && !_draggingZoom && !_panning)
        {
            var plots = GetHoverPlots();
            var hit = FindPlot(plots, hp);
            if (hit is { } plot && plot.Rect.Width > 0)
            {
                var visible = _series.Where(s => s.Visible).ToList();
                var loaded = visible.Where(s => s.HasValues).ToList();
                if (loaded.Count > 0)
                {
                    var t = XToTime(hp.X, plot.Rect);
                    var bestTime = default(DateTime);
                    var bestDiff = long.MaxValue;
                    foreach (var s in loaded)
                    {
                        foreach (var p in s.Points)
                        {
                            if (!p.Value.HasValue) continue;
                            var diff = Math.Abs((p.RequestedAt - t).Ticks);
                            if (diff < bestDiff || (diff == bestDiff && p.RequestedAt < bestTime))
                            {
                                bestDiff = diff;
                                bestTime = p.RequestedAt;
                            }
                        }
                    }
                    if (bestDiff != long.MaxValue)
                    {
                        var values = new List<TrendCursorValue>(visible.Count);
                        foreach (var s in visible)
                        {
                            PiPoint? match = null;
                            if (s.Points.Count > 0)
                            {
                                for (var i = s.Points.Count - 1; i >= 0; i--)
                                {
                                    if (s.Points[i].RequestedAt <= bestTime)
                                    {
                                        match = s.Points[i];
                                        break;
                                    }
                                }
                            }
                            var hasValue = match is { Value: not null } && double.IsFinite(match.Value.Value);
                            var requested = match?.RequestedAt ?? bestTime;
                            DateTime? actual = match?.Timestamp;
                            var isReset = match is not null &&
                                          _resets.Any(r => r.Tag.Equals(s.Tag, StringComparison.OrdinalIgnoreCase) && r.Time == match.RequestedAt);
                            var isStale = hasValue && actual.HasValue && requested - actual.Value > _staleAfter;
                            values.Add(new TrendCursorValue(
                                s.Tag,
                                s.Color,
                                hasValue ? match!.Value : null,
                                s.Loaded,
                                requested,
                                actual,
                                isStale,
                                isReset,
                                s.Error));
                        }
                        next = new TrendCursorReadout(bestTime, values);
                    }
                }
            }
        }

        var changed = !ReadoutEquals(_readout, next);
        _readout = next;
        _cursorTime = next?.Time;
        if (changed) CursorChanged?.Invoke(next);
    }

    private static bool ReadoutEquals(TrendCursorReadout? a, TrendCursorReadout? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Time != b.Time || a.Values.Count != b.Values.Count) return false;
        for (var i = 0; i < a.Values.Count; i++)
        {
            var x = a.Values[i];
            var y = b.Values[i];
            if (!string.Equals(x.Tag, y.Tag, StringComparison.OrdinalIgnoreCase) ||
                x.Value != y.Value ||
                x.Loaded != y.Loaded ||
                x.RequestedAt != y.RequestedAt ||
                x.ActualTime != y.ActualTime ||
                x.IsStale != y.IsStale ||
                x.IsReset != y.IsReset ||
                !string.Equals(x.Error, y.Error, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private void ClearCursor()
    {
        _hover = null;
        if (_readout is not null || _cursorTime is not null)
        {
            _readout = null;
            _cursorTime = null;
            CursorChanged?.Invoke(null);
        }
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ отрисовка

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 20 || h < 20) return;
        context.FillRectangle(WhiteBrush, new Rect(0, 0, w, h));
        if (_mode == TrendChartMode.Combined) RenderCombined(context, w, h);
        else RenderPanels(context, w, h);
    }

    private void DrawEmptyState(DrawingContext ctx, double w, double h, string? hint)
    {
        var well = new Rect(14, 12, Math.Max(10, w - 28), Math.Max(10, h - 24));
        ctx.DrawRectangle(PlotBgBrush, new Pen(new SolidColorBrush(Color.Parse("#E7EDF2")), 1), well, 8, 8);
        var text = string.IsNullOrWhiteSpace(hint)
            ? "Нет данных для графика.\nВключите теги в списке слева и нажмите «Читать из PI»."
            : hint!;
        var lines = text.Replace("\r", "").Split('\n');
        var fonts = new List<(FormattedText Text, double Gap)>();
        double totalHeight = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var first = i == 0;
            var ft = MakeText(lines[i], first ? 12.5 : 11, first ? SoftColor : MutedColor, first ? UiSemiBold : UiRegular);
            fonts.Add((ft, first ? 5 : 3));
            totalHeight += ft.Height + (first ? 5 : 3);
        }
        var y = Math.Max(well.Y + 8, well.Y + (well.Height - totalHeight) / 2);
        foreach (var (ft, gap) in fonts)
        {
            ctx.DrawText(ft, new Point(Math.Max(well.X + 8, well.X + (well.Width - ft.Width) / 2), y));
            y += ft.Height + gap;
        }
    }

    private void DrawPlotWell(DrawingContext ctx, Rect plot)
    {
        ctx.DrawRectangle(PlotBgBrush, null, plot, 6, 6);
    }

    private double XFor(DateTime time, Rect plot) => TimeToX(time, plot);

    private void DrawTimeGrid(DrawingContext ctx, Rect plot, IReadOnlyList<DateTime> ticks)
    {
        foreach (var t in ticks)
        {
            var x = TimeToX(t, plot);
            if (x < plot.X - 0.5 || x > plot.Right + 0.5) continue;
            ctx.DrawLine(TimeGridPen, new Point(x, plot.Y), new Point(x, plot.Bottom));
        }
    }

    private void DrawOperationWindowFill(DrawingContext ctx, Rect plot)
    {
        if (_opStart is not { } start || _opEnd is not { } end || end <= start) return;
        var from = start < _viewFrom ? _viewFrom : start;
        var to = end > _viewTo ? _viewTo : end;
        if (to <= from) return;
        var x1 = Math.Clamp(TimeToX(from, plot), plot.X, plot.Right);
        var x2 = Math.Clamp(TimeToX(to, plot), plot.X, plot.Right);
        if (x2 - x1 <= 0.2) return;
        using (ctx.PushClip(new RoundedRect(plot, 6)))
            ctx.FillRectangle(WindowFill, new Rect(x1, plot.Y, x2 - x1, plot.Height));
    }

    private void DrawOperationWindowLines(DrawingContext ctx, Rect plot)
    {
        if (_opStart is not { } start || _opEnd is not { } end || end <= start) return;
        if (start >= _viewFrom && start <= _viewTo)
        {
            var x = TimeToX(start, plot);
            ctx.DrawLine(WindowLinePen, new Point(x, plot.Y), new Point(x, plot.Bottom));
        }
        if (end >= _viewFrom && end <= _viewTo)
        {
            var x = TimeToX(end, plot);
            ctx.DrawLine(WindowLinePen, new Point(x, plot.Y), new Point(x, plot.Bottom));
        }
    }

    private void DrawOperationLabels(DrawingContext ctx, Rect plot)
    {
        if (_opStart is not { } start || _opEnd is not { } end || end <= start) return;
        if (plot.Width < 120) return;
        var startVisible = start >= _viewFrom && start <= _viewTo;
        var endVisible = end >= _viewFrom && end <= _viewTo;
        if (!startVisible && !endVisible) return;
        var labels = new List<(FormattedText Text, double X, int Row)>();
        var row2 = false;
        if (startVisible)
        {
            var ft = MakeText(_opStartLabel, 10, AccentDarkColor, UiSemiBold);
            var x = TimeToX(start, plot) + 6;
            x = Math.Clamp(x, plot.X + 4, plot.Right - ft.Width - 10);
            labels.Add((ft, x, 0));
        }
        if (endVisible)
        {
            var ft = MakeText(_opEndLabel, 10, AccentDarkColor, UiSemiBold);
            var x = TimeToX(end, plot) - ft.Width - 10;
            x = Math.Clamp(x, plot.X + 4, plot.Right - ft.Width - 10);
            if (startVisible && labels.Count > 0)
            {
                var first = labels[0];
                if (x < first.X + first.Text.Width + 18) row2 = true;
            }
            labels.Add((ft, x, row2 ? 1 : 0));
        }
        foreach (var (ft, x, row) in labels)
        {
            var y = plot.Y + 6 + row * 21;
            var pill = new Rect(x - 5, y - 1, ft.Width + 10, ft.Height + 3);
            ctx.DrawRectangle(AccentSoftBrush, WindowLabelBorderPen, pill, 5, 5);
            ctx.DrawText(ft, new Point(x, y));
        }
    }

    private void DrawSeriesArea(DrawingContext ctx, TrendSeriesData s, Rect plot, AxisScale axis, double w, double h)
    {
        _ = w;
        _ = h;
        var (start, end) = ViewRange(s.Points, _viewFrom, _viewTo);
        if (start < 0 || end < start || end - start < 1) return;
        for (var i = start; i <= end; i++)
            if (!s.Points[i].Value.HasValue) return;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            var first = s.Points[start];
            g.BeginFigure(new Point(TimeToX(first.RequestedAt, plot), YFor(first.Value!.Value, axis, plot)), true);
            for (var i = start + 1; i <= end; i++)
            {
                var p = s.Points[i];
                g.LineTo(new Point(TimeToX(p.RequestedAt, plot), YFor(p.Value!.Value, axis, plot)));
            }
            var last = s.Points[end];
            var firstX = TimeToX(first.RequestedAt, plot);
            var lastX = TimeToX(last.RequestedAt, plot);
            g.LineTo(new Point(lastX, plot.Bottom));
            g.LineTo(new Point(firstX, plot.Bottom));
            g.EndFigure(true);
        }
        var alpha = Color.FromArgb(0x1C, s.Color.R, s.Color.G, s.Color.B);
        ctx.DrawGeometry(BrushOf(alpha), null, geo);
    }

    private void DrawSeriesLine(DrawingContext ctx, TrendSeriesData s, Rect plot, AxisScale axis, bool emphasize)
    {
        var (start, end) = ViewRange(s.Points, _viewFrom, _viewTo);
        if (start < 0 || end < start) return;
        var geo = new StreamGeometry();
        var ctxGeo = geo.Open();
        var open = false;
        var valid = 0;
        try
        {
            for (var i = start; i <= end; i++)
            {
                var p = s.Points[i];
                if (p.Value is not { } v)
                {
                    if (open) { ctxGeo.EndFigure(false); open = false; }
                    continue;
                }
                valid++;
                var pt = new Point(TimeToX(p.RequestedAt, plot), YFor(v, axis, plot));
                if (!open)
                {
                    ctxGeo.BeginFigure(pt, false);
                    open = true;
                }
                else
                {
                    ctxGeo.LineTo(pt);
                }
            }
            if (open) ctxGeo.EndFigure(false);
        }
        finally
        {
            ctxGeo.Dispose();
        }
        var pen = new Pen(BrushOf(s.Color), emphasize ? 2.3 : 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        ctx.DrawGeometry(null, pen, geo);
        if (valid == 1)
        {
            foreach (var p in s.Points)
            {
                if (p.Value is not { } v || p.RequestedAt < _viewFrom || p.RequestedAt > _viewTo) continue;
                ctx.DrawEllipse(BrushOf(s.Color), null, new Point(TimeToX(p.RequestedAt, plot), YFor(v, axis, plot)), 2.8, 2.8);
            }
        }
    }

    private static void DrawResetTriangle(DrawingContext ctx, double x, double baseY)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(x, baseY - 10), true);
            g.LineTo(new Point(x - 5.5, baseY));
            g.LineTo(new Point(x + 5.5, baseY));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(AmberBrush, ResetOutlinePen, geo);
    }

    private static void DrawCursorDot(DrawingContext ctx, double x, double y, Color color)
    {
        ctx.DrawEllipse(BrushOf(color), WhiteOutlinePen, new Point(x, y), 4.2, 4.2);
    }

    private void DrawYAxis(DrawingContext ctx, Rect plot, AxisScale? axis, bool left)
    {
        if (axis is not { } a) return;
        foreach (var tick in a.Ticks)
        {
            var y = YFor(tick, a, plot);
            if (y < plot.Y - 1 || y > plot.Bottom + 1) continue;
            var label = FormatAxisValue(tick, a.Step);
            var ft = MakeText(label, 10.5, TickColor);
            var x = left ? plot.X - 9 - ft.Width : plot.Right + 9;
            var ty = Math.Clamp(y - ft.Height / 2, 1, Bounds.Height - ft.Height - 1);
            ctx.DrawText(ft, new Point(x, ty));
            ctx.DrawLine(TickPen, new Point(left ? plot.X - 4 : plot.Right, y), new Point(left ? plot.X : plot.Right + 4, y));
        }
        var xAxis = left ? plot.X : plot.Right;
        ctx.DrawLine(AxisPen, new Point(xAxis, plot.Y), new Point(xAxis, plot.Bottom));
    }

    private void DrawXAxis(DrawingContext ctx, Rect plot, IReadOnlyList<DateTime> ticks, TimeSpan step, double w)
    {
        ctx.DrawLine(AxisPen, new Point(plot.X, plot.Bottom), new Point(plot.Right, plot.Bottom));
        foreach (var t in ticks)
        {
            var x = TimeToX(t, plot);
            if (x < plot.X - 0.5 || x > plot.Right + 0.5) continue;
            ctx.DrawLine(TickPen, new Point(x, plot.Bottom), new Point(x, plot.Bottom + 4));
            var ft = MakeText(FormatTimeTick(t, _viewFrom, _viewTo, step), 10, TickColor);
            var tx = Math.Clamp(x - ft.Width / 2, 2, Math.Max(2, w - ft.Width - 2));
            ctx.DrawText(ft, new Point(tx, plot.Bottom + 8));
        }
    }

    private void DrawAxisUnits(DrawingContext ctx, Rect plot, AxisScale? left, AxisScale? right)
    {
        if (left is not null)
        {
            var ft = MakeText("т", 10, MutedColor);
            ctx.DrawText(ft, new Point(plot.X - 9 - ft.Width, 4));
        }
        if (right is not null)
        {
            var ft = MakeText("т", 10, MutedColor);
            ctx.DrawText(ft, new Point(plot.Right + 9, 4));
        }
    }

    private void RenderCombined(DrawingContext ctx, double w, double h)
    {
        var visible = _series.Where(s => s.Visible).ToList();
        var plottable = visible.Where(s => s.HasValues).ToList();
        if (plottable.Count == 0)
        {
            DrawEmptyState(ctx, w, h, _emptyHint);
            return;
        }

        var hasLeft = plottable.Any(s => s.Axis == TrendAxis.Left);
        var hasRight = plottable.Any(s => s.Axis == TrendAxis.Right);
        var plot = CombinedPlotRect(w, h, hasLeft, hasRight);
        if (plot.Width < 30 || plot.Height < 30) { DrawEmptyState(ctx, w, h, _emptyHint); return; }

        var leftValues = hasLeft ? ValuesInView(plottable.Where(s => s.Axis == TrendAxis.Left)) : new List<double>();
        var rightValues = hasRight ? ValuesInView(plottable.Where(s => s.Axis == TrendAxis.Right)) : new List<double>();
        var leftAxis = hasLeft && leftValues.Count > 0 ? ComputeAxis(leftValues.Min(), leftValues.Max(), 6) : (AxisScale?)null;
        var rightAxis = hasRight && rightValues.Count > 0 ? ComputeAxis(rightValues.Min(), rightValues.Max(), 6) : (AxisScale?)null;
        if (leftAxis is null && rightAxis is null) { DrawEmptyState(ctx, w, h, _emptyHint); return; }

        var timeTarget = Math.Clamp((int)(plot.Width / 115), 4, 6);
        var xTicks = ComputeTimeTicks(_viewFrom, _viewTo, timeTarget);
        var xStep = xTicks.Count >= 2 ? xTicks[1] - xTicks[0] : TimeSpan.Zero;

        DrawPlotWell(ctx, plot);
        DrawOperationWindowFill(ctx, plot);
        DrawTimeGrid(ctx, plot, xTicks);
        var gridAxis = leftAxis ?? rightAxis!.Value;
        foreach (var tick in gridAxis.Ticks)
        {
            var y = YFor(tick, gridAxis, plot);
            if (y < plot.Y - 0.5 || y > plot.Bottom + 0.5) continue;
            ctx.DrawLine(GridPen, new Point(plot.X, y), new Point(plot.Right, y));
        }
        DrawOperationWindowLines(ctx, plot);

        using (ctx.PushClip(plot))
        {
            if (plottable.Count == 1)
            {
                var only = plottable[0];
                var axis = AxisFor(only, leftAxis, rightAxis);
                DrawSeriesArea(ctx, only, plot, axis, w, h);
            }
            foreach (var s in plottable)
            {
                var axis = AxisFor(s, leftAxis, rightAxis);
                DrawSeriesLine(ctx, s, plot, axis, plottable.Count == 1);
            }

            foreach (var m in _resets)
            {
                if (!plottable.Any(s => s.Tag.Equals(m.Tag, StringComparison.OrdinalIgnoreCase))) continue;
                var x = TimeToX(m.Time, plot);
                if (x < plot.X - 8 || x > plot.Right + 8) continue;
                DrawResetTriangle(ctx, x, plot.Bottom - 5);
            }

            if (_readout is not null)
            {
                var cx = TimeToX(_readout.Time, plot);
                if (cx >= plot.X - 0.5 && cx <= plot.Right + 0.5)
                {
                    ctx.DrawLine(CursorPen, new Point(cx, plot.Y), new Point(cx, plot.Bottom));
                    foreach (var v in _readout.Values)
                    {
                        if (v.Value is not { } val) continue;
                        var s = plottable.FirstOrDefault(x => x.Tag.Equals(v.Tag, StringComparison.OrdinalIgnoreCase));
                        if (s is null) continue;
                        var axis = AxisFor(s, leftAxis, rightAxis);
                        var y = YFor(val, axis, plot);
                        if (y < plot.Y - 1 || y > plot.Bottom + 1) continue;
                        DrawCursorDot(ctx, cx, y, v.Color);
                    }
                }
            }
        }

        DrawYAxis(ctx, plot, leftAxis, true);
        DrawYAxis(ctx, plot, rightAxis, false);
        DrawXAxis(ctx, plot, xTicks, xStep, w);
        DrawAxisUnits(ctx, plot, leftAxis, rightAxis);
        DrawOperationLabels(ctx, plot);

        var hovered = FindHoveredReset();
        if (hovered is { } hm)
            DrawResetCard(ctx, hm, plot, TimeToX(hm.Time, plot));
        else if (_readout is not null)
            DrawCursorCard(ctx, plot, _readout, TimeToX(_readout.Time, plot));

        if (_draggingZoom) DrawSelection(ctx, plot);
    }

    private void RenderPanels(DrawingContext ctx, double w, double h)
    {
        var visible = _series.Where(s => s.Visible).ToList();
        if (visible.Count == 0) { DrawEmptyState(ctx, w, h, _emptyHint); return; }

        var timeTarget = Math.Clamp((int)((w - PanelLeftGutter - PanelRightMargin) / 125), 4, 6);
        var xTicks = ComputeTimeTicks(_viewFrom, _viewTo, timeTarget);
        var xStep = xTicks.Count >= 2 ? xTicks[1] - xTicks[0] : TimeSpan.Zero;
        var hoveredReset = FindHoveredReset();

        for (var i = 0; i < visible.Count; i++)
        {
            var s = visible[i];
            var panelTop = PanelTop + i * PanelStep;
            var plot = PanelPlotRect(w, i);
            var headY = panelTop + 2;

            // ----- заголовок панели: цвет, имя тега, значение в точке курсора
            TrendCursorValue? cursorValue = null;
            if (_readout is not null)
            {
                foreach (var v in _readout.Values)
                    if (v.Tag.Equals(s.Tag, StringComparison.OrdinalIgnoreCase)) { cursorValue = v; break; }
            }
            var valueText = "";
            var valueColor = InkColor;
            var noteText = "";
            if (_readout is not null && cursorValue is { } cv)
            {
                if (cv.Value is { } vv) { valueText = Num.Mass(vv) + " т"; valueColor = InkColor; }
                else { valueText = "нет данных"; valueColor = MutedColor; }
                noteText = DescribeNote(cv);
            }
            var valueRight = w - PanelRightMargin;
            var nameRight = valueRight;
            if (_readout is not null)
            {
                var vt = MakeText(valueText, 11.5, valueColor, UiSemiBold);
                var vx = valueRight - vt.Width;
                ctx.DrawText(vt, new Point(vx, headY + 1));
                nameRight = vx - 8;
                if (noteText.Length > 0)
                {
                    var noteColor = noteText.Contains("устар.", StringComparison.Ordinal) ? DangerColor : AmberTextColor;
                    var nt = MakeText(noteText, 9.5, noteColor, UiSemiBold);
                    var nx = nameRight - nt.Width;
                    ctx.DrawText(nt, new Point(nx, headY + 3));
                    nameRight = nx - 8;
                }
            }
            else
            {
                var ut = MakeText("т", 10, MutedColor);
                ctx.DrawText(ut, new Point(valueRight - ut.Width, headY + 3));
                nameRight = valueRight - ut.Width - 8;
            }
            ctx.DrawEllipse(BrushOf(s.Color), null, new Point(16, panelTop + 11), 4.2, 4.2);
            const double nameX = 27;
            var maxNameWidth = Math.Max(20, nameRight - nameX);
            var nameFt = MakeTrimmed(s.Tag, 11.5, InkColor, maxNameWidth, MonoSemiBold);
            ctx.DrawText(nameFt, new Point(nameX, headY + 1));

            // ----- поле графика
            DrawPlotWell(ctx, plot);
            DrawOperationWindowFill(ctx, plot);
            var values = ValuesInView(s);
            AxisScale? axis = values.Count > 0 ? ComputeAxis(values.Min(), values.Max(), 4) : (AxisScale?)null;

            DrawTimeGrid(ctx, plot, xTicks);
            if (axis is { } ax)
            {
                foreach (var tick in ax.Ticks)
                {
                    var y = YFor(tick, ax, plot);
                    if (y < plot.Y - 0.5 || y > plot.Bottom + 0.5) continue;
                    ctx.DrawLine(GridPen, new Point(plot.X, y), new Point(plot.Right, y));
                }
            }
            DrawOperationWindowLines(ctx, plot);

            using (ctx.PushClip(plot))
            {
                if (axis is { } axDraw)
                {
                    DrawSeriesArea(ctx, s, plot, axDraw, w, h);
                    DrawSeriesLine(ctx, s, plot, axDraw, false);
                }
                foreach (var m in _resets)
                {
                    if (!m.Tag.Equals(s.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                    var x = TimeToX(m.Time, plot);
                    if (x < plot.X - 8 || x > plot.Right + 8) continue;
                    DrawResetTriangle(ctx, x, plot.Bottom - 5);
                }
                if (_readout is not null)
                {
                    var cx = TimeToX(_readout.Time, plot);
                    if (cx >= plot.X - 0.5 && cx <= plot.Right + 0.5)
                    {
                        ctx.DrawLine(CursorPen, new Point(cx, plot.Y), new Point(cx, plot.Bottom));
                        if (axis is { } a2 && cursorValue is { Value: { } cvv })
                        {
                            var y = YFor(cvv, a2, plot);
                            if (y >= plot.Y - 1 && y <= plot.Bottom + 1) DrawCursorDot(ctx, cx, y, s.Color);
                        }
                    }
                }
            }

            DrawYAxis(ctx, plot, axis, true);
            DrawXAxis(ctx, plot, xTicks, xStep, w);
            if (i == 0) DrawOperationLabels(ctx, plot);
            if (axis is null) DrawPanelMessage(ctx, plot, s);

            if (hoveredReset is { } hm && hm.Tag.Equals(s.Tag, StringComparison.OrdinalIgnoreCase) &&
                _hover is { } hp && plot.Contains(hp))
            {
                DrawResetCard(ctx, hm, plot, TimeToX(hm.Time, plot));
            }

            if (_draggingZoom) DrawSelection(ctx, plot);
        }
    }

    private void DrawPanelMessage(DrawingContext ctx, Rect plot, TrendSeriesData s)
    {
        string title;
        string? sub = null;
        if (!string.IsNullOrWhiteSpace(s.Error))
        {
            title = "Ошибка чтения из PI";
            sub = s.Error;
        }
        else if (!s.Loaded)
        {
            title = "Значения не загружены";
            sub = "Нажмите «Читать из PI» в панели слева";
        }
        else
        {
            title = "Нет значений за выбранный период";
            sub = "Проверьте тег или сбросьте масштаб";
        }
        using (ctx.PushClip(plot))
        {
            var ft = MakeTrimmed(title, 11.5, SoftColor, plot.Width - 24, UiSemiBold);
            var y = plot.Y + plot.Height / 2 - ft.Height - 2;
            ctx.DrawText(ft, new Point(plot.X + (plot.Width - ft.Width) / 2, y));
            if (sub is not null)
            {
                var st = MakeTrimmed(sub, 10, MutedColor, plot.Width - 24, UiRegular);
                ctx.DrawText(st, new Point(plot.X + (plot.Width - st.Width) / 2, y + ft.Height + 3));
            }
        }
    }

    private void DrawSelection(DrawingContext ctx, Rect plot)
    {
        if (_dragStart.X == _dragCurrent.X) return;
        var x1 = Math.Clamp(Math.Min(_dragStart.X, _dragCurrent.X), plot.X, plot.Right);
        var x2 = Math.Clamp(Math.Max(_dragStart.X, _dragCurrent.X), plot.X, plot.Right);
        if (x2 - x1 <= 0.5) return;
        using (ctx.PushClip(new RoundedRect(plot, 6)))
        {
            var rect = new Rect(x1, plot.Y, x2 - x1, plot.Height);
            ctx.FillRectangle(SelectionFill, rect);
            ctx.DrawLine(SelectionPen, new Point(x1, plot.Y), new Point(x1, plot.Bottom));
            ctx.DrawLine(SelectionPen, new Point(x2, plot.Y), new Point(x2, plot.Bottom));
        }
    }

    // ------------------------------------------------------------------ всплывающие карточки

    private void DrawCardFrame(DrawingContext ctx, Rect rect)
    {
        var shadow = new Rect(rect.X + 1, rect.Y + 2.5, rect.Width, rect.Height);
        ctx.DrawRectangle(ShadowBrush, null, shadow, 9, 9);
        ctx.DrawRectangle(WhiteBrush, new Pen(CardBorderBrush, 1), rect, 9, 9);
    }

    private void DrawCursorCard(DrawingContext ctx, Rect plot, TrendCursorReadout readout, double cursorX)
    {
        const int maxRows = 10;
        const double padX = 11;
        const double swatch = 8;
        const double swatchGap = 7;
        const double colGap = 12;
        var rows = new List<(string Name, string Value, Color ValueColor, string Note, Color NoteColor, Color Swatch)>();
        TrendCursorValue? firstMissing = null;
        foreach (var v in readout.Values)
        {
            if (rows.Count >= maxRows) break;
            if (!v.HasValue && firstMissing is null) firstMissing = v;
            var note = DescribeNote(v);
            var noteColor = note.Contains("устар.", StringComparison.Ordinal) ? DangerColor
                : note.Length > 0 && v.IsReset ? AmberTextColor
                : note.Length > 0 ? MutedColor
                : InkColor;
            if (v.IsReset && note.Contains("устар.", StringComparison.Ordinal)) noteColor = DangerColor;
            rows.Add((
                ShortTag(v.Tag, 32),
                FormatValue(v.Value),
                v.HasValue ? InkColor : MutedColor,
                note,
                noteColor,
                v.Color));
        }
        var more = readout.Values.Count - rows.Count;
        var headerTime = MakeText(FormatCursorTime(readout.Time, _viewFrom, _viewTo), 11.5, InkColor, UiSemiBold);
        var headerLabel = MakeText("Курсор", 9.5, MutedColor, UiSemiBold);
        var r = new List<(FormattedText Name, FormattedText Value, FormattedText? Note, Color Swatch)>();
        double nameMax = 0, valueMax = 0, noteMax = 0;
        var noteGap = 9.0;
        foreach (var row in rows)
        {
            var nm = MakeText(row.Name, 10.5, row.ValueColor == MutedColor && row.Note.Length == 0 ? MutedColor : SoftColor, MonoRegular);
            var vl = MakeText(row.Value, 11.5, row.ValueColor, UiSemiBold);
            FormattedText? nt = row.Note.Length > 0 ? MakeText(row.Note, 9.5, row.NoteColor, UiSemiBold) : null;
            nameMax = Math.Max(nameMax, nm.Width);
            valueMax = Math.Max(valueMax, vl.Width);
            if (nt is not null) noteMax = Math.Max(noteMax, nt.Width);
            r.Add((nm, vl, nt, row.Swatch));
        }
        nameMax = Math.Min(nameMax, 190);
        valueMax = Math.Max(valueMax, 58);
        var hasNotes = noteMax > 0;
        var rowWidth = swatch + swatchGap + nameMax + colGap + valueMax + (hasNotes ? noteGap + noteMax : 0);
        var headerWidth = headerLabel.Width + 7 + headerTime.Width;
        var moreText = more > 0 ? MakeText($"… ещё {more} тег(ов)", 10, MutedColor) : null;
        var contentWidth = Math.Max(Math.Max(headerWidth, rowWidth), moreText?.Width ?? 0);
        var boxW = contentWidth + padX * 2 + 2;
        var headerH = Math.Max(headerLabel.Height, headerTime.Height) + 8;
        var rowH = 18.5;
        var boxH = 8 + headerH + rows.Count * rowH + (moreText is not null ? rowH : 0) + 7;

        var x = cursorX + 15;
        if (x + boxW > plot.Right - 4) x = cursorX - 15 - boxW;
        x = Math.Clamp(x, plot.X + 4, Math.Max(plot.X + 4, plot.Right - 4 - boxW));
        var y = plot.Y + 9;
        if (y + boxH > plot.Bottom - 6) y = Math.Max(plot.Y + 4, plot.Bottom - 6 - boxH);
        var box = new Rect(x, y, boxW, boxH);
        DrawCardFrame(ctx, box);

        var curX = x + padX + 1;
        var curY = y + 8;
        ctx.DrawText(headerLabel, new Point(curX, curY + 1));
        ctx.DrawText(headerTime, new Point(curX + headerLabel.Width + 7, curY));
        ctx.DrawLine(new Pen(BrushOf(Color.Parse("#E9EEF3")), 1), new Point(curX, y + 8 + headerH - 3), new Point(x + boxW - padX - 1, y + 8 + headerH - 3));
        curY = y + 8 + headerH;

        foreach (var (nm, vl, nt, swatchColor) in r)
        {
            var cy = curY + (rowH - nm.Height) / 2;
            ctx.DrawRectangle(BrushOf(swatchColor), null, new Rect(curX, cy + 2, swatch, swatch), 2, 2);
            ctx.DrawText(nm, new Point(curX + swatch + swatchGap, cy));
            var vx = curX + swatch + swatchGap + nameMax + colGap + valueMax - vl.Width;
            ctx.DrawText(vl, new Point(vx, curY + (rowH - vl.Height) / 2));
            if (nt is not null && hasNotes)
                ctx.DrawText(nt, new Point(curX + swatch + swatchGap + nameMax + colGap + valueMax + noteGap, curY + (rowH - nt.Height) / 2 + 0.5));
            curY += rowH;
        }
        if (moreText is not null)
            ctx.DrawText(moreText, new Point(curX + swatch + swatchGap, curY + (rowH - moreText.Height) / 2));
    }

    private void DrawResetCard(DrawingContext ctx, TrendResetMarker m, Rect plot, double markerX)
    {
        var title = MakeText("▲ Сброс суточного сумматора", 10.5, AmberTextColor, UiSemiBold);
        var detail = MakeText(
            ShortTag(m.Tag, 34) + " · " + Num.Mass(m.FromValue) + " → " + Num.Mass(m.ToValue) + " т",
            10.5, SoftColor, MonoRegular);
        var boxW = Math.Max(title.Width, detail.Width) + 22;
        var boxH = 8 + title.Height + 4 + detail.Height + 8;
        var x = markerX + 11;
        if (x + boxW > plot.Right - 4) x = markerX - 11 - boxW;
        x = Math.Clamp(x, plot.X + 4, Math.Max(plot.X + 4, plot.Right - 4 - boxW));
        var y = plot.Bottom - 22 - boxH;
        if (y < plot.Y + 4) y = plot.Y + 4;
        var box = new Rect(x, y, boxW, boxH);
        DrawCardFrame(ctx, box);
        ctx.DrawRectangle(AmberSoftBrush, null, new Rect(x + 1, y + 1, 4, boxH - 2), 2, 2);
        ctx.DrawText(title, new Point(x + 12, y + 8));
        ctx.DrawText(detail, new Point(x + 12, y + 8 + title.Height + 4));
    }

    // ------------------------------------------------------------------ поиск наведённого сброса

    private TrendResetMarker? FindHoveredReset()
    {
        if (_hover is not { } hp || _draggingZoom || _panning) return null;
        var plots = GetHoverPlots();
        var hit = FindPlot(plots, hp);
        if (hit is null) return null;
        var plot = hit.Value.Rect;
        var panelTag = hit.Value.Series?.Tag;
        if (hp.Y < plot.Bottom - 26 || hp.Y > plot.Bottom + 4) return null;
        TrendResetMarker? best = null;
        var bestDx = 10.0;
        foreach (var m in _resets)
        {
            if (panelTag is not null && !m.Tag.Equals(panelTag, StringComparison.OrdinalIgnoreCase)) continue;
            if (!_series.Any(s => s.Visible && s.Tag.Equals(m.Tag, StringComparison.OrdinalIgnoreCase))) continue;
            if (m.Time < _viewFrom || m.Time > _viewTo) continue;
            var x = TimeToX(m.Time, plot);
            if (x < plot.X - 6 || x > plot.Right + 6) continue;
            var dx = Math.Abs(hp.X - x);
            if (dx <= bestDx) { bestDx = dx; best = m; }
        }
        return best;
    }

    // ------------------------------------------------------------------ ввод

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pos = e.GetPosition(this);
        var plots = GetHoverPlots();
        var hit = FindPlot(plots, pos);
        if (hit is null) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            _panning = true;
            _panStart = pos;
            _panPlot = hit.Value.Rect;
            _panViewFrom = _viewFrom;
            _panViewTo = _viewTo;
            _hover = null;
            e.Pointer.Capture(this);
            e.Handled = true;
            UpdateCursor();
            InvalidateVisual();
            return;
        }
        if (props.IsLeftButtonPressed)
        {
            if (e.ClickCount >= 2)
            {
                e.Handled = true;
                _draggingZoom = false;
                _hover = pos;
                ResetZoom();
                return;
            }
            _draggingZoom = true;
            _dragStart = pos;
            _dragCurrent = pos;
            _dragPlot = hit.Value.Rect;
            _hover = null;
            e.Pointer.Capture(this);
            e.Handled = true;
            UpdateCursor();
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (_panning)
        {
            var spanTicks = (_panViewTo - _panViewFrom).Ticks;
            var dx = pos.X - _panStart.X;
            if (_panPlot.Width > 0 && spanTicks > 0)
            {
                var dt = (long)Math.Round(-dx / _panPlot.Width * spanTicks);
                var newFrom = _panViewFrom.AddTicks(dt);
                var newTo = _panViewTo.AddTicks(dt);
                if (newFrom < _fullFrom) { newFrom = _fullFrom; newTo = newFrom.AddTicks(spanTicks); }
                if (newTo > _fullTo) { newTo = _fullTo; newFrom = newTo.AddTicks(-spanTicks); }
                if (newFrom < _fullFrom) newFrom = _fullFrom;
                if (newTo > _fullTo) newTo = _fullTo;
                _viewFrom = newFrom;
                _viewTo = newTo;
                ViewChanged?.Invoke();
                InvalidateVisual();
            }
            return;
        }

        if (_draggingZoom)
        {
            _dragCurrent = pos;
            InvalidateVisual();
            return;
        }

        _hover = pos;
        UpdateCursor();
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pos = e.GetPosition(this);

        if (_panning)
        {
            _panning = false;
            e.Pointer.Capture(null);
            _hover = pos;
            UpdateCursor();
            ViewChanged?.Invoke();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_draggingZoom)
        {
            _draggingZoom = false;
            e.Pointer.Capture(null);
            var x1 = Math.Min(_dragStart.X, pos.X);
            var x2 = Math.Max(_dragStart.X, pos.X);
            if (x2 - x1 >= 6 && _dragPlot.Width > 20)
            {
                var cx1 = Math.Clamp(x1, _dragPlot.X, _dragPlot.Right);
                var cx2 = Math.Clamp(x2, _dragPlot.X, _dragPlot.Right);
                if (cx2 - cx1 >= 4)
                {
                    var t1 = XToTime(cx1, _dragPlot);
                    var t2 = XToTime(cx2, _dragPlot);
                    ZoomTo(t1, t2);
                }
            }
            _hover = pos;
            UpdateCursor();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_panning || _draggingZoom) return;
        _hover = null;
        UpdateCursor();
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_panning && !_draggingZoom) return;
        _panning = false;
        _draggingZoom = false;
        _hover = null;
        UpdateCursor();
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        var hit = FindPlot(GetHoverPlots(), pos);
        if (hit is null) return;
        var plot = hit.Value.Rect;
        var factor = e.Delta.Y > 0 ? 0.8 : e.Delta.Y < 0 ? 1.25 : 1.0;
        if (Math.Abs(factor - 1.0) < 1e-6) return;

        var fullTicks = (_fullTo - _fullFrom).Ticks;
        var viewTicks = (_viewTo - _viewFrom).Ticks;
        if (fullTicks <= 0 || viewTicks <= 0) return;
        var minTicks = Math.Min(fullTicks, TimeSpan.FromSeconds(10).Ticks);
        var newTicks = (long)Math.Round(viewTicks * factor);
        newTicks = Math.Clamp(newTicks, Math.Max(1, minTicks), fullTicks);

        var frac = Math.Clamp((pos.X - plot.X) / Math.Max(1, plot.Width), 0, 1);
        var anchor = _viewFrom.AddTicks((long)Math.Round(viewTicks * frac));
        var newFrom = anchor.AddTicks(-(long)Math.Round(newTicks * frac));
        var newTo = newFrom.AddTicks(newTicks);
        if (newFrom < _fullFrom) { newFrom = _fullFrom; newTo = newFrom.AddTicks(newTicks); }
        if (newTo > _fullTo) { newTo = _fullTo; newFrom = newTo.AddTicks(-newTicks); }
        if (newFrom < _fullFrom) newFrom = _fullFrom;

        _viewFrom = newFrom;
        _viewTo = newTo;
        _hover = pos;
        UpdateCursor();
        ViewChanged?.Invoke();
        InvalidateVisual();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ текст

    private static FormattedText MakeText(string text, double size, Color color, Typeface? typeface = null) =>
        new(text ?? "", Ru, FlowDirection.LeftToRight, typeface ?? UiRegular, size, BrushOf(color));

    private static FormattedText MakeTrimmed(string text, double size, Color color, double maxWidth, Typeface? typeface = null)
    {
        var ft = new FormattedText(text ?? "", Ru, FlowDirection.LeftToRight, typeface ?? UiRegular, size, BrushOf(color))
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            Trimming = TextTrimming.CharacterEllipsis
        };
        return ft;
    }
}
