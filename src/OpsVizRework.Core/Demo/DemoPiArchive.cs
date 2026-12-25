using System.Globalization;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Demo;

/// <summary>
/// Детерминированный синтетический архив PI для демо-набора: 12 тегов, значения —
/// кусочно-линейные кривые, согласованные с массами и границами демо-операций.
/// Никакой сети и внешних зависимостей.
///
/// Особенности:
///  - сумматор источника <see cref="ResetTag"/> в момент <see cref="ResetAt"/>
///    сбрасывается с 350 до 0 и далее растёт с нуля (сброс посреди операции 8);
///  - тег <see cref="StaleTag"/> для моментов запроса в [StaleArchiveAt; StaleRequestedAt]
///    возвращает значение 420 с фактическим временем архивной записи StaleArchiveAt —
///    на 60 минут раньше запрошенного начала операции 9; остальные границы свежие;
///  - остальные теги на запрошенный момент возвращают фактическое время = момент
///    запроса (значение считается актуальной архивной записью на границе);
///  - неизвестный тег → PiReading.Error «тег не найден в демо-архиве», без исключения.
/// </summary>
public sealed class DemoPiArchive
{
    public const string UnknownTagError = "тег не найден в демо-архиве";
    public const string ResetTag = DemoNames.TagUnit1120Out;
    public const string StaleTag = DemoNames.TagTank1190;

    /// <summary>Шаг равномерной сетки синтетических архивных записей <see cref="ReadRange"/> — 1 минута.</summary>
    public const int ArchiveStepSeconds = 60;

    private readonly record struct Segment(DateTime From, DateTime To, double FromValue, double ToValue)
    {
        public double Interpolate(DateTime moment)
        {
            if (moment <= From) return FromValue;
            if (moment >= To) return ToValue;
            var span = (To - From).TotalMilliseconds;
            if (span <= 0) return ToValue;
            var fraction = (moment - From).TotalMilliseconds / span;
            return FromValue + (ToValue - FromValue) * fraction;
        }
    }

    private sealed class Curve
    {
        private readonly Segment[] _segments;

        public Curve(string tag, params Segment[] segments)
        {
            Tag = tag;
            _segments = segments;
        }

        public string Tag { get; }

        /// <summary>
        /// Значение кривой на момент: линейная интерполяция внутри сегмента,
        /// плоское продолжение до первого и после последнего сегмента, плоское
        /// продолжение между сегментами. В точке стыка двух сегментов (сброс)
        /// побеждает более поздний сегмент — значение после сброса.
        /// </summary>
        public double ValueAt(DateTime moment)
        {
            if (_segments.Length == 0) return 0;
            if (moment < _segments[0].From) return _segments[0].FromValue;

            var value = _segments[^1].ToValue;
            foreach (var segment in _segments)
            {
                if (moment < segment.From) break;
                value = moment <= segment.To ? segment.Interpolate(moment) : segment.ToValue;
            }
            return value;
        }
    }

    private static readonly string[] TagOrder =
    {
        DemoNames.TagTank1140,
        DemoNames.TagUnit1130In,
        DemoNames.TagUnit1130Out,
        DemoNames.TagTank1150,
        DemoNames.TagUnit1120Out,
        DemoNames.TagTank1160In,
        DemoNames.TagTank1160,
        DemoNames.TagTank1170,
        DemoNames.TagUnit1110In,
        DemoNames.TagTank1180,
        DemoNames.TagVirtualLine12,
        DemoNames.TagTank1190
    };

    private readonly Dictionary<string, Curve> _curves;
    private readonly IReadOnlyList<string> _tags;

    /// <summary>Архив для смены, начинающейся в <paramref name="shiftStart"/> (обычно 12:00:01).</summary>
    public DemoPiArchive(DateTime shiftStart)
    {
        ShiftStart = shiftStart;
        ShiftEnd = shiftStart.AddDays(1);
        ResetAt = shiftStart.AddMinutes(DemoTimeline.Reset);
        StaleArchiveAt = shiftStart.AddMinutes(DemoTimeline.StaleArchive);
        StaleRequestedAt = shiftStart.AddMinutes(DemoTimeline.StaleRequested);

        DateTime At(int minutes) => shiftStart.AddMinutes(minutes);
        static Segment Seg(DateTime from, DateTime to, double fromValue, double toValue) => new(from, to, fromValue, toValue);
        Segment L(int fromMinute, int toMinute, double fromValue, double toValue) =>
            Seg(At(fromMinute), At(toMinute), fromValue, toValue);

        var curves = new Dictionary<string, Curve>(StringComparer.OrdinalIgnoreCase)
        {
            // Резервуар 1140: откачка 120 т в операции 1 (запас уменьшается).
            [DemoNames.TagTank1140] = new(DemoNames.TagTank1140,
                L(DemoTimeline.Op1Start, DemoTimeline.Op1End, 1200, 1080)),

            // Сумматор на входе установки 1130: +120 в операции 1, +111.5 в операции 6 (при массе 104),
            // +33 в открытой операции 12.
            [DemoNames.TagUnit1130In] = new(DemoNames.TagUnit1130In,
                L(DemoTimeline.Op1Start, DemoTimeline.Op1End, 5000, 5120),
                L(DemoTimeline.Op6Start, DemoTimeline.Op6End, 5120, 5231.5),
                L(DemoTimeline.OpenStart, DemoTimeline.ShiftEnd, 5231.5, 5264.5)),

            // Сумматор на выходе установки 1130: +80 в операции 2, +42 в операции 10.
            [DemoNames.TagUnit1130Out] = new(DemoNames.TagUnit1130Out,
                L(DemoTimeline.Op2Start, DemoTimeline.Op2End, 1000, 1080),
                L(DemoTimeline.Op10Start, DemoTimeline.Op10End, 1080, 1122)),

            // Резервуар 1150: приход 80 т в операции 2 и +18 т в операции 11 (запас растёт).
            [DemoNames.TagTank1150] = new(DemoNames.TagTank1150,
                L(DemoTimeline.Op2Start, DemoTimeline.Op2End, 480, 560),
                L(DemoTimeline.Op11Start, DemoTimeline.Op11End, 560, 578)),

            // Сумматор на выходе установки 1120: +45 (оп. 3), +210 (оп. 5) → 350 к 17:00,
            // сброс в 17:00:01 до 0, затем +38.5 (оп. 8, после сброса) и +58 (оп. 9).
            [DemoNames.TagUnit1120Out] = new(DemoNames.TagUnit1120Out,
                L(DemoTimeline.Op3Start, DemoTimeline.Op3End, 95, 140),
                L(DemoTimeline.Op5Start, DemoTimeline.Op5End, 140, 350),
                L(DemoTimeline.Reset, DemoTimeline.Op8End, 0, 38.5),
                L(DemoTimeline.Op9Start, DemoTimeline.Op9End, 38.5, 96.5)),

            // Сумматор на входе резервуара 1160: в операции 3 не менялся (500→500),
            // в операции 5 вырос на 196 при массе приёмника 196.
            [DemoNames.TagTank1160In] = new(DemoNames.TagTank1160In,
                L(DemoTimeline.Op5Start, DemoTimeline.Op5End, 500, 696)),

            // Запас в резервуаре 1160: +38.5 в операции 8 (приход).
            [DemoNames.TagTank1160] = new(DemoNames.TagTank1160,
                L(DemoTimeline.Op8Start, DemoTimeline.Op8End, 300, 338.5)),

            // Резервуар 1170: в операции 4 не менялся (0 т), в операции 7 откачка 75 т.
            [DemoNames.TagTank1170] = new(DemoNames.TagTank1170,
                L(DemoTimeline.Op7Start, DemoTimeline.Op7End, 650, 575)),

            // Сумматор на входе установки 1110: в операции 4 не менялся, в операции 7 +75.
            [DemoNames.TagUnit1110In] = new(DemoNames.TagUnit1110In,
                L(DemoTimeline.Op7Start, DemoTimeline.Op7End, 3000, 3075)),

            // Резервуар 1180: откачка 120 т в операции 6 и 33 т в открытой операции 12.
            [DemoNames.TagTank1180] = new(DemoNames.TagTank1180,
                L(DemoTimeline.Op6Start, DemoTimeline.Op6End, 700, 580),
                L(DemoTimeline.OpenStart, DemoTimeline.ShiftEnd, 580, 547)),

            // Виртуальная линия 12: сумматор +18 в операции 11.
            [DemoNames.TagVirtualLine12] = new(DemoNames.TagVirtualLine12,
                L(DemoTimeline.Op11Start, DemoTimeline.Op11End, 200, 218)),

            // Резервуар 1190: откачка 58 т в операции 9; до 18:00 запас не менялся (420).
            [DemoNames.TagTank1190] = new(DemoNames.TagTank1190,
                L(DemoTimeline.Op9Start, DemoTimeline.Op9End, 420, 362))
        };

        _curves = curves;
        _tags = TagOrder;
    }

    public DateTime ShiftStart { get; }
    public DateTime ShiftEnd { get; }

    /// <summary>Момент сброса сумматора <see cref="ResetTag"/> (17:00:01 для смены с 12:00:01).</summary>
    public DateTime ResetAt { get; }

    /// <summary>Запрошенный момент устаревшего значения (начало операции 9).</summary>
    public DateTime StaleRequestedAt { get; }

    /// <summary>Фактическое время последней архивной записи для устаревшего значения (17:00:01).</summary>
    public DateTime StaleArchiveAt { get; }

    /// <summary>Насколько устаревшее значение старше запрошенного момента (60 минут).</summary>
    public TimeSpan StaleAge => StaleRequestedAt - StaleArchiveAt;

    /// <summary>Все теги архива в детерминированном порядке.</summary>
    public IReadOnlyList<string> Tags => _tags;

    public int TagCount => _tags.Count;

    public bool Contains(string? tag) => _curves.ContainsKey((tag ?? "").Trim());

    /// <summary>
    /// Значение тега на момент. Никогда не бросает исключение для неизвестного тега:
    /// возвращает PiReading с Error = <see cref="UnknownTagError"/>.
    /// </summary>
    public PiReading ReadAt(string tag, DateTime moment)
    {
        var trimmed = (tag ?? "").Trim();
        if (trimmed.Length == 0 || !_curves.TryGetValue(trimmed, out var curve))
        {
            return new PiReading
            {
                Tag = trimmed,
                RequestedAt = moment,
                Error = UnknownTagError
            };
        }

        var value = curve.ValueAt(moment);
        // Обычно значение считается свежей архивной записью на запрошенный момент.
        // Исключение — устаревший тег в окне [17:00:01; 18:00:01]: значение 420
        // не менялось, последняя архивная запись была в 17:00:01.
        var archiveTime = moment;
        if (string.Equals(curve.Tag, StaleTag, StringComparison.OrdinalIgnoreCase) &&
            moment >= StaleArchiveAt && moment <= StaleRequestedAt)
        {
            archiveTime = StaleArchiveAt;
        }

        return new PiReading
        {
            Tag = curve.Tag,
            RequestedAt = moment,
            Value = value,
            ArchiveTime = archiveTime
        };
    }

    /// <summary>
    /// Синтетические архивные записи тега за [from, to] включительно (новый путь «все значения
    /// из архива за период»). Детерминированный набор: равномерная сетка с шагом
    /// <see cref="ArchiveStepSeconds"/> (1 минута) от from до to, границы from/to точно,
    /// плюс ключевые моменты — <see cref="ResetAt"/> − 1 с и <see cref="ResetAt"/> (чтобы
    /// <c>TrendChart.DetectResets</c> видел падение 350→0), <see cref="ShiftStart"/> и
    /// <see cref="ShiftEnd"/>, если они попадают в диапазон. Значение — <see cref="Curve.ValueAt"/>,
    /// RequestedAt = Timestamp = время записи. Записи по возрастанию времени, без дублей.
    /// Устаревание (<see cref="StaleTag"/>) — свойство запрошенного момента в <see cref="ReadAt"/>,
    /// а не архива: здесь у записей фактическое время. Неизвестный/пустой тег →
    /// PiSeries.Error = <see cref="UnknownTagError"/>, Points пуст. to &lt; from → пустые Points
    /// без ошибки. Для широкого окна (сутки) записей больше 120.
    /// </summary>
    public PiSeries ReadRange(string tag, DateTime from, DateTime to)
    {
        var trimmed = (tag ?? "").Trim();
        if (trimmed.Length == 0 || !_curves.TryGetValue(trimmed, out var curve))
            return new PiSeries { Tag = trimmed, Error = UnknownTagError };

        var series = new PiSeries { Tag = curve.Tag };
        if (to < from) return series;

        var times = new SortedSet<DateTime>();
        var step = TimeSpan.FromSeconds(ArchiveStepSeconds);
        var moment = from;
        while (moment <= to)
        {
            times.Add(moment);
            if (to - moment < step) break;
            moment = moment.Add(step);
        }
        times.Add(to);

        // Ключевые моменты: до/после сброса сумматора и границы смены (если внутри окна).
        var keys = new[]
        {
            ResetAt.AddSeconds(-1),
            ResetAt,
            ShiftStart,
            ShiftEnd,
        };
        foreach (var key in keys)
            if (key >= from && key <= to) times.Add(key);

        foreach (var time in times)
            series.Points.Add(new PiPoint(time, time, curve.ValueAt(time)));
        return series;
    }

    /// <summary>Отладочное представление значения без метаданных архива; неизвестный тег → null.</summary>
    public double? ValueAt(string tag, DateTime moment)
    {
        var trimmed = (tag ?? "").Trim();
        return _curves.TryGetValue(trimmed, out var curve) ? curve.ValueAt(moment) : null;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"DemoPiArchive: {_tags.Count} тегов, период {ShiftStart:dd.MM.yyyy HH:mm:ss} — {ShiftEnd:dd.MM.yyyy HH:mm:ss}");
}
