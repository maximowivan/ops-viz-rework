namespace OpsVizRework.Core.Pi;

/// <summary>
/// Результат чтения значения тега на момент времени. Ошибка тега/сервера
/// возвращается в Error, а не бросается исключением: одна проблемная точка
/// не должна ломать разбор остальных.
/// </summary>
public sealed record PiReading
{
    public required string Tag { get; init; }
    public required DateTime RequestedAt { get; init; }
    public double? Value { get; init; }
    /// <summary>Фактическое время архивной записи, если провайдер его вернул.</summary>
    public DateTime? ArchiveTime { get; init; }
    public string? Error { get; init; }

    public bool Ok => string.IsNullOrEmpty(Error);
    public bool HasValue => Ok && Value.HasValue;
    public DateTime EffectiveTime => ArchiveTime ?? RequestedAt;
    public TimeSpan? ArchiveAge => HasValue && ArchiveTime.HasValue ? RequestedAt - ArchiveTime.Value : null;
    public bool IsStale(TimeSpan maxAge) => HasValue && ArchiveAge is { } age && age > maxAge;
}

/// <summary>Абстракция чтения PI. Реализации: AF SDK + PI SDK COM (RealPiReader), демо-архив.</summary>
public interface IPiPointReader : IDisposable
{
    string ProviderName { get; }
    PiReading ReadAt(string tag, DateTime moment);

    /// <summary>
    /// Прочитать ВСЕ архивные записи тега в диапазоне [from, to] включительно, по возрастанию
    /// времени, без дублей и без ограничения числа точек/прореживания. В <see cref="PiSeries.Points"/>
    /// попадают только записи со значениями: RequestedAt = фактическое время архивной записи,
    /// Timestamp = оно же (или null, если время получить не удалось, но тогда RequestedAt — всё
    /// равно время записи). Ошибка тега/сервера/неподдерживаемого метода возвращается в
    /// <see cref="PiSeries.Error"/> и не должна бросаться исключением (чтобы не ронять остальные
    /// теги); отсутствие архивных записей в диапазоне — НЕ ошибка (пустые Points, Error = null).
    /// </summary>
    PiSeries ReadRange(string tag, DateTime from, DateTime to);
}

/// <summary>Фабрика ридеров: реальный PI или симуляция демо-набора.</summary>
public interface IPiReaderProvider
{
    string Name { get; }
    /// <summary>Создать ридер; при недоступности вернуть null и человекочитаемую причину в log.</summary>
    IPiPointReader? TryCreate(out string log);
}

public sealed record PiPoint(DateTime RequestedAt, DateTime? Timestamp, double? Value);

public sealed class PiSeries
{
    public required string Tag { get; init; }
    public List<PiPoint> Points { get; } = new();
    public string? Error { get; set; }
    public bool HasValues => Points.Any(p => p.Value.HasValue);
}

public sealed record PiBoundaryResult(
    string? Provider,
    string ProviderLog,
    IReadOnlyList<PiReading> Readings)
{
    public bool Available => Provider is not null;
    public int ValueCount => Readings.Count(r => r.HasValue);
    public int ErrorCount => Readings.Count(r => !r.Ok);
}

public sealed record PiTrendResult(
    string? Provider,
    string ProviderLog,
    IReadOnlyList<PiSeries> Series)
{
    public bool Available => Provider is not null;
    public int ValueCount => Series.Sum(s => s.Points.Count(p => p.Value.HasValue));
}

public readonly record struct PiProgress(int Completed, int Total, string? CurrentTag);

/// <summary>Ключ кэша прочитанных значений: тег (без регистра/пробелов) + момент.</summary>
public readonly record struct PiReadKey(string Tag, DateTime Moment)
{
    public static PiReadKey Create(string tag, DateTime moment) =>
        new(NormalizeTag(tag), moment);

    public static string NormalizeTag(string? tag) => (tag ?? "").Trim().ToUpperInvariant();
}

/// <summary>Кэш значений PI для инспектора и диагностики.</summary>
public sealed class PiReadCache
{
    private readonly Dictionary<PiReadKey, PiReading> _items = new();

    public int Count => _items.Count;

    public void Clear() => _items.Clear();

    public void Put(PiReading reading)
    {
        var key = PiReadKey.Create(reading.Tag, reading.RequestedAt);
        _items[key] = reading;
    }

    public void PutRange(IEnumerable<PiReading> readings)
    {
        foreach (var reading in readings) Put(reading);
    }

    public PiReading? Get(string? tag, DateTime moment)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        return _items.TryGetValue(PiReadKey.Create(tag, moment), out var reading) ? reading : null;
    }

    public bool Has(string? tag, DateTime moment) => Get(tag, moment) is not null;

    public IEnumerable<PiReading> All => _items.Values;
}

