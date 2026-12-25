namespace OpsVizRework.Core.Pi;

/// <summary>
/// Фоновая обёртка над <see cref="IPiReaderProvider"/>: создание читателя, чтение
/// граничных моментов и трендов, прогресс, отмена, освобождение читателя.
/// И фабрика, и все чтения выполняются внутри <see cref="Task.Run(Func{TResult})"/>
/// (важно для COM: PI SDK создаётся и используется в одном фоновом потоке, как в v2.2.1).
/// </summary>
public sealed class PiReadingService
{
    /// <summary>Максимум уникальных тегов, читаемых в одном тренде.</summary>
    public const int MaxTrendTags = 24;

    /// <summary>Лог, когда сервис создан без провайдера (PI не настроен/не выбран).</summary>
    public const string NoProviderLog = "провайдер PI не задан";

    private readonly IPiReaderProvider? _provider;

    /// <summary>Сервис без провайдера: чтение вернёт Provider=null и лог «провайдер PI не задан».</summary>
    public PiReadingService()
        : this(null)
    {
    }

    public PiReadingService(IPiReaderProvider? provider)
    {
        _provider = provider;
    }

    /// <summary>
    /// Прочитать значения на граничных моментах. Ключи дедуплицируются по
    /// нормализованному тегу (trim + верхний регистр) и точному моменту; порядок
    /// первых вхождений сохраняется. Для одного тега в разных ключах используется
    /// первое встреченное написание (trim). Пустой тег и любая неожиданная ошибка
    /// чтения дают <see cref="PiReading"/> с Error, не прерывая остальные ключи.
    /// Если провайдер не задан или недоступен — Provider=null, причина в ProviderLog,
    /// Readings пуст. Отмена — <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task<PiBoundaryResult> ReadBoundaryAsync(
        IEnumerable<PiReadKey> keys,
        IProgress<PiProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ReadBoundaryCore(keys, progress, ct), ct);
    }

    /// <summary>
    /// Прочитать тренд по тегам. Уникальные теги (trim, без учёта регистра) сохраняют
    /// порядок первого появления; читается не больше <see cref="MaxTrendTags"/> (24).
    /// Равномерная сетка, ошибки тегов и прогресс — как в <see cref="PiTrend.Read"/>.
    /// Если провайдер не задан или недоступен — Provider=null, причина в ProviderLog,
    /// Series пуст. Отмена — <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task<PiTrendResult> ReadTrendAsync(
        IReadOnlyList<string> tags,
        DateTime from,
        DateTime to,
        int pointsPerTag = 120,
        IProgress<PiProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ReadTrendCore(tags, from, to, pointsPerTag, progress, ct), ct);
    }

    /// <summary>
    /// Прочитать ВСЕ архивные записи тегов за [from, to] (без равномерной сетки и без
    /// ограничения числа точек): уникальные теги (trim, без учёта регистра) сохраняют порядок
    /// первого появления, читается не больше <see cref="MaxTrendTags"/> (24); для каждого тега
    /// вызывается <see cref="PiTrend.ReadAll"/> → <see cref="IPiPointReader.ReadRange"/>.
    /// Ошибки отдельных тегов, отмена, фон и освобождение читателя — как в
    /// <see cref="ReadTrendAsync"/>; если провайдер не задан/недоступен — Provider=null,
    /// причина в ProviderLog, Series пуст. Отмена — <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task<PiTrendResult> ReadTrendAllAsync(
        IReadOnlyList<string> tags,
        DateTime from,
        DateTime to,
        IProgress<PiProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ReadTrendAllCore(tags, from, to, progress, ct), ct);
    }

    // ------------------------------------------------------------------ boundary

    private PiBoundaryResult ReadBoundaryCore(
        IEnumerable<PiReadKey>? keys,
        IProgress<PiProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_provider is null)
            return new PiBoundaryResult(null, NoProviderLog, Array.Empty<PiReading>());

        // Фабрика — в фоне (внутри Task.Run), до чтений.
        var (reader, providerLog) = TryCreateReader(ct);
        if (reader is null)
            return new PiBoundaryResult(null, providerLog, Array.Empty<PiReading>());

        var providerName = ProviderNameOf(reader);
        var unique = new List<(string Tag, DateTime Moment)>();
        try
        {
            if (keys is not null)
            {
                var seen = new HashSet<PiReadKey>();
                // Для одного и того же тега (без учёта регистра) во всех чтениях используем
                // первое встреченное написание: результат консистентен по регистру.
                var firstTag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var key in keys)
                {
                    var tag = (key.Tag ?? "").Trim();
                    var normalized = PiReadKey.NormalizeTag(tag);
                    if (!firstTag.TryGetValue(normalized, out var display))
                    {
                        display = tag;
                        firstTag[normalized] = display;
                    }
                    if (!seen.Add(new PiReadKey(normalized, key.Moment))) continue;
                    unique.Add((display, key.Moment));
                }
            }

            var readings = new List<PiReading>(unique.Count);
            var total = unique.Count;
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (tag, moment) = unique[i];
                PiReading reading;
                if (tag.Length == 0)
                {
                    reading = new PiReading { Tag = tag, RequestedAt = moment, Error = "тег не задан" };
                }
                else
                {
                    try
                    {
                        var raw = reader.ReadAt(tag, moment);
                        reading = raw is null
                            ? new PiReading { Tag = tag, RequestedAt = moment, Error = "провайдер вернул пустой результат" }
                            // Результат всегда соответствует запрошенному ключу (тег/момент),
                            // даже если читатель вернул их в другом виде.
                            : raw with { Tag = tag, RequestedAt = moment };
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        reading = new PiReading { Tag = tag, RequestedAt = moment, Error = Describe(ex) };
                    }
                }

                readings.Add(reading);
                progress?.Report(new PiProgress(i + 1, total, tag));
            }

            return new PiBoundaryResult(providerName, providerLog, readings);
        }
        finally
        {
            DisposeQuietly(reader);
        }
    }

    // ------------------------------------------------------------------ trend

    private PiTrendResult ReadTrendCore(
        IReadOnlyList<string>? tags,
        DateTime from,
        DateTime to,
        int pointsPerTag,
        IProgress<PiProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_provider is null)
            return new PiTrendResult(null, NoProviderLog, Array.Empty<PiSeries>());

        // Уникальные теги в порядке первого появления; хвост списка не сканируем после лимита.
        var unique = new List<string>();
        if (tags is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in tags)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var tag = raw.Trim();
                if (!seen.Add(tag)) continue;
                unique.Add(tag);
                if (unique.Count >= MaxTrendTags) break;
            }
        }

        var (reader, providerLog) = TryCreateReader(ct);
        if (reader is null)
            return new PiTrendResult(null, providerLog, Array.Empty<PiSeries>());

        var providerName = ProviderNameOf(reader);
        try
        {
            var series = PiTrend.Read(
                reader,
                unique,
                from,
                to,
                pointsPerTag,
                progress is null
                    ? null
                    : (completed, total) =>
                        progress.Report(new PiProgress(completed, total,
                            completed >= 1 && completed <= unique.Count ? unique[completed - 1] : null)),
                ct);
            return new PiTrendResult(providerName, providerLog, series);
        }
        finally
        {
            DisposeQuietly(reader);
        }
    }

    private PiTrendResult ReadTrendAllCore(
        IReadOnlyList<string>? tags,
        DateTime from,
        DateTime to,
        IProgress<PiProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_provider is null)
            return new PiTrendResult(null, NoProviderLog, Array.Empty<PiSeries>());

        // Уникальные теги в порядке первого появления; хвост списка не сканируем после лимита.
        var unique = new List<string>();
        if (tags is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in tags)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var tag = raw.Trim();
                if (!seen.Add(tag)) continue;
                unique.Add(tag);
                if (unique.Count >= MaxTrendTags) break;
            }
        }

        var (reader, providerLog) = TryCreateReader(ct);
        if (reader is null)
            return new PiTrendResult(null, providerLog, Array.Empty<PiSeries>());

        var providerName = ProviderNameOf(reader);
        try
        {
            var series = PiTrend.ReadAll(
                reader,
                unique,
                from,
                to,
                progress is null
                    ? null
                    : (completed, total) =>
                        progress.Report(new PiProgress(completed, total,
                            completed >= 1 && completed <= unique.Count ? unique[completed - 1] : null)),
                ct);
            return new PiTrendResult(providerName, providerLog, series);
        }
        finally
        {
            DisposeQuietly(reader);
        }
    }

    // ------------------------------------------------------------------ helpers

    private (IPiPointReader? Reader, string Log) TryCreateReader(CancellationToken ct)
    {
        var provider = _provider!;
        try
        {
            var reader = provider.TryCreate(out var log);
            log ??= string.Empty;
            if (reader is null && string.IsNullOrWhiteSpace(log))
                log = $"провайдер «{provider.Name}» недоступен";
            return (reader, log);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, $"{provider.Name}: не удалось создать ридер: {Describe(ex)}");
        }
    }

    private string ProviderNameOf(IPiPointReader reader)
    {
        // Имя читателя — диагностика: ошибка его геттера не должна ронять чтение.
        try
        {
            var name = reader.ProviderName;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch
        {
            // падаем на имя фабрики
        }
        try
        {
            return _provider?.Name ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void DisposeQuietly(IPiPointReader reader)
    {
        try
        {
            reader.Dispose();
        }
        catch
        {
            // Освобождение читателя не должно терять уже прочитанные значения.
        }
    }

    private static string Describe(Exception ex)
    {
        var baseEx = ex.GetBaseException();
        var message = baseEx.Message;
        return string.IsNullOrWhiteSpace(message) ? baseEx.GetType().Name : message;
    }
}
