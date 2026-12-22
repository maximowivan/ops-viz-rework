namespace OpsVizRework.Core.Pi;

/// <summary>
/// Равномерная выборка значений тегов за период для своего тренда.
/// Запросы идут последовательно: <c>ReadAt(tag, t)</c> для <c>pointsPerTag</c> точек,
/// равномерно распределённых от <c>from</c> до <c>to</c> включительно.
/// В каждой точке сохраняются и запрошенное время, и фактическое время архивной записи
/// (если читатель его вернул). Ошибка одного тега не прерывает остальные.
/// </summary>
public static class PiTrend
{
    /// <summary>Равномерные моменты запроса, включая from и to (границы — точно from/to).</summary>
    public static List<DateTime> SampleTimes(DateTime from, DateTime to, int pointsPerTag)
    {
        if (to <= from) to = from.AddHours(1);
        if (pointsPerTag < 2) pointsPerTag = 2;
        var times = new List<DateTime>(pointsPerTag);
        for (var i = 0; i < pointsPerTag; i++)
            times.Add(SampleTime(from, to, i, pointsPerTag));
        return times;
    }

    /// <summary>
    /// Прочитать тренд по набору тегов.
    /// Теги обрезаются по краям, пустые пропускаются, дубликаты (без учёта регистра)
    /// схлопываются с сохранением порядка первого появления.
    /// Если читатель вернул <see cref="PiReading.Error"/> или бросил исключение
    /// (кроме отмены), серия получает Error и прекращает читаться; уже собранные
    /// точки остаются, остальные теги читаются дальше.
    /// <paramref name="progress"/> вызывается один раз после каждого завершённого тега:
    /// (номер завершённого тега с 1, всего тегов).
    /// </summary>
    public static List<PiSeries> Read(
        IPiPointReader reader,
        IEnumerable<string> tags,
        DateTime from,
        DateTime to,
        int pointsPerTag = 120,
        Action<int, int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var unique = new List<string>();
        if (tags is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in tags)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var tag = raw.Trim();
                if (seen.Add(tag)) unique.Add(tag);
            }
        }

        // Совместимость с legacy PiTrend.Collect: некорректный диапазон превращается в час от from.
        if (to <= from) to = from.AddHours(1);
        if (pointsPerTag < 2) pointsPerTag = 2;

        var times = new List<DateTime>(pointsPerTag);
        for (var i = 0; i < pointsPerTag; i++)
            times.Add(SampleTime(from, to, i, pointsPerTag));

        var result = new List<PiSeries>(unique.Count);
        for (var index = 0; index < unique.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tag = unique[index];
            var series = new PiSeries { Tag = tag };
            try
            {
                foreach (var t in times)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PiReading? reading;
                    try
                    {
                        reading = reader.ReadAt(tag, t);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        series.Error = ErrorText(ex);
                        break;
                    }

                    if (reading is null)
                    {
                        series.Error = "провайдер вернул пустой результат";
                        break;
                    }
                    if (!reading.Ok)
                    {
                        series.Error = string.IsNullOrWhiteSpace(reading.Error) ? "ошибка чтения" : reading.Error;
                        break;
                    }

                    // Запрошенное время — ровно t; фактическое — только то, что вернул провайдер.
                    series.Points.Add(new PiPoint(t, reading.ArchiveTime, reading.Value));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            result.Add(series);
            progress?.Invoke(index + 1, unique.Count);
        }
        return result;
    }

    /// <summary>
    /// i-я точка из pointsPerTag включительно [from, to]. Границы возвращаются точно
    /// (from/to), внутренние точки — равномерно с округлением до тика (без потери
    /// точности double на больших DateTime.Ticks).
    /// </summary>
    private static DateTime SampleTime(DateTime from, DateTime to, int i, int count)
    {
        if (i <= 0) return from;
        if (i >= count - 1) return to;
        var totalTicks = (to - from).Ticks;
        // (totalTicks * i) / (count - 1) с округлением к ближайшему; Int128 исключает переполнение.
        var offset = (long)(((Int128)totalTicks * i + (count - 1) / 2) / (count - 1));
        if (offset < 0) offset = 0;
        if (offset > totalTicks) offset = totalTicks;
        return from.AddTicks(offset);
    }

    private static string ErrorText(Exception ex)
    {
        var baseEx = ex.GetBaseException();
        var message = baseEx.Message;
        return string.IsNullOrWhiteSpace(message) ? baseEx.GetType().Name : message;
    }
}
