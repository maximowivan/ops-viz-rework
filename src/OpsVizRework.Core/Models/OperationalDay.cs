namespace OpsVizRework.Core.Models;

/// <summary>Период выгрузки/фильтра. Операционные сутки на предприятии начинаются в 12:00.</summary>
public readonly record struct DateRange(DateTime From, DateTime To)
{
    public override string ToString() => $"{From:dd.MM.yy HH:mm} — {To:dd.MM.yy HH:mm}";

    /// <summary>Попадает ли операция в период (та же семантика, что у старой схемы).</summary>
    public bool Includes(Operation operation) =>
        operation.Start > DateTime.MinValue &&
        operation.Start >= From && operation.Start <= To &&
        (operation.End is null || operation.End <= To);
}

public static class OperationalDay
{
    /// <summary>
    /// Текущие операционные сутки: 12:00:01 — +1 сутки по времени машины.
    /// Секунда сохранена для совместимости с проверенным SQL-периодом старой программы.
    /// </summary>
    public static DateRange Current(DateTime now)
    {
        var start = now.Hour >= 12
            ? now.Date.AddHours(12).AddSeconds(1)
            : now.Date.AddDays(-1).AddHours(12).AddSeconds(1);
        return new DateRange(start, start.AddDays(1));
    }

    public static DateRange Shift(DateRange range, int days) =>
        new(range.From.AddDays(days), range.To.AddDays(days));

    public static DateRange FromParts(DateTime fromDate, TimeSpan fromTime, DateTime toDate, TimeSpan toTime) =>
        new(fromDate.Date + fromTime, toDate.Date + toTime);

    /// <summary>Верхняя граница следующих суток: не позже завтрашних 12:00:01.</summary>
    public static DateRange ClampToNow(DateRange range, DateTime now)
    {
        var limit = now.Date.AddDays(1).AddHours(12).AddSeconds(1);
        return range.To <= limit ? range : new DateRange(range.From, limit);
    }

    /// <summary>
    /// Период, покрывающий все операции файла/демо-набора (от начала самой ранней
    /// до конца самой поздней; открытые операции — до времени разбора).
    /// </summary>
    public static DateRange Covering(IEnumerable<Operation> operations, DateTime processedAt)
    {
        var list = operations as IReadOnlyList<Operation> ?? operations.ToList();
        var starts = list.Where(o => o.Start > DateTime.MinValue).Select(o => o.Start).ToList();
        if (starts.Count == 0) return new DateRange(processedAt.Date, processedAt.Date.AddDays(1));
        var min = starts.Min();
        var max = list.Select(o => o.End ?? processedAt).DefaultIfEmpty(min).Max();
        if (max <= min) max = min.AddHours(1);
        return new DateRange(min, max);
    }
}

