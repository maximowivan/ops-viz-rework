using OpsVizRework.Core.Pi;
using Xunit;

namespace OpsVizRework.Core.Tests;

/// <summary>
/// Тесты PI-слоя без живого PI/сети: контракты PiReading/PiReadCache, разбор
/// значения и времени архивной записи (PiDiagnostics), тренд (PiTrend),
/// сервис чтения (PiReadingService) на fake-читателе и fake-провайдере.
/// Реальные COM/AF читатели здесь не создаются: на машине без PI SDK/AF SDK
/// их можно проверить только отчётом --pitest на рабочем ПК.
/// </summary>
public class PiTests
{
    private static readonly DateTime T0 = new(2026, 12, 22, 8, 0, 0, DateTimeKind.Unspecified);

    // =====================================================================
    // Fakes
    // =====================================================================

    /// <summary>
    /// Fake-читатель: записывает запросы (точечные и диапазонные), умеет бросать,
    /// считает Dispose. ReadRange без отдельного обработчика возвращает пустую серию.
    /// </summary>
    private sealed class FakeReader : IPiPointReader
    {
        private readonly Func<string, DateTime, PiReading> _handler;
        private readonly Func<string, DateTime, DateTime, PiSeries>? _rangeHandler;

        public FakeReader(
            Func<string, DateTime, PiReading> handler,
            string providerName = "Fake Reader",
            Func<string, DateTime, DateTime, PiSeries>? rangeHandler = null)
        {
            _handler = handler;
            _rangeHandler = rangeHandler;
            ProviderName = providerName;
        }

        public string ProviderName { get; }
        public int DisposeCount { get; private set; }
        public bool Disposed => DisposeCount > 0;
        public List<(string Tag, DateTime Moment)> Requests { get; } = new();
        public List<(string Tag, DateTime From, DateTime To)> RangeRequests { get; } = new();

        public PiReading ReadAt(string tag, DateTime moment)
        {
            if (Disposed) throw new ObjectDisposedException(nameof(FakeReader));
            Requests.Add((tag, moment));
            return _handler(tag, moment);
        }

        public PiSeries ReadRange(string tag, DateTime from, DateTime to)
        {
            if (Disposed) throw new ObjectDisposedException(nameof(FakeReader));
            RangeRequests.Add((tag, from, to));
            if (_rangeHandler is not null) return _rangeHandler(tag, from, to);
            return new PiSeries { Tag = tag };
        }

        public void Dispose() => DisposeCount++;
    }

    /// <summary>Fake-провайдер: фабрика может вернуть null+лог, бросить или отдать читатель.</summary>
    private sealed class FakeProvider : IPiReaderProvider
    {
        private readonly Func<(IPiPointReader? Reader, string Log)> _factory;

        public FakeProvider(Func<(IPiPointReader? Reader, string Log)> factory, string name = "Fake Factory")
        {
            _factory = factory;
            Name = name;
        }

        public string Name { get; }
        public int CreateCount { get; private set; }
        public List<int> FactoryThreadIds { get; } = new();

        public IPiPointReader? TryCreate(out string log)
        {
            CreateCount++;
            FactoryThreadIds.Add(Environment.CurrentManagedThreadId);
            var (reader, factoryLog) = _factory();
            log = factoryLog;
            return reader;
        }
    }

    /// <summary>Потокобезопасный IProgress для проверки отчётов из фонового потока.</summary>
    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly object _gate = new();
        private readonly List<T> _items = new();

        public IReadOnlyList<T> Items
        {
            get { lock (_gate) return _items.ToList(); }
        }

        public void Report(T value)
        {
            lock (_gate) _items.Add(value);
        }
    }

    // =====================================================================
    // PiReading helpers & contracts
    // =====================================================================

    [Fact]
    public void PiReading_helpers_report_age_staleness_and_effective_time()
    {
        var requested = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Unspecified);

        var fresh = new PiReading
        {
            Tag = "TAG",
            RequestedAt = requested,
            Value = 10.0,
            ArchiveTime = requested.AddMinutes(-5)
        };
        Assert.True(fresh.Ok);
        Assert.True(fresh.HasValue);
        Assert.Null(fresh.Error);
        Assert.Equal(TimeSpan.FromMinutes(5), fresh.ArchiveAge);
        Assert.False(fresh.IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal(requested.AddMinutes(-5), fresh.EffectiveTime);

        // Ровно на границе порога — ещё не устарело (строгое >).
        var atThreshold = fresh with { ArchiveTime = requested.AddMinutes(-15) };
        Assert.Equal(TimeSpan.FromMinutes(15), atThreshold.ArchiveAge);
        Assert.False(atThreshold.IsStale(TimeSpan.FromMinutes(15)));

        // На секунду старше порога — устарело.
        var stale = fresh with { ArchiveTime = requested.AddMinutes(-15).AddSeconds(-1) };
        Assert.True(stale.IsStale(TimeSpan.FromMinutes(15)));
        Assert.True(stale.IsStale(TimeSpan.FromMinutes(1)));
        Assert.False(stale.IsStale(TimeSpan.FromMinutes(30)));
        Assert.Equal(requested.AddMinutes(-15).AddSeconds(-1), stale.EffectiveTime);

        // Время архива не вернули: возраста нет, устаревание не определяется, EffectiveTime = запрошенное.
        var noTimestamp = new PiReading { Tag = "TAG", RequestedAt = requested, Value = 10.0 };
        Assert.True(noTimestamp.Ok);
        Assert.True(noTimestamp.HasValue);
        Assert.Null(noTimestamp.ArchiveTime);
        Assert.Null(noTimestamp.ArchiveAge);
        Assert.False(noTimestamp.IsStale(TimeSpan.Zero));
        Assert.False(noTimestamp.IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal(requested, noTimestamp.EffectiveTime);

        // Успешное чтение без значения (PI не вернул значение) — не ошибка.
        var noValue = new PiReading
        {
            Tag = "TAG",
            RequestedAt = requested,
            Value = null,
            ArchiveTime = requested.AddMinutes(-40)
        };
        Assert.True(noValue.Ok);
        Assert.False(noValue.HasValue);
        Assert.Null(noValue.ArchiveAge);
        Assert.False(noValue.IsStale(TimeSpan.FromMinutes(1)));
        Assert.Equal(requested.AddMinutes(-40), noValue.EffectiveTime);

        // Ошибка чтения.
        var error = new PiReading { Tag = "TAG", RequestedAt = requested, Error = "тег не найден: TAG" };
        Assert.False(error.Ok);
        Assert.False(error.HasValue);
        Assert.Null(error.ArchiveTime);
        Assert.Null(error.ArchiveAge);
        Assert.False(error.IsStale(TimeSpan.FromMinutes(1)));
        Assert.Equal(requested, error.EffectiveTime);

        // Ноль — валидное значение (не «нет значения»).
        var zero = new PiReading { Tag = "TAG", RequestedAt = requested, Value = 0.0, ArchiveTime = requested };
        Assert.True(zero.Ok);
        Assert.True(zero.HasValue);
        Assert.Equal(0.0, zero.Value);
        Assert.Equal(TimeSpan.Zero, zero.ArchiveAge);
        Assert.False(zero.IsStale(TimeSpan.FromMinutes(1)));
        Assert.False(zero.IsStale(TimeSpan.Zero));

        // Запрошенное и фактическое время сохранены раздельно.
        Assert.Equal(requested, fresh.RequestedAt);
        Assert.NotEqual(fresh.RequestedAt, fresh.ArchiveTime!.Value);
    }

    [Fact]
    public void PiReadKey_normalizes_tag_and_cache_roundtrips()
    {
        Assert.Equal("TAG-1", PiReadKey.NormalizeTag(" tag-1 "));
        Assert.Equal("", PiReadKey.NormalizeTag(null));
        Assert.Equal("", PiReadKey.NormalizeTag("   "));

        var key = PiReadKey.Create(" tag-1 ", T0);
        Assert.Equal(new PiReadKey("TAG-1", T0), key);
        Assert.NotEqual(PiReadKey.Create("TAG-2", T0), key);
        Assert.NotEqual(PiReadKey.Create("TAG-1", T0.AddSeconds(1)), key);

        var cache = new PiReadCache();
        Assert.Equal(0, cache.Count);
        Assert.Null(cache.Get("tag-1", T0));
        Assert.False(cache.Has("tag-1", T0));

        var reading = new PiReading
        {
            Tag = "Tag-1",
            RequestedAt = T0,
            Value = 5.5,
            ArchiveTime = T0.AddSeconds(-30)
        };
        cache.Put(reading);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.Has(" TAG-1 ", T0));
        Assert.Same(reading, cache.Get("tag-1", T0));
        Assert.Null(cache.Get("tag-1", T0.AddSeconds(1)));
        Assert.Null(cache.Get("  ", T0));
        Assert.Null(cache.Get(null, T0));

        var other = new PiReading { Tag = "TAG-2", RequestedAt = T0, Value = 7.0 };
        cache.PutRange(new[] { other, new PiReading { Tag = "TAG-3", RequestedAt = T0, Error = "нет тега" } });
        Assert.Equal(3, cache.Count);
        Assert.Equal(3, cache.All.Count());
        Assert.Same(other, cache.Get("tag-2", T0));

        // Повторная запись того же ключа заменяет значение.
        cache.Put(reading with { Value = 6.5 });
        Assert.Equal(3, cache.Count);
        Assert.Equal(6.5, cache.Get("TAG-1", T0)!.Value);

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Empty(cache.All);
    }

    [Fact]
    public void Result_helpers_count_values_and_errors()
    {
        var readings = new[]
        {
            new PiReading { Tag = "A", RequestedAt = T0, Value = 1.0, ArchiveTime = T0 },
            new PiReading { Tag = "B", RequestedAt = T0, Value = 0.0, ArchiveTime = T0.AddMinutes(-20) },
            new PiReading { Tag = "C", RequestedAt = T0, Value = null, ArchiveTime = null },
            new PiReading { Tag = "D", RequestedAt = T0, Error = "тег не найден" },
            new PiReading { Tag = "E", RequestedAt = T0, Error = "ошибка PI" }
        };
        var result = new PiBoundaryResult("PI SDK COM", "PI SDK COM", readings);
        Assert.True(result.Available);
        Assert.Equal(2, result.ValueCount); // A и B (ноль) — значения; C (null) — нет
        Assert.Equal(2, result.ErrorCount);
        Assert.Equal(5, result.Readings.Count);

        var unavailable = new PiBoundaryResult(null, "PI SDK COM: не зарегистрирован", Array.Empty<PiReading>());
        Assert.False(unavailable.Available);
        Assert.Equal(0, unavailable.ValueCount);
        Assert.Equal(0, unavailable.ErrorCount);

        var s1 = new PiSeries { Tag = "A" };
        s1.Points.Add(new PiPoint(T0, T0.AddSeconds(-5), 1.0));
        s1.Points.Add(new PiPoint(T0.AddMinutes(1), null, null));
        var s2 = new PiSeries { Tag = "B" };
        s2.Points.Add(new PiPoint(T0, T0, 2.0));
        var s3 = new PiSeries { Tag = "C", Error = "нет связи" };
        var trend = new PiTrendResult("Демо-PI", "демо-архив", new[] { s1, s2, s3 });
        Assert.True(trend.Available);
        Assert.Equal(2, trend.ValueCount);
        Assert.True(s1.HasValues);
        Assert.True(s2.HasValues);
        Assert.False(s3.HasValues);
        Assert.Empty(s3.Points);
        Assert.Equal(T0.AddSeconds(-5), s1.Points[0].Timestamp);
        Assert.Null(s1.Points[1].Timestamp);
        Assert.Null(s1.Points[1].Value);

        var unavailableTrend = new PiTrendResult(null, "нет провайдера", Array.Empty<PiSeries>());
        Assert.False(unavailableTrend.Available);
        Assert.Equal(0, unavailableTrend.ValueCount);
    }

    [Fact]
    public void RealPiProvider_exposes_name_and_server_without_touching_real_pi()
    {
        var provider = new RealPiProvider("10.1.1.30");
        Assert.Equal("PI", provider.Name);
        Assert.Equal("10.1.1.30", provider.ServerName);
        Assert.IsAssignableFrom<IPiReaderProvider>(provider);

        var empty = new RealPiProvider(null!);
        Assert.Equal("", empty.ServerName);
        Assert.Equal("PI", empty.Name);
        Assert.Equal("", new RealPiProvider().ServerName);
    }

    // =====================================================================
    // PiDiagnostics: извлечение значения и времени архива (proven InvokeMember-подход)
    // =====================================================================

    /// <summary>POCO, имитирующий PIValue для проверки reflection-извлечения свойств.</summary>
    private sealed class FakePiValue
    {
        public object? Value { get; set; }
        public object? TimeStamp { get; set; }
        public object? Timestamp { get; set; }
    }

    /// <summary>Имитация COM-объекта PITime (PIValue.TimeStamp): LocalDate или UTCSeconds.</summary>
    private sealed class FakePiTime
    {
        public object? LocalDate { get; set; }
        public object? UTCSeconds { get; set; }
        public object? UTCFileTime { get; set; }
    }

    private sealed class ThrowingTimeStampValue
    {
        public DateTime TimeStamp => throw new InvalidOperationException("свойство недоступно");
        public DateTime Timestamp { get; } = new(2026, 12, 22, 9, 59, 30, DateTimeKind.Unspecified);
    }

    private sealed class NoPropertiesValue
    {
    }

    [Fact]
    public void Diagnostics_reads_numeric_value_from_pi_value()
    {
        Assert.Equal(12.5, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = 12.5 }));
        Assert.Equal(42.0, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = 42 }));          // целое (VT_I4 и т.п.)
        Assert.Equal(0.0, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = 0 }));
        Assert.Equal(-3.25, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = -3.25d }));
        Assert.Equal(7.5, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = 7.5m }));
        Assert.Equal(1.5, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = "1.5" }));        // строка с точкой
        Assert.Equal(2.25, PiDiagnostics.ReadNumericValue(new FakePiValue { Value = "2.25" }));

        // null/DBNull в свойстве Value — «значения нет», а не ошибка.
        Assert.Null(PiDiagnostics.ReadNumericValue(new FakePiValue { Value = null }));
        Assert.Null(PiDiagnostics.ReadNumericValue(new FakePiValue { Value = DBNull.Value }));

        // Отсутствие свойства Value — ошибка (как в legacy путь упадёт в ошибку чтения).
        Assert.ThrowsAny<Exception>(() => PiDiagnostics.ReadNumericValue(new NoPropertiesValue()));
        Assert.Throws<ArgumentNullException>(() => PiDiagnostics.ReadNumericValue(null!));
    }

    [Fact]
    public void Diagnostics_prefers_TimeStamp_then_falls_back_to_Timestamp()
    {
        var ts = new DateTime(2026, 12, 22, 9, 59, 30, DateTimeKind.Unspecified);

        // Основное свойство PIValue.TimeStamp.
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = ts, Timestamp = ts.AddHours(3) }, "TimeStamp", "Timestamp"));

        // TimeStamp отсутствует → запасное Timestamp.
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(new FakePiValue { Timestamp = ts }, "TimeStamp", "Timestamp"));

        // TimeStamp = null → запасное Timestamp.
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = null, Timestamp = ts }, "TimeStamp", "Timestamp"));

        // TimeStamp есть, но не преобразуется в дату → пробуем Timestamp.
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = "не дата", Timestamp = ts }, "TimeStamp", "Timestamp"));

        // Геттер TimeStamp бросает → запасное Timestamp.
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(new ThrowingTimeStampValue(), "TimeStamp", "Timestamp"));

        // Ни одного свойства/ни одного пригодного значения → null (время архива неизвестно).
        Assert.Null(PiDiagnostics.ReadArchiveTime(new FakePiValue(), "TimeStamp", "Timestamp"));
        Assert.Null(PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = null, Timestamp = null }, "TimeStamp", "Timestamp"));
        Assert.Null(PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = "не дата", Timestamp = "тоже не дата" }, "TimeStamp", "Timestamp"));
        Assert.Null(PiDiagnostics.ReadArchiveTime(new NoPropertiesValue(), "TimeStamp", "Timestamp"));
        Assert.Null(PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = 12345 }, "TimeStamp", "Timestamp"));
    }

    [Fact]
    public void Diagnostics_converts_archive_time_from_supported_raw_types()
    {
        var ts = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Unspecified);

        Assert.Null(PiDiagnostics.ToArchiveTime(null));
        Assert.Null(PiDiagnostics.ToArchiveTime(DBNull.Value));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime(ts));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime(new DateTimeOffset(ts, TimeSpan.FromHours(5))));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime(ts.ToOADate()));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime((decimal)ts.ToOADate()));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime("2026-12-22T10:00:00"));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime("22.12.2026 10:00:00"));
        Assert.Equal(ts, PiDiagnostics.ToArchiveTime("22.12.2026 10:00:00"));

        Assert.Null(PiDiagnostics.ToArchiveTime("мусор"));
        Assert.Null(PiDiagnostics.ToArchiveTime(""));
        Assert.Null(PiDiagnostics.ToArchiveTime(12345));
        Assert.Null(PiDiagnostics.ToArchiveTime(Array.Empty<byte>()));

        // «Пустые» значения времени архивной записи → null, а не 01.01.0001 / 30.12.1899.
        Assert.Null(PiDiagnostics.ToArchiveTime(DateTime.MinValue));
        Assert.Null(PiDiagnostics.ToArchiveTime(0.0));
        Assert.Null(PiDiagnostics.ToArchiveTime(-1.5));
        Assert.Null(PiDiagnostics.ToArchiveTime(double.NaN));
        Assert.Null(PiDiagnostics.ToArchiveTime(double.PositiveInfinity));
        Assert.Null(PiDiagnostics.ToArchiveTime(0m));
        Assert.Null(PiDiagnostics.ToArchiveTime(new DateTimeOffset(DateTime.MinValue, TimeSpan.Zero)));
        Assert.Null(PiDiagnostics.ToArchiveTime("0001-01-01T00:00:00"));
    }

    [Fact]
    public void Diagnostics_reads_archive_time_from_pi_time_object()
    {
        var ts = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Unspecified);
        var utcSeconds = new DateTimeOffset(ts, TimeSpan.FromHours(5)).ToUnixTimeSeconds();
        var expectedFromUnix = DateTimeOffset.FromUnixTimeSeconds(utcSeconds).LocalDateTime;

        // PI SDK: PIValue.TimeStamp — не DateTime, а COM-объект PITime; основной путь — LocalDate.
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(
            new FakePiValue { TimeStamp = new FakePiTime { LocalDate = ts } }, "TimeStamp", "Timestamp"));

        // LocalDate пуст → UTCSeconds (секунды Unix) переводятся в локальное время.
        Assert.Equal(expectedFromUnix, PiDiagnostics.ReadArchiveTime(
            new FakePiValue { TimeStamp = new FakePiTime { UTCSeconds = utcSeconds } }, "TimeStamp", "Timestamp"));
        Assert.Equal(expectedFromUnix, PiDiagnostics.ReadArchiveTime(
            new FakePiValue { TimeStamp = new FakePiTime { LocalDate = null, UTCSeconds = (double)utcSeconds } }, "TimeStamp", "Timestamp"));

        // UTCSeconds недоступен → UTCFileTime (Windows FILETIME).
        var fileTime = DateTimeOffset.FromUnixTimeSeconds(utcSeconds).UtcDateTime.ToFileTimeUtc();
        Assert.Equal(expectedFromUnix, PiDiagnostics.ReadArchiveTime(
            new FakePiValue { TimeStamp = new FakePiTime { LocalDate = null, UTCSeconds = null, UTCFileTime = fileTime } }, "TimeStamp", "Timestamp"));

        // В PITime ничего не читается → null, работает запасное свойство Timestamp.
        Assert.Null(PiDiagnostics.ReadArchiveTime(new FakePiValue { TimeStamp = new FakePiTime() }, "TimeStamp", "Timestamp"));
        Assert.Equal(ts, PiDiagnostics.ReadArchiveTime(
            new FakePiValue { TimeStamp = new FakePiTime(), Timestamp = ts }, "TimeStamp", "Timestamp"));

        // Прямой вызов и защита от мусора/нуля.
        Assert.Null(PiDiagnostics.TryReadPiTime(null));
        Assert.Null(PiDiagnostics.TryReadPiTime("не PITime"));
        Assert.Null(PiDiagnostics.TryReadPiTime(new FakePiTime { UTCSeconds = 0.0 }));
    }

    // =====================================================================
    // PiTrend.Read
    // =====================================================================

    [Fact]
    public void Trend_samples_evenly_spaced_inclusive_times_and_preserves_actual_archive_timestamps()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = new DateTime(2026, 12, 22, 10, 0, 0);
        var reader = new FakeReader((tag, moment) => new PiReading
        {
            Tag = tag,
            RequestedAt = moment,
            Value = (moment - from).TotalMinutes / 30.0,
            ArchiveTime = moment.AddMinutes(-7)
        });

        var series = PiTrend.Read(reader, new[] { " T1 " }, from, to, pointsPerTag: 5);

        var s = Assert.Single(series);
        Assert.Equal("T1", s.Tag);
        Assert.Null(s.Error);
        Assert.True(s.HasValues);

        var expected = new[]
        {
            new DateTime(2026, 12, 22, 8, 0, 0),
            new DateTime(2026, 12, 22, 8, 30, 0),
            new DateTime(2026, 12, 22, 9, 0, 0),
            new DateTime(2026, 12, 22, 9, 30, 0),
            new DateTime(2026, 12, 22, 10, 0, 0)
        };

        // Запрошенные времена: ровно 5 точек, равномерно, включительно from..to.
        Assert.Equal(expected, s.Points.Select(p => p.RequestedAt));
        Assert.Equal(expected[0], s.Points[0].RequestedAt);
        Assert.Equal(expected[^1], s.Points[^1].RequestedAt);

        // В читатель ушли те же запрошенные моменты и обрезанный тег.
        Assert.Equal(expected, reader.Requests.Select(r => r.Moment));
        Assert.All(reader.Requests, r => Assert.Equal("T1", r.Tag));

        // Значения.
        Assert.Equal(new double?[] { 0.0, 1.0, 2.0, 3.0, 4.0 }, s.Points.Select(p => p.Value));

        // Фактическое время архива сохраняется отдельно от запрошенного.
        Assert.Equal(expected.Select(t => (DateTime?)t.AddMinutes(-7)), s.Points.Select(p => p.Timestamp));
        Assert.All(s.Points, p => Assert.NotEqual(p.RequestedAt, p.Timestamp));
    }

    [Fact]
    public void Trend_default_is_120_points_per_tag_over_full_hour()
    {
        var from = new DateTime(2026, 12, 22, 12, 0, 0);
        var to = new DateTime(2026, 12, 22, 13, 0, 0);
        var reader = new FakeReader((tag, moment) => new PiReading
        {
            Tag = tag,
            RequestedAt = moment,
            Value = 1.0,
            ArchiveTime = moment
        });

        // pointsPerTag не передан → значение по умолчанию 120.
        var series = PiTrend.Read(reader, new[] { "T1" }, from, to);

        var s = Assert.Single(series);
        Assert.Null(s.Error);
        Assert.Equal(120, s.Points.Count);
        Assert.Equal(120, reader.Requests.Count);
        Assert.Equal(from, s.Points[0].RequestedAt);
        Assert.Equal(to, s.Points[^1].RequestedAt);

        var times = s.Points.Select(p => p.RequestedAt).ToList();
        Assert.Equal(120, times.Distinct().Count());
        Assert.Equal(times.OrderBy(t => t), times);

        // Равномерность: шаг ≈ 1 час / 119 (отклонение не больше тика).
        var exactStep = (to - from).Ticks / 119.0;
        for (var i = 1; i < times.Count; i++)
        {
            var step = (times[i] - times[i - 1]).Ticks;
            Assert.True(Math.Abs(step - exactStep) <= 1.0, $"Шаг {i}: {step} тиков, ожидалось ~{exactStep}");
        }
    }

    [Fact]
    public void Trend_dedupes_trims_and_skips_blank_tags_preserving_order()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0, ArchiveTime = moment });
        var progress = new List<(int Done, int Total)>();

        var series = PiTrend.Read(
            reader,
            new[] { " T1 ", "t1", "", "   ", null!, "T2", "t1", "T2", "T3" },
            from, to, pointsPerTag: 3,
            progress: (done, total) => progress.Add((done, total)));

        Assert.Equal(new[] { "T1", "T2", "T3" }, series.Select(s => s.Tag));
        Assert.All(series, s => { Assert.Null(s.Error); Assert.Equal(3, s.Points.Count); });
        Assert.Equal(3, reader.Requests.Count(r => r.Tag == "T1"));
        Assert.Equal(3, reader.Requests.Count(r => r.Tag == "T2"));
        Assert.Equal(3, reader.Requests.Count(r => r.Tag == "T3"));
        Assert.Equal(9, reader.Requests.Count);
        Assert.Equal(new[] { (1, 3), (2, 3), (3, 3) }, progress);
    }

    [Fact]
    public void Trend_empty_tag_list_returns_empty_without_requests_or_progress()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 });
        var progress = new List<(int, int)>();

        var series = PiTrend.Read(reader, Array.Empty<string>(), from, from.AddHours(1), progress: (d, t) => progress.Add((d, t)));
        var blanks = PiTrend.Read(reader, new[] { "", "   ", null! }, from, from.AddHours(1), progress: (d, t) => progress.Add((d, t)));

        Assert.Empty(series);
        Assert.Empty(blanks);
        Assert.Empty(reader.Requests);
        Assert.Empty(progress);
    }

    [Fact]
    public void Trend_partial_errors_stop_only_failing_tag_and_keep_earlier_points()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);
        var attempts = new Dictionary<string, int>();
        var reader = new FakeReader((tag, moment) =>
        {
            var n = attempts.GetValueOrDefault(tag) + 1;
            attempts[tag] = n;
            return tag switch
            {
                "T_GOOD" => new PiReading { Tag = tag, RequestedAt = moment, Value = n * 10.0, ArchiveTime = moment.AddMinutes(-1) },
                "T_MIDERR" => n <= 2
                    ? new PiReading { Tag = tag, RequestedAt = moment, Value = n * 1.0, ArchiveTime = moment }
                    : new PiReading { Tag = tag, RequestedAt = moment, Error = "PI: тег заблокирован" },
                "T_THROW" => n == 1
                    ? new PiReading { Tag = tag, RequestedAt = moment, Value = 5.0, ArchiveTime = moment.AddSeconds(-5) }
                    : throw new InvalidOperationException("boom"),
                "T_FIRSTERR" => new PiReading { Tag = tag, RequestedAt = moment, Error = "тег не найден: T_FIRSTERR" },
                _ => throw new InvalidOperationException("неожиданный тег " + tag)
            };
        });
        var progress = new List<(int Done, int Total)>();

        var series = PiTrend.Read(
            reader,
            new[] { "T_GOOD", "T_MIDERR", "T_FIRSTERR", "T_THROW" },
            from, to, pointsPerTag: 4,
            progress: (done, total) => progress.Add((done, total)));

        Assert.Equal(new[] { "T_GOOD", "T_MIDERR", "T_FIRSTERR", "T_THROW" }, series.Select(s => s.Tag));

        // Здоровый тег прочитан полностью.
        var good = series[0];
        Assert.Null(good.Error);
        Assert.Equal(4, good.Points.Count);
        Assert.Equal(new double?[] { 10.0, 20.0, 30.0, 40.0 }, good.Points.Select(p => p.Value));
        Assert.All(good.Points, p => Assert.NotNull(p.Timestamp));
        Assert.Equal(4, reader.Requests.Count(r => r.Tag == "T_GOOD"));

        // Ошибка в PiReading на 3-й точке: 2 точки сохранены, 3-й запрос — ошибка, 4-го не было.
        var mid = series[1];
        Assert.Equal("PI: тег заблокирован", mid.Error);
        Assert.Equal(2, mid.Points.Count);
        Assert.Equal(new double?[] { 1.0, 2.0 }, mid.Points.Select(p => p.Value));
        Assert.Equal(from, mid.Points[0].RequestedAt);
        Assert.Equal(from.AddTicks((to - from).Ticks / 3), mid.Points[1].RequestedAt);
        Assert.Equal(3, reader.Requests.Count(r => r.Tag == "T_MIDERR"));
        Assert.True(mid.HasValues);

        // Ошибка на первой же точке: точек нет, тег не читался дальше.
        var firstErr = series[2];
        Assert.Equal("тег не найден: T_FIRSTERR", firstErr.Error);
        Assert.Empty(firstErr.Points);
        Assert.False(firstErr.HasValues);
        Assert.Single(reader.Requests.Where(r => r.Tag == "T_FIRSTERR"));

        // Исключение читателя на 2-й точке: первая точка сохранена, ошибка в Error, остальные теги не затронуты.
        var thrower = series[3];
        Assert.Equal("boom", thrower.Error);
        var point = Assert.Single(thrower.Points);
        Assert.Equal(from, point.RequestedAt);
        Assert.Equal(5.0, point.Value);
        Assert.Equal(from.AddSeconds(-5), point.Timestamp);
        Assert.Equal(2, reader.Requests.Count(r => r.Tag == "T_THROW"));
        Assert.Equal(2, attempts["T_THROW"]);

        // Всего запросов: 4 (good) + 3 (mid) + 1 (firstErr) + 2 (throw) = 10.
        Assert.Equal(10, reader.Requests.Count);

        // Прогресс сообщает о каждом завершённом теге, включая завершившиеся ошибкой.
        Assert.Equal(new[] { (1, 4), (2, 4), (3, 4), (4, 4) }, progress);
    }

    [Fact]
    public void Trend_keeps_points_without_value_or_timestamp_without_treating_them_as_errors()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(30);
        var call = 0;
        var reader = new FakeReader((tag, moment) =>
        {
            call++;
            if (tag == "T_NOVALUE")
                return new PiReading { Tag = tag, RequestedAt = moment, Value = null, ArchiveTime = null };
            return call == 1
                // Значения нет, но фактическое время архива читатель вернул.
                ? new PiReading { Tag = tag, RequestedAt = moment, Value = null, ArchiveTime = moment.AddSeconds(-2) }
                // Значение есть, время архива не вернули — Timestamp остаётся null, запрошенное время не подставляется.
                : new PiReading { Tag = tag, RequestedAt = moment, Value = call * 1.5, ArchiveTime = null };
        });

        var series = PiTrend.Read(reader, new[] { "T_MIXED", "T_NOVALUE" }, from, to, pointsPerTag: 3);

        var mixed = series[0];
        Assert.Null(mixed.Error);
        Assert.Equal(3, mixed.Points.Count);
        Assert.Null(mixed.Points[0].Value);
        Assert.Equal(from.AddSeconds(-2), mixed.Points[0].Timestamp); // фактическое время, не запрошенное
       Assert.Equal(3.0, mixed.Points[1].Value);
        Assert.Null(mixed.Points[1].Timestamp); // время архива неизвестно → null
        Assert.Equal(4.5, mixed.Points[2].Value);
        Assert.Null(mixed.Points[2].Timestamp);
        Assert.True(mixed.HasValues);
        Assert.Equal(from, mixed.Points[0].RequestedAt);
        Assert.Equal(to, mixed.Points[2].RequestedAt);

        var noValue = series[1];
        Assert.Null(noValue.Error); // отсутствие значения — не ошибка тега
        Assert.Equal(3, noValue.Points.Count);
        Assert.All(noValue.Points, p => { Assert.Null(p.Value); Assert.Null(p.Timestamp); });
        Assert.False(noValue.HasValues);
        Assert.Equal(new[] { from, from.AddMinutes(15), to }, noValue.Points.Select(p => p.RequestedAt));
    }

    [Fact]
    public void Trend_clamps_points_and_expands_non_positive_range_like_legacy()
    {
        var t = new DateTime(2026, 12, 22, 8, 0, 0);
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0, ArchiveTime = moment });

        // pointsPerTag < 2 → 2 точки (from и to).
        var two = PiTrend.Read(reader, new[] { "A" }, t, t.AddMinutes(20), pointsPerTag: 1);
        var s2 = Assert.Single(two);
        Assert.Equal(2, s2.Points.Count);
        Assert.Equal(t, s2.Points[0].RequestedAt);
        Assert.Equal(t.AddMinutes(20), s2.Points[1].RequestedAt);
        var zero = PiTrend.Read(reader, new[] { "A" }, t, t.AddMinutes(20), pointsPerTag: 0);
        Assert.Equal(2, Assert.Single(zero).Points.Count);
        var negative = PiTrend.Read(reader, new[] { "A" }, t, t.AddMinutes(20), pointsPerTag: -5);
        Assert.Equal(2, Assert.Single(negative).Points.Count);

        // to <= from → окно в час от from (как PiTrend.Collect в v2.2.1).
        var expanded = PiTrend.Read(reader, new[] { "B" }, t, t, pointsPerTag: 3);
        var s3 = Assert.Single(expanded);
        Assert.Equal(new[] { t, t.AddMinutes(30), t.AddHours(1) }, s3.Points.Select(p => p.RequestedAt));

        var backwards = PiTrend.Read(reader, new[] { "C" }, t, t.AddHours(-2), pointsPerTag: 2);
        var s4 = Assert.Single(backwards);
        Assert.Equal(new[] { t, t.AddHours(1) }, s4.Points.Select(p => p.RequestedAt));
    }

    [Fact]
    public void Trend_cancellation_throws_and_stops_requests()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);

        // Отмена до начала — ни одного запроса, прогресса нет.
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1 });
            var progress = new List<(int, int)>();
            Assert.ThrowsAny<OperationCanceledException>(() =>
            {
                PiTrend.Read(reader, new[] { "T1", "T2" }, from, to, pointsPerTag: 4,
                    progress: (d, t) => progress.Add((d, t)), cancellationToken: cts.Token);
            });
            Assert.Empty(reader.Requests);
            Assert.Empty(progress);
        }

        // Отмена во время второго тега: первый завершён и попал в progress, второй прерван.
        using (var cts = new CancellationTokenSource())
        {
            var calls = 0;
            var progress = new List<(int Done, int Total)>();
            var reader = new FakeReader((tag, moment) =>
            {
                calls++;
                if (tag == "T2" && calls == 6) cts.Cancel(); // 4 точки T1 + 2-я точка T2
                return new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0, ArchiveTime = moment };
            });
            Assert.ThrowsAny<OperationCanceledException>(() =>
            {
                PiTrend.Read(reader, new[] { "T1", "T2" }, from, to, pointsPerTag: 4,
                    progress: (d, t) => progress.Add((d, t)), cancellationToken: cts.Token);
            });
            // T1 — 4 запроса; T2 — 2 запроса (на втором отменили; следующая итерация упёрлась в токен).
            Assert.Equal(6, calls);
            Assert.Equal(4, reader.Requests.Count(r => r.Tag == "T1"));
            Assert.Equal(2, reader.Requests.Count(r => r.Tag == "T2"));
            Assert.Equal(new[] { (1, 2) }, progress); // T2 не завершён — прогресса по нему нет
        }
    }

    // =====================================================================
    // PiReadingService.ReadBoundaryAsync
    // =====================================================================

    [Fact]
    public async Task Boundary_reads_unique_keys_in_first_seen_order_and_uses_reader_provider_name()
    {
        var t1 = T0;
        var t2 = T0.AddHours(1);
        var keys = new[]
        {
            new PiReadKey(" T1 ", t1),
            new PiReadKey("t1", t1),   // дубликат по нормализованному тегу и моменту
            new PiReadKey("T2", t2),
            new PiReadKey("t1", t2),   // тот же тег, другой момент — отдельный ключ
            new PiReadKey("T3", t1),
            new PiReadKey(" t2 ", t2), // дубликат T2
            new PiReadKey("T1", t1)    // дубликат T1
        };
        var reader = new FakeReader((tag, moment) => new PiReading
        {
            // Читатель вернул другие Tag/RequestedAt — результат сервиса обязан
            // соответствовать запрошенному ключу (иначе кэш/диагностика разъедутся).
            Tag = "другой-тег",
            RequestedAt = moment.AddDays(3),
            Value = tag == "T1" ? 1.5 : 2.5,
            ArchiveTime = moment.AddMinutes(-4)
        }, providerName: "Fake Reader v2");
        var provider = new FakeProvider(() => (reader, "fake ready"), name: "Fake Factory");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadBoundaryAsync(keys, progress);

        // Provider — имя фактического читателя; ProviderLog — лог фабрики.
        Assert.Equal("Fake Reader v2", result.Provider);
        Assert.Equal("fake ready", result.ProviderLog);
        Assert.True(result.Available);

        var list = result.Readings.ToList();
        Assert.Equal(4, list.Count);
        Assert.Equal(new[] { ("T1", t1), ("T2", t2), ("T1", t2), ("T3", t1) }, list.Select(r => (r.Tag, r.RequestedAt)));
        Assert.All(list, r => { Assert.True(r.Ok); Assert.Null(r.Error); });
        Assert.Equal(new double?[] { 1.5, 2.5, 1.5, 2.5 }, list.Select(r => r.Value));
        Assert.All(list, r => Assert.Equal(r.RequestedAt.AddMinutes(-4), r.ArchiveTime));

        // В читатель ушли только уникальные ключи, в порядке первого появления, с обрезанными тегами.
        Assert.Equal(new[] { ("T1", t1), ("T2", t2), ("T1", t2), ("T3", t1) }, reader.Requests);
        Assert.Equal(1, provider.CreateCount);
        Assert.Equal(1, reader.DisposeCount);
        Assert.Equal(4, result.ValueCount);
        Assert.Equal(0, result.ErrorCount);

        Assert.Equal(
            new[] { new PiProgress(1, 4, "T1"), new PiProgress(2, 4, "T2"), new PiProgress(3, 4, "T1"), new PiProgress(4, 4, "T3") },
            progress.Items);
    }

    [Fact]
    public async Task Boundary_returns_values_null_values_and_errors_individually()
    {
        var t = T0;
        var keys = new[]
        {
            new PiReadKey("GOOD", t),
            new PiReadKey("ZERO", t),
            new PiReadKey("NULLVAL", t),
            new PiReadKey("NO_TS", t),
            new PiReadKey("ERR", t),
            new PiReadKey("THROW", t),
            new PiReadKey("NULLREAD", t),
            new PiReadKey("   ", t),
            new PiReadKey("", t) // дубликат пустого ключа
        };
        var reader = new FakeReader((tag, moment) => tag switch
        {
            "GOOD" => new PiReading { Tag = tag, RequestedAt = moment, Value = 12.5, ArchiveTime = moment.AddMinutes(-6) },
            "ZERO" => new PiReading { Tag = tag, RequestedAt = moment, Value = 0, ArchiveTime = moment },
            "NULLVAL" => new PiReading { Tag = tag, RequestedAt = moment, Value = null, ArchiveTime = null },
            "NO_TS" => new PiReading { Tag = tag, RequestedAt = moment, Value = 7.25, ArchiveTime = null },
            "ERR" => new PiReading { Tag = tag, RequestedAt = moment, Error = "тег не найден: ERR" },
            "THROW" => throw new InvalidOperationException("boom"),
            "NULLREAD" => null!,
            _ => throw new InvalidOperationException("неожиданный запрос: " + tag)
        });
        var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadBoundaryAsync(keys, progress);

        Assert.True(result.Available);
        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal("ok", result.ProviderLog);

        var list = result.Readings.ToList();
        Assert.Equal(8, list.Count);
        Assert.Equal(new[] { "GOOD", "ZERO", "NULLVAL", "NO_TS", "ERR", "THROW", "NULLREAD", "" }, list.Select(r => r.Tag));
        Assert.All(list, r => Assert.Equal(t, r.RequestedAt));

        // GOOD: значение и фактическое время архива.
        Assert.True(list[0].Ok);
        Assert.True(list[0].HasValue);
        Assert.Equal(12.5, list[0].Value);
        Assert.Equal(t.AddMinutes(-6), list[0].ArchiveTime);

        // ZERO: ноль — валидное значение.
        Assert.True(list[1].Ok);
        Assert.True(list[1].HasValue);
        Assert.Equal(0.0, list[1].Value);
        Assert.Equal(t, list[1].ArchiveTime);

        // NULLVAL: успешное чтение, значения нет; время архива не выдумывается.
        Assert.True(list[2].Ok);
        Assert.False(list[2].HasValue);
        Assert.Null(list[2].Value);
        Assert.Null(list[2].ArchiveTime);
        Assert.Null(list[2].ArchiveAge);

        // NO_TS: значение есть, время архива не вернули → null, а не RequestedAt.
        Assert.True(list[3].Ok);
        Assert.Equal(7.25, list[3].Value);
        Assert.Null(list[3].ArchiveTime);
        Assert.Null(list[3].ArchiveAge);
        Assert.Equal(t, list[3].EffectiveTime);

        // ERR: ошибка из PiReading сохраняется как есть.
        Assert.False(list[4].Ok);
        Assert.Equal("тег не найден: ERR", list[4].Error);
        Assert.Null(list[4].Value);
        Assert.Null(list[4].ArchiveTime);

        // THROW: неожиданное исключение читателя превращается в ошибку ключа, не роняя остальные.
        Assert.False(list[5].Ok);
        Assert.Equal("boom", list[5].Error);
        Assert.Null(list[5].Value);

        // NULLREAD: читатель вернул null вместо PiReading — ошибка ключа.
        Assert.False(list[6].Ok);
        Assert.False(string.IsNullOrWhiteSpace(list[6].Error));
        Assert.Null(list[6].Value);
        Assert.Null(list[6].ArchiveTime);

        // Пустой тег: ошибка «тег не задан», читатель не вызывается; дубликат пустого ключа схлопнут.
        Assert.False(list[7].Ok);
        Assert.Equal("тег не задан", list[7].Error);
        Assert.Equal("", list[7].Tag);
        Assert.Equal(t, list[7].RequestedAt);

        Assert.Equal(new[] { "GOOD", "ZERO", "NULLVAL", "NO_TS", "ERR", "THROW", "NULLREAD" }, reader.Requests.Select(r => r.Tag));
        Assert.Equal(7, reader.Requests.Count);
        Assert.Equal(3, result.ValueCount); // GOOD, ZERO, NO_TS
        Assert.Equal(4, result.ErrorCount); // ERR, THROW, NULLREAD, пустой тег
        Assert.Equal(1, reader.DisposeCount);

        // Прогресс отчитывается по каждому завершённому ключу, включая ошибочные и пустой.
        Assert.Equal(8, progress.Items.Count);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => new PiProgress(i, 8, list[i - 1].Tag)), progress.Items);
    }

    [Fact]
    public async Task Boundary_without_provider_or_with_failed_factory_is_unavailable()
    {
        var keys = new[] { new PiReadKey("T1", T0) };

        // Сервис без провайдера.
        var progress = new SyncProgress<PiProgress>();
        var r1 = await new PiReadingService(null).ReadBoundaryAsync(keys, progress);
        Assert.Null(r1.Provider);
        Assert.False(r1.Available);
        Assert.Equal(PiReadingService.NoProviderLog, r1.ProviderLog);
        Assert.False(string.IsNullOrWhiteSpace(r1.ProviderLog));
        Assert.Empty(r1.Readings);
        Assert.Equal(0, r1.ValueCount);
        Assert.Equal(0, r1.ErrorCount);
        Assert.Empty(progress.Items);

        // Провайдер есть, но фабрика вернула null и причину.
        var provider = new FakeProvider(
            () => (null, "AF SDK: нет сборки; PI SDK COM: не зарегистрирован"),
            name: "PI");
        var r2 = await new PiReadingService(provider).ReadBoundaryAsync(keys);
        Assert.Null(r2.Provider);
        Assert.False(r2.Available);
        Assert.Equal("AF SDK: нет сборки; PI SDK COM: не зарегистрирован", r2.ProviderLog);
        Assert.Empty(r2.Readings);
        Assert.Equal(1, provider.CreateCount);
    }

    [Fact]
    public async Task Boundary_factory_exception_is_reported_as_unavailable_not_thrown()
    {
        var provider = new FakeProvider(() => throw new InvalidOperationException("factory boom"), name: "PI");

        var result = await new PiReadingService(provider).ReadBoundaryAsync(new[] { new PiReadKey("T1", T0) });

        Assert.Null(result.Provider);
        Assert.False(result.Available);
        Assert.Empty(result.Readings);
        Assert.Contains("factory boom", result.ProviderLog);
        Assert.Contains("PI", result.ProviderLog);
    }

    [Fact]
    public async Task Boundary_empty_key_list_with_available_provider_returns_empty_available_result()
    {
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1 });
        var provider = new FakeProvider(() => (reader, "ok"));
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadBoundaryAsync(Array.Empty<PiReadKey>(), progress);

        Assert.True(result.Available);
        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal("ok", result.ProviderLog);
        Assert.Empty(result.Readings);
        Assert.Empty(progress.Items);
        Assert.Empty(reader.Requests);
        Assert.Equal(1, reader.DisposeCount);
    }

    [Fact]
    public async Task Boundary_cancelled_before_start_throws_and_never_calls_factory()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1 });
        var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PiReadingService(provider).ReadBoundaryAsync(new[] { new PiReadKey("T1", T0) }, null, cts.Token));

        Assert.Equal(0, provider.CreateCount);
        Assert.Empty(reader.Requests);
        Assert.Equal(0, reader.DisposeCount);
    }

    [Fact]
    public async Task Boundary_cancellation_during_reads_stops_remaining_keys_and_disposes_reader()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        var reader = new FakeReader((tag, moment) =>
        {
            calls++;
            cts.Cancel(); // отмена пришла, пока читался первый ключ
            return new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0, ArchiveTime = moment };
        });
        var provider = new FakeProvider(() => (reader, "ok"));
        var progress = new SyncProgress<PiProgress>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PiReadingService(provider).ReadBoundaryAsync(
                new[] { new PiReadKey("T1", T0), new PiReadKey("T2", T0), new PiReadKey("T3", T0) }, progress, cts.Token));

        Assert.Equal(1, calls);
        Assert.Equal(new[] { ("T1", T0) }, reader.Requests);
        Assert.Equal(1, reader.DisposeCount);
        Assert.Equal(new[] { new PiProgress(1, 3, "T1") }, progress.Items);
    }

    [Fact]
    public async Task Boundary_factory_and_reads_execute_in_background()
    {
        using var factoryEntered = new ManualResetEventSlim(false);
        using var releaseFactory = new ManualResetEventSlim(false);
        using var readEntered = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        try
        {
            var reader = new FakeReader((tag, moment) =>
            {
                readEntered.Set();
                releaseRead.Wait(TimeSpan.FromSeconds(10));
                return new PiReading { Tag = tag, RequestedAt = moment, Value = 3.0, ArchiveTime = moment };
            });
            var provider = new FakeProvider(() =>
            {
                factoryEntered.Set();
                releaseFactory.Wait(TimeSpan.FromSeconds(10));
                return (reader, "ok");
            }, name: "Fake Factory");
            var service = new PiReadingService(provider);

            var task = service.ReadBoundaryAsync(new[] { new PiReadKey("T1", T0) });

            // Вызов вернулся сразу: фабрика ещё заблокирована → она не выполнялась синхронно у вызывающего.
            Assert.True(factoryEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(task.IsCompleted);
            releaseFactory.Set();

            // Чтение тоже идёт в фоне: задача не завершена, пока читатель заблокирован.
            Assert.True(readEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(task.IsCompleted);
            releaseRead.Set();

            var result = await task;
            Assert.Equal("Fake Reader", result.Provider);
            Assert.Equal("ok", result.ProviderLog);
            var reading = Assert.Single(result.Readings);
            Assert.Equal(3.0, reading.Value);
            Assert.Equal(T0, reading.ArchiveTime);
            Assert.Equal(1, reader.DisposeCount);
        }
        finally
        {
            releaseFactory.Set();
            releaseRead.Set();
        }
    }

    // =====================================================================
    // PiReadingService.ReadTrendAsync
    // =====================================================================

    [Fact]
    public async Task Trend_service_reads_unique_tags_reports_progress_and_disposes_reader()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(45);
        var reader = new FakeReader((tag, moment) => new PiReading
        {
            Tag = tag,
            RequestedAt = moment,
            Value = tag == "T1" ? 1.0 : tag == "T2" ? 2.0 : 3.0,
            ArchiveTime = moment.AddSeconds(-30)
        }, providerName: "Fake Reader");
        var provider = new FakeProvider(() => (reader, "factory said ok"), name: "Fake Factory");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadTrendAsync(
            new[] { " T1 ", "t1", "T2", "", "T3", "T2" }, from, to, pointsPerTag: 4, progress: progress);

        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal("factory said ok", result.ProviderLog);
        Assert.True(result.Available);
        Assert.Equal(new[] { "T1", "T2", "T3" }, result.Series.Select(s => s.Tag));
        Assert.All(result.Series, s => { Assert.Null(s.Error); Assert.Equal(4, s.Points.Count); });
        Assert.Equal(1, provider.CreateCount);
        Assert.Equal(12, reader.Requests.Count);
        Assert.Equal(4, reader.Requests.Count(r => r.Tag == "T1"));
        Assert.Equal(4, reader.Requests.Count(r => r.Tag == "T2"));
        Assert.Equal(4, reader.Requests.Count(r => r.Tag == "T3"));
        Assert.Equal(new double?[] { 1.0, 1.0, 1.0, 1.0 }, result.Series[0].Points.Select(p => p.Value));
        Assert.Equal(new double?[] { 2.0, 2.0, 2.0, 2.0 }, result.Series[1].Points.Select(p => p.Value));
        Assert.Equal(new double?[] { 3.0, 3.0, 3.0, 3.0 }, result.Series[2].Points.Select(p => p.Value));

        // Запрошенные времена равномерны и включают границы; фактические — из читателя (момент − 30 с).
        Assert.All(result.Series, s =>
        {
            Assert.Equal(from, s.Points[0].RequestedAt);
            Assert.Equal(to, s.Points[^1].RequestedAt);
            Assert.All(s.Points, p => Assert.Equal(p.RequestedAt.AddSeconds(-30), p.Timestamp));
        });
        Assert.Equal(new[] { from, from.AddMinutes(15), from.AddMinutes(30), to }, result.Series[0].Points.Select(p => p.RequestedAt));

        Assert.Equal(12, result.ValueCount);
        Assert.Equal(
            new[] { new PiProgress(1, 3, "T1"), new PiProgress(2, 3, "T2"), new PiProgress(3, 3, "T3") },
            progress.Items);
        Assert.Equal(1, reader.DisposeCount);
    }

    [Fact]
    public async Task Trend_service_partial_tag_error_does_not_break_other_tags()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(30);
        var counts = new Dictionary<string, int>();
        var reader = new FakeReader((tag, moment) =>
        {
            var n = counts.GetValueOrDefault(tag) + 1;
            counts[tag] = n;
            if (tag == "T_BAD" && n >= 2)
                return new PiReading { Tag = tag, RequestedAt = moment, Error = "нет связи с PI" };
            if (tag == "T_THROW")
                throw new InvalidOperationException("boom");
            return new PiReading { Tag = tag, RequestedAt = moment, Value = n, ArchiveTime = moment };
        });
        var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadTrendAsync(
            new[] { "T_OK", "T_BAD", "T_THROW", "T_OK2" }, from, to, pointsPerTag: 3, progress: progress);

        Assert.True(result.Available);
        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal(new[] { "T_OK", "T_BAD", "T_THROW", "T_OK2" }, result.Series.Select(s => s.Tag));

        var ok = result.Series[0];
        Assert.Null(ok.Error);
        Assert.Equal(new double?[] { 1.0, 2.0, 3.0 }, ok.Points.Select(p => p.Value));

        var bad = result.Series[1];
        Assert.Equal("нет связи с PI", bad.Error);
        var badPoint = Assert.Single(bad.Points);
        Assert.Equal(from, badPoint.RequestedAt);
        Assert.Equal(1.0, badPoint.Value);
        Assert.Equal(2, counts["T_BAD"]); // 2-я точка — ошибка, дальше тег не читался

        var thrower = result.Series[2];
        Assert.Equal("boom", thrower.Error);
        Assert.Empty(thrower.Points);
        Assert.Equal(1, counts["T_THROW"]);

        var ok2 = result.Series[3];
        Assert.Null(ok2.Error);
        Assert.Equal(new double?[] { 1.0, 2.0, 3.0 }, ok2.Points.Select(p => p.Value));
        Assert.Equal(3, ok2.Points.Count);

        Assert.Equal(7, result.ValueCount); // 3 + 1 + 0 + 3
        Assert.Equal(
            new[] { new PiProgress(1, 4, "T_OK"), new PiProgress(2, 4, "T_BAD"), new PiProgress(3, 4, "T_THROW"), new PiProgress(4, 4, "T_OK2") },
            progress.Items);
        Assert.Equal(1, provider.CreateCount);
        Assert.Equal(1, reader.DisposeCount);
    }

    [Fact]
    public async Task Trend_service_caps_unique_tags_at_24_preserving_order()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(10);
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0, ArchiveTime = moment });
        var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
        var tags = new List<string> { " T00 ", "t00" };
        for (var i = 1; i < 30; i++) tags.Add($"T{i:00}");
        tags.Add("T00");
        tags.Add("t24");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadTrendAsync(tags, from, to, pointsPerTag: 2, progress: progress);

        Assert.Equal(24, PiReadingService.MaxTrendTags);
        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal(24, result.Series.Count);
        Assert.Equal(Enumerable.Range(0, 24).Select(i => $"T{i:00}"), result.Series.Select(s => s.Tag));
        Assert.Equal(24, reader.Requests.Select(r => r.Tag).Distinct().Count());
        Assert.DoesNotContain(reader.Requests, r => r.Tag == "T24" || r.Tag == "T25" || r.Tag == "T29");
        Assert.Equal(48, reader.Requests.Count);
        Assert.Equal(24, progress.Items.Count);
        Assert.Equal(new PiProgress(1, 24, "T00"), progress.Items[0]);
        Assert.Equal(new PiProgress(24, 24, "T23"), progress.Items[^1]);
        Assert.All(result.Series, s => Assert.Null(s.Error));
        Assert.Equal(1, reader.DisposeCount);
    }

    [Fact]
    public async Task Trend_without_provider_or_with_failed_factory_is_unavailable()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);
        var tags = new[] { "T1", "T2" };

        // Сервис без провайдера.
        var progress = new SyncProgress<PiProgress>();
        var r1 = await new PiReadingService(null).ReadTrendAsync(tags, from, to, progress: progress);
        Assert.Null(r1.Provider);
        Assert.False(r1.Available);
        Assert.Equal(PiReadingService.NoProviderLog, r1.ProviderLog);
        Assert.False(string.IsNullOrWhiteSpace(r1.ProviderLog));
        Assert.Empty(r1.Series);
        Assert.Equal(0, r1.ValueCount);
        Assert.Empty(progress.Items);

        // Провайдер есть, но фабрика вернула null и причину.
        var provider = new FakeProvider(
            () => (null, "AF SDK: нет сборки; PI SDK COM: PISDK.PISDK не зарегистрирован"),
            name: "PI");
        var r2 = await new PiReadingService(provider).ReadTrendAsync(tags, from, to);
        Assert.Null(r2.Provider);
        Assert.False(r2.Available);
        Assert.Equal("AF SDK: нет сборки; PI SDK COM: PISDK.PISDK не зарегистрирован", r2.ProviderLog);
        Assert.Empty(r2.Series);
        Assert.Equal(1, provider.CreateCount);
    }

    [Fact]
    public async Task Trend_factory_exception_is_reported_as_unavailable_not_thrown()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var provider = new FakeProvider(() => throw new InvalidOperationException("factory boom"), name: "PI");

        var result = await new PiReadingService(provider).ReadTrendAsync(new[] { "T1" }, from, from.AddHours(1));

        Assert.Null(result.Provider);
        Assert.False(result.Available);
        Assert.Empty(result.Series);
        Assert.Contains("factory boom", result.ProviderLog);
    }

    [Fact]
    public async Task Trend_service_cancellation_disposes_reader_and_throws()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);

        // Отмена до старта: фабрика не вызывается, читатель не создаётся.
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1 });
            var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new PiReadingService(provider).ReadTrendAsync(new[] { "T1" }, from, to, 4, null, cts.Token));
            Assert.Equal(0, provider.CreateCount);
            Assert.Equal(0, reader.DisposeCount);
        }

        // Отмена во время второго тега: читатель освобождён, прогресс только по завершённому тегу.
        using (var cts = new CancellationTokenSource())
        {
            var calls = 0;
            var progress = new SyncProgress<PiProgress>();
            var reader = new FakeReader((tag, moment) =>
            {
                calls++;
                if (tag == "T2" && calls == 5) cts.Cancel(); // 4 точки T1 + 1-я точка T2 → отмена; следующая точка упрётся в токен
                return new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0, ArchiveTime = moment };
            });
            var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new PiReadingService(provider).ReadTrendAsync(new[] { "T1", "T2", "T3" }, from, to, pointsPerTag: 4, progress: progress, ct: cts.Token));

            Assert.Equal(5, calls);
            Assert.Equal(4, reader.Requests.Count(r => r.Tag == "T1"));
            Assert.Equal(1, reader.Requests.Count(r => r.Tag == "T2"));
            Assert.DoesNotContain(reader.Requests, r => r.Tag == "T3");
            Assert.Equal(1, reader.DisposeCount);
            Assert.Equal(new[] { new PiProgress(1, 3, "T1") }, progress.Items);
        }
    }

    [Fact]
    public async Task Trend_factory_and_reads_execute_in_background()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        using var factoryEntered = new ManualResetEventSlim(false);
        using var releaseFactory = new ManualResetEventSlim(false);
        using var readEntered = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        try
        {
            var reader = new FakeReader((tag, moment) =>
            {
                readEntered.Set();
                releaseRead.Wait(TimeSpan.FromSeconds(10));
                return new PiReading { Tag = tag, RequestedAt = moment, Value = 3.0, ArchiveTime = moment };
            });
            var provider = new FakeProvider(() =>
            {
                factoryEntered.Set();
                releaseFactory.Wait(TimeSpan.FromSeconds(10));
                return (reader, "ok");
            }, name: "Fake Factory");
            var service = new PiReadingService(provider);

            var task = service.ReadTrendAsync(new[] { "T1" }, from, from.AddMinutes(8), pointsPerTag: 3);

            // Вызов вернулся сразу, фабрика ещё заблокирована → создание ридера в фоне.
            Assert.True(factoryEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(task.IsCompleted);
            releaseFactory.Set();

            // Чтение тоже в фоне: задача не завершена, пока читатель заблокирован.
            Assert.True(readEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(task.IsCompleted);
            releaseRead.Set();

            var result = await task;
            Assert.Equal("Fake Reader", result.Provider);
            Assert.Equal("ok", result.ProviderLog);
            var series = Assert.Single(result.Series);
            Assert.Null(series.Error);
            Assert.Equal(3, series.Points.Count);
            Assert.Equal(new double?[] { 3.0, 3.0, 3.0 }, series.Points.Select(p => p.Value));
            Assert.All(series.Points, p => Assert.Equal(p.RequestedAt, p.Timestamp));
            Assert.Equal(1, reader.DisposeCount);
        }
        finally
        {
            releaseFactory.Set();
            releaseRead.Set();
        }
    }

    // =====================================================================
    // PiTrend.ReadAll (все архивные записи за период, без сетки и лимита 120)
    // =====================================================================

    [Fact]
    public void ReadAll_returns_every_archive_point_without_sampling_or_120_limit()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(2);
        var reader = new FakeReader(
            (tag, moment) => throw new InvalidOperationException("ReadAt не должен вызываться"),
            rangeHandler: (tag, rangeFrom, rangeTo) =>
            {
                var series = new PiSeries { Tag = "другой-тег-" + tag };
                for (var i = 0; i < 500; i++)
                {
                    var time = rangeFrom.AddSeconds(i * 10);
                    series.Points.Add(new PiPoint(time, time, (tag == "T1" ? 0.5 : 100.5) + i));
                }
                return series;
            });
        var progress = new List<(int Done, int Total)>();

        var series = PiTrend.ReadAll(
            reader,
            new[] { " T1 ", "t1", "", "   ", null!, "T2", "T1", "t2" },
            from, to,
            progress: (done, total) => progress.Add((done, total)));

        // Уникальные теги в порядке первого появления; тег серии — запрошенный (trim), а не из читателя.
        Assert.Equal(new[] { "T1", "T2" }, series.Select(s => s.Tag));
        Assert.All(series, s =>
        {
            Assert.Null(s.Error);
            Assert.Equal(500, s.Points.Count); // > 120: никакого ограничения и прореживания
            Assert.True(s.HasValues);
        });

        // Читатель вызван ровно по одному разу на тег с исходными границами; ReadAt не вызывался.
        Assert.Equal(new[] { ("T1", from, to), ("T2", from, to) }, reader.RangeRequests);
        Assert.Empty(reader.Requests);

        // Точки перенесены как есть: порядок, время записи в RequestedAt и Timestamp, значения.
        var first = series[0];
        Assert.Equal(from, first.Points[0].RequestedAt);
        Assert.Equal(from, first.Points[0].Timestamp);
        Assert.Equal(0.5, first.Points[0].Value);
        Assert.Equal(from.AddSeconds(499 * 10), first.Points[^1].RequestedAt);
        Assert.Equal(from.AddSeconds(499 * 10), first.Points[^1].Timestamp);
        Assert.Equal(499.5, first.Points[^1].Value);

        var second = series[1];
        Assert.Equal(from, second.Points[0].RequestedAt);
        Assert.Equal(100.5, second.Points[0].Value);
        Assert.Equal(599.5, second.Points[^1].Value);

        Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
    }

    [Fact]
    public void ReadAll_returns_empty_series_without_error_when_archive_has_no_records()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);
        var reader = new FakeReader(
            (tag, moment) => throw new InvalidOperationException("ReadAt не должен вызываться"),
            rangeHandler: (tag, _, _) => new PiSeries { Tag = tag + "-из-читателя" });
        var progress = new List<(int Done, int Total)>();

        var series = PiTrend.ReadAll(reader, new[] { "EMPTY" }, from, to, (done, total) => progress.Add((done, total)));

        var s = Assert.Single(series);
        Assert.Equal("EMPTY", s.Tag);
        Assert.Null(s.Error); // нет записей в диапазоне — не ошибка
        Assert.Empty(s.Points);
        Assert.False(s.HasValues);
        Assert.Equal(new[] { ("EMPTY", from, to) }, reader.RangeRequests);
        Assert.Equal(new[] { (1, 1) }, progress);
    }

    [Fact]
    public void ReadAll_partial_errors_do_not_break_other_tags_and_keep_returned_points()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(30);
        var reader = new FakeReader(
            (tag, moment) => throw new InvalidOperationException("ReadAt не должен вызываться"),
            rangeHandler: (tag, rangeFrom, rangeTo) =>
            {
                static PiSeries Series(string tag, string? error, params PiPoint[] points)
                {
                    var s = new PiSeries { Tag = tag, Error = error };
                    s.Points.AddRange(points);
                    return s;
                }

                return tag switch
                {
                    "T_OK" => Series(tag, null,
                        new PiPoint(rangeFrom, rangeFrom, 1.0),
                        new PiPoint(rangeTo, rangeTo, 2.0)),
                    "T_ERR" => Series(tag, "PI: тег заблокирован"),
                    "T_PART" => Series(tag, "частичная ошибка",
                        new PiPoint(rangeFrom.AddSeconds(5), rangeFrom.AddSeconds(5), 7.5)),
                    "T_WSERR" => Series(tag, "   ",
                        new PiPoint(rangeFrom, rangeFrom, 3.0)),
                    "T_THROW" => throw new InvalidOperationException("boom"),
                    "T_NULL" => null!,
                    "T_OK2" => Series(tag, null, new PiPoint(rangeTo, rangeTo, 9.0)),
                    _ => throw new InvalidOperationException("неожиданный тег " + tag)
                };
            });
        var progress = new List<(int Done, int Total)>();

        var series = PiTrend.ReadAll(
            reader,
            new[] { "T_OK", "T_ERR", "T_PART", "T_WSERR", "T_THROW", "T_NULL", "T_OK2" },
            from, to,
            (done, total) => progress.Add((done, total)));

        Assert.Equal(new[] { "T_OK", "T_ERR", "T_PART", "T_WSERR", "T_THROW", "T_NULL", "T_OK2" },
            series.Select(s => s.Tag));

        // Здоровый тег прочитан полностью, его точки и время записи сохранены.
        var ok = series[0];
        Assert.Null(ok.Error);
        Assert.Equal(2, ok.Points.Count);
        Assert.Equal(from, ok.Points[0].RequestedAt);
        Assert.Equal(1.0, ok.Points[0].Value);
        Assert.Equal(to, ok.Points[1].RequestedAt);
        Assert.Equal(2.0, ok.Points[1].Value);
        Assert.True(ok.HasValues);

        // Ошибка из PiSeries.Error сохраняется, остальные теги читаются дальше.
        var err = series[1];
        Assert.Equal("PI: тег заблокирован", err.Error);
        Assert.Empty(err.Points);
        Assert.False(err.HasValues);

        // Ошибка с уже полученными точками: точки не теряются, ошибка видна.
        var part = series[2];
        Assert.Equal("частичная ошибка", part.Error);
        var partPoint = Assert.Single(part.Points);
        Assert.Equal(from.AddSeconds(5), partPoint.RequestedAt);
        Assert.Equal(7.5, partPoint.Value);

        // Пустая/пробельная строка ошибки — не ошибка.
        var wsErr = series[3];
        Assert.Null(wsErr.Error);
        Assert.Equal(3.0, Assert.Single(wsErr.Points).Value);

        // Исключение читателя и null-результат превращаются в Error этого тега, не роняя остальные.
        var thrower = series[4];
        Assert.Equal("boom", thrower.Error);
        Assert.Empty(thrower.Points);

        var nullRead = series[5];
        Assert.Equal("провайдер вернул пустой результат", nullRead.Error);
        Assert.Empty(nullRead.Points);

        var ok2 = series[6];
        Assert.Null(ok2.Error);
        Assert.Equal(9.0, Assert.Single(ok2.Points).Value);
        Assert.Equal(to, ok2.Points[0].RequestedAt);

        // Прогресс — по каждому завершённому тегу, включая завершившиеся ошибкой.
        Assert.Equal(
            new[] { (1, 7), (2, 7), (3, 7), (4, 7), (5, 7), (6, 7), (7, 7) },
            progress);
        Assert.Equal(7, reader.RangeRequests.Count);
        Assert.All(reader.RangeRequests, r => { Assert.Equal(from, r.From); Assert.Equal(to, r.To); });
    }

    [Fact]
    public void ReadAll_expands_non_positive_range_like_Read()
    {
        var t = new DateTime(2026, 12, 22, 8, 0, 0);
        var reader = new FakeReader(
            (tag, moment) => throw new InvalidOperationException("ReadAt не должен вызываться"),
            rangeHandler: (tag, _, _) => new PiSeries { Tag = tag });

        // to == from → окно в час от from.
        PiTrend.ReadAll(reader, new[] { "A" }, t, t);
        Assert.Equal(new[] { ("A", t, t.AddHours(1)) }, reader.RangeRequests);

        reader.RangeRequests.Clear();

        // to < from → тоже час от from.
        PiTrend.ReadAll(reader, new[] { "A" }, t, t.AddHours(-2));
        Assert.Equal(new[] { ("A", t, t.AddHours(1)) }, reader.RangeRequests);

        reader.RangeRequests.Clear();

        // Корректный диапазон передаётся читателю без изменений.
        var to = t.AddMinutes(17);
        PiTrend.ReadAll(reader, new[] { "A" }, t, to);
        Assert.Equal(new[] { ("A", t, to) }, reader.RangeRequests);
    }

    [Fact]
    public void ReadAll_empty_tag_list_returns_empty_without_requests_or_progress()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);
        var reader = new FakeReader((tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 });
        var progress = new List<(int, int)>();

        var series = PiTrend.ReadAll(reader, Array.Empty<string>(), from, to, (d, t) => progress.Add((d, t)));
        var blanks = PiTrend.ReadAll(reader, new[] { "", "   ", null! }, from, to, (d, t) => progress.Add((d, t)));

        Assert.Empty(series);
        Assert.Empty(blanks);
        Assert.Empty(reader.RangeRequests);
        Assert.Empty(reader.Requests);
        Assert.Empty(progress);
    }

    [Fact]
    public void ReadAll_cancellation_throws_and_stops_remaining_tags()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);

        // Отмена до начала — ни одного обращения к читателю, прогресса нет.
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var reader = new FakeReader(
                (tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 },
                rangeHandler: (tag, f, _) => new PiSeries { Tag = tag });
            var progress = new List<(int, int)>();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                PiTrend.ReadAll(reader, new[] { "T1", "T2" }, from, to,
                    (d, t) => progress.Add((d, t)), cts.Token));
            Assert.Empty(reader.RangeRequests);
            Assert.Empty(progress);
        }

        // Отмена во время второго тега: первый завершён и попал в progress, второй прерван и не добавлен.
        using (var cts = new CancellationTokenSource())
        {
            var progress = new List<(int Done, int Total)>();
            var reader = new FakeReader(
                (tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 },
                rangeHandler: (tag, f, _) =>
                {
                    if (tag == "T2") cts.Cancel(); // отмена пришла, пока читался T2
                    var s = new PiSeries { Tag = tag };
                    s.Points.Add(new PiPoint(f, f, 1.0));
                    return s;
                });

            Assert.ThrowsAny<OperationCanceledException>(() =>
                PiTrend.ReadAll(reader, new[] { "T1", "T2", "T3" }, from, to,
                    (d, t) => progress.Add((d, t)), cts.Token));

            Assert.Equal(new[] { "T1", "T2" }, reader.RangeRequests.Select(r => r.Tag));
            Assert.DoesNotContain(reader.RangeRequests, r => r.Tag == "T3");
            Assert.Equal(new[] { (1, 3) }, progress); // T2 не завершён — ни в результате, ни в прогрессе
        }
    }

    // =====================================================================
    // PiReadingService.ReadTrendAllAsync
    // =====================================================================

    [Fact]
    public async Task TrendAll_service_reads_all_range_points_reports_progress_and_disposes_reader()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(20);
        var reader = new FakeReader(
            (tag, moment) => throw new InvalidOperationException("ReadAt не должен вызываться"),
            providerName: "Fake Reader",
            rangeHandler: (tag, rangeFrom, _) =>
            {
                var s = new PiSeries { Tag = "другой-" + tag };
                for (var i = 0; i < 250; i++)
                {
                    var time = rangeFrom.AddSeconds(i * 4);
                    s.Points.Add(new PiPoint(time, time, (tag == "T1" ? 1.0 : 2.0) + i));
                }
                return s;
            });
        var provider = new FakeProvider(() => (reader, "factory said ok"), name: "Fake Factory");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadTrendAllAsync(
            new[] { " T1 ", "t1", "T2", "", "T1", null! }, from, to, progress);

        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal("factory said ok", result.ProviderLog);
        Assert.True(result.Available);
        Assert.Equal(new[] { "T1", "T2" }, result.Series.Select(s => s.Tag));
        Assert.All(result.Series, s =>
        {
            Assert.Null(s.Error);
            Assert.Equal(250, s.Points.Count); // > 120
            Assert.True(s.HasValues);
        });
        Assert.Equal(500, result.ValueCount);

        // В читатель ушли только уникальные теги (trim) с исходными границами; ReadAt не вызывался.
        Assert.Equal(new[] { ("T1", from, to), ("T2", from, to) }, reader.RangeRequests);
        Assert.Empty(reader.Requests);
        Assert.Equal(1, provider.CreateCount);
        Assert.Equal(1, reader.DisposeCount);

        // Точки диапазона перенесены как есть: время записи в RequestedAt/Timestamp и значения.
        var s1 = result.Series[0];
        Assert.Equal(from, s1.Points[0].RequestedAt);
        Assert.Equal(from, s1.Points[0].Timestamp);
        Assert.Equal(1.0, s1.Points[0].Value);
        Assert.Equal(from.AddSeconds(249 * 4), s1.Points[^1].RequestedAt);
        Assert.Equal(250.0, s1.Points[^1].Value);
        var s2 = result.Series[1];
        Assert.Equal(2.0, s2.Points[0].Value);
        Assert.Equal(251.0, s2.Points[^1].Value);

        Assert.Equal(
            new[] { new PiProgress(1, 2, "T1"), new PiProgress(2, 2, "T2") },
            progress.Items);
    }

    [Fact]
    public async Task TrendAll_service_caps_unique_tags_at_24_preserving_order()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddMinutes(10);
        var reader = new FakeReader(
            (tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 },
            rangeHandler: (tag, _, _) => new PiSeries { Tag = tag });
        var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
        var tags = new List<string> { " T00 ", "t00" };
        for (var i = 1; i < 30; i++) tags.Add($"T{i:00}");
        tags.Add("T00");
        tags.Add("t24");
        tags.Add("T23");
        var progress = new SyncProgress<PiProgress>();

        var result = await new PiReadingService(provider).ReadTrendAllAsync(tags, from, to, progress);

        Assert.Equal(24, PiReadingService.MaxTrendTags);
        Assert.True(result.Available);
        Assert.Equal("Fake Reader", result.Provider);
        Assert.Equal(24, result.Series.Count);
        Assert.Equal(Enumerable.Range(0, 24).Select(i => $"T{i:00}"), result.Series.Select(s => s.Tag));
        Assert.Equal(24, reader.RangeRequests.Count);
        Assert.Equal(Enumerable.Range(0, 24).Select(i => $"T{i:00}"), reader.RangeRequests.Select(r => r.Tag));
        Assert.DoesNotContain(reader.RangeRequests, r => r.Tag is "T24" or "T25" or "T29");
        Assert.All(result.Series, s => { Assert.Null(s.Error); Assert.Empty(s.Points); });
        Assert.Equal(0, result.ValueCount);
        Assert.Equal(24, progress.Items.Count);
        Assert.Equal(new PiProgress(1, 24, "T00"), progress.Items[0]);
        Assert.Equal(new PiProgress(24, 24, "T23"), progress.Items[^1]);
        Assert.Equal(1, reader.DisposeCount);
    }

    [Fact]
    public async Task TrendAll_without_provider_or_failed_factory_is_unavailable()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);
        var tags = new[] { "T1", "T2" };

        // Сервис без провайдера.
        var progress = new SyncProgress<PiProgress>();
        var r1 = await new PiReadingService(null).ReadTrendAllAsync(tags, from, to, progress);
        Assert.Null(r1.Provider);
        Assert.False(r1.Available);
        Assert.Equal(PiReadingService.NoProviderLog, r1.ProviderLog);
        Assert.False(string.IsNullOrWhiteSpace(r1.ProviderLog));
        Assert.Empty(r1.Series);
        Assert.Equal(0, r1.ValueCount);
        Assert.Empty(progress.Items);

        // Провайдер есть, но фабрика вернула null и причину.
        var provider = new FakeProvider(
            () => (null, "AF SDK: нет сборки; PI SDK COM: PISDK.PISDK не зарегистрирован"),
            name: "PI");
        var r2 = await new PiReadingService(provider).ReadTrendAllAsync(tags, from, to);
        Assert.Null(r2.Provider);
        Assert.False(r2.Available);
        Assert.Equal("AF SDK: нет сборки; PI SDK COM: PISDK.PISDK не зарегистрирован", r2.ProviderLog);
        Assert.Empty(r2.Series);
        Assert.Empty(progress.Items);
        Assert.Equal(1, provider.CreateCount);
    }

    [Fact]
    public async Task TrendAll_factory_exception_is_reported_as_unavailable_not_thrown()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var provider = new FakeProvider(() => throw new InvalidOperationException("factory boom"), name: "PI");

        var result = await new PiReadingService(provider).ReadTrendAllAsync(new[] { "T1" }, from, from.AddHours(1));

        Assert.Null(result.Provider);
        Assert.False(result.Available);
        Assert.Empty(result.Series);
        Assert.Contains("factory boom", result.ProviderLog);
        Assert.Contains("PI", result.ProviderLog);
    }

    [Fact]
    public async Task TrendAll_service_cancellation_disposes_reader_and_throws()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        var to = from.AddHours(1);

        // Отмена до старта: фабрика не вызывается, читатель не создаётся.
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var reader = new FakeReader(
                (tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 },
                rangeHandler: (tag, _, _) => new PiSeries { Tag = tag });
            var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new PiReadingService(provider).ReadTrendAllAsync(new[] { "T1" }, from, to, null, cts.Token));
            Assert.Equal(0, provider.CreateCount);
            Assert.Equal(0, reader.DisposeCount);
        }

        // Отмена во время второго тега: читатель освобождён, прогресс только по завершённому тегу.
        using (var cts = new CancellationTokenSource())
        {
            var progress = new SyncProgress<PiProgress>();
            var reader = new FakeReader(
                (tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 },
                rangeHandler: (tag, f, _) =>
                {
                    if (tag == "T2") cts.Cancel(); // отмена пришла, пока читался T2
                    var s = new PiSeries { Tag = tag };
                    s.Points.Add(new PiPoint(f, f, 1.0));
                    return s;
                });
            var provider = new FakeProvider(() => (reader, "ok"), name: "Fake Factory");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new PiReadingService(provider).ReadTrendAllAsync(
                    new[] { "T1", "T2", "T3" }, from, to, progress, cts.Token));

            Assert.Equal(new[] { "T1", "T2" }, reader.RangeRequests.Select(r => r.Tag));
            Assert.DoesNotContain(reader.RangeRequests, r => r.Tag == "T3");
            Assert.Equal(1, reader.DisposeCount);
            Assert.Equal(new[] { new PiProgress(1, 3, "T1") }, progress.Items);
        }
    }

    [Fact]
    public async Task TrendAll_factory_and_reads_execute_in_background()
    {
        var from = new DateTime(2026, 12, 22, 8, 0, 0);
        using var factoryEntered = new ManualResetEventSlim(false);
        using var releaseFactory = new ManualResetEventSlim(false);
        using var readEntered = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        try
        {
            var reader = new FakeReader(
                (tag, moment) => new PiReading { Tag = tag, RequestedAt = moment, Value = 1.0 },
                rangeHandler: (tag, rangeFrom, _) =>
                {
                    readEntered.Set();
                    releaseRead.Wait(TimeSpan.FromSeconds(10));
                    var s = new PiSeries { Tag = tag };
                    s.Points.Add(new PiPoint(rangeFrom, rangeFrom, 3.0));
                    return s;
                });
            var provider = new FakeProvider(() =>
            {
                factoryEntered.Set();
                releaseFactory.Wait(TimeSpan.FromSeconds(10));
                return (reader, "ok");
            }, name: "Fake Factory");
            var service = new PiReadingService(provider);

            var task = service.ReadTrendAllAsync(new[] { "T1" }, from, from.AddMinutes(8));

            // Вызов вернулся сразу: фабрика ещё заблокирована → создание ридера в фоне.
            Assert.True(factoryEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(task.IsCompleted);
            releaseFactory.Set();

            // Чтение тоже в фоне: задача не завершена, пока читатель заблокирован.
            Assert.True(readEntered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(task.IsCompleted);
            releaseRead.Set();

            var result = await task;
            Assert.Equal("Fake Reader", result.Provider);
            Assert.Equal("ok", result.ProviderLog);
            var series = Assert.Single(result.Series);
            Assert.Null(series.Error);
            var point = Assert.Single(series.Points);
            Assert.Equal(from, point.RequestedAt);
            Assert.Equal(from, point.Timestamp);
            Assert.Equal(3.0, point.Value);
            Assert.Equal(1, reader.DisposeCount);
        }
        finally
        {
            releaseFactory.Set();
            releaseRead.Set();
        }
    }
}
