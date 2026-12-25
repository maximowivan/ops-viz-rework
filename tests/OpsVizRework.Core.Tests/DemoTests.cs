using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Demo;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Tests;

public class DemoTests
{
    /// <summary>Начало операционных суток 07.12.2026 (12:00:01).</summary>
    private static readonly DateTime ShiftStart = new(2026, 12, 7, 12, 0, 1);

    private static DemoDataset D { get; } = DemoDataset.CreateAt(ShiftStart);

    private static readonly Lazy<IReadOnlyList<OperationDiagnosis>> LazyDiagnoses =
        new(() => BuildDiagnoses(D));

    private static IReadOnlyList<OperationDiagnosis> All => LazyDiagnoses.Value;

    private static Operation Op(int row) => D.Operations[row - 1];
    private static OperationDiagnosis Diag(int row) => All[row - 1];

    private static IReadOnlyList<OperationDiagnosis> BuildDiagnoses(DemoDataset demo)
    {
        var cache = demo.BuildBoundaryCache();
        var list = new List<OperationDiagnosis>();
        foreach (var op in demo.Operations)
        {
            var assessment = IssueAnalyzer.Analyze(op, 5.0);
            var context = TagGraph.BuildContext(op, demo.Operations);
            list.Add(DiagnosisBuilder.Build(op, assessment, cache, context, demo.ProcessedAt, DiagnosisOptions.Default));
        }
        return list;
    }

    private static Finding? Find(OperationDiagnosis diagnosis, string code) =>
        diagnosis.Findings.FirstOrDefault(f => f.Code == code);

    private static void AssertHasText(string actual, string expected)
    {
        Assert.True(actual.Contains(expected, StringComparison.OrdinalIgnoreCase),
            $"Ожидался фрагмент «{expected}» в тексте: «{actual}»");
    }

    private static void AssertNoAlarmFindings(OperationDiagnosis diagnosis)
    {
        var alarms = diagnosis.Findings.Where(f => f.Severity >= FindingSeverity.Warning).ToList();
        Assert.True(alarms.Count == 0, "Неожиданные предупреждения: " + string.Join("; ", alarms.Select(f => $"{f.Code}: {f.Title}")));
    }

    // ------------------------------------------------------------------ dataset / period

    [Fact]
    public void Create_uses_previous_completed_operational_day()
    {
        var beforeNoon = DemoDataset.Create(new DateTime(2026, 12, 8, 9, 30, 0));
        Assert.Equal(new DateTime(2026, 12, 6, 12, 0, 1), beforeNoon.ShiftStart);
        Assert.Equal(new DateTime(2026, 12, 7, 12, 0, 1), beforeNoon.ShiftEnd);
        Assert.Equal(new DateTime(2026, 12, 7, 12, 0, 1), beforeNoon.Snapshot.LoadedAt);
        Assert.Equal(new DateRange(new DateTime(2026, 12, 6, 12, 0, 1), new DateTime(2026, 12, 7, 12, 0, 1)), beforeNoon.Range);

        var afterNoon = DemoDataset.Create(new DateTime(2026, 12, 8, 15, 0, 0));
        Assert.Equal(new DateTime(2026, 12, 7, 12, 0, 1), afterNoon.ShiftStart);
        Assert.Equal(new DateTime(2026, 12, 8, 12, 0, 1), afterNoon.ShiftEnd);
        Assert.Equal(new DateTime(2026, 12, 8, 12, 0, 1), afterNoon.Snapshot.LoadedAt);
        Assert.Equal(afterNoon.ShiftEnd, afterNoon.ProcessedAt);

        // Ровно 12:00 — уже новые операционные сутки; предыдущие завершены.
        var exactlyNoon = DemoDataset.Create(new DateTime(2026, 12, 8, 12, 0, 0));
        Assert.Equal(new DateTime(2026, 12, 7, 12, 0, 1), exactlyNoon.ShiftStart);
        Assert.Equal(new DateTime(2026, 12, 8, 12, 0, 1), exactlyNoon.ShiftEnd);

        // Формула совпадает с OperationalDay: предыдущая смена относительно текущей.
        foreach (var now in new[] { new DateTime(2026, 12, 8, 9, 30, 0), new DateTime(2026, 12, 8, 15, 0, 0), new DateTime(2027, 1, 1, 0, 5, 0) })
        {
            var expected = OperationalDay.Shift(OperationalDay.Current(now), -1);
            var actual = DemoDataset.Create(now);
            Assert.Equal(expected, actual.Range);
            Assert.Equal(expected.From, actual.ShiftStart);
            Assert.Equal(expected.To, actual.ShiftEnd);
        }
    }

    [Fact]
    public void CreateAt_builds_deterministic_demo_snapshot_covering_shift()
    {
        var d = DemoDataset.CreateAt(ShiftStart);
        var snapshot = d.Snapshot;

        Assert.Equal(DataOrigin.Demo, snapshot.Origin);
        Assert.True(snapshot.IsDemo);
        Assert.False(snapshot.IsDatabase);
        Assert.False(snapshot.IsFile);
        Assert.Equal("Демо-набор (синтетические данные)", snapshot.SourceTitle);
        Assert.Equal(DemoDataset.SourceTitle, snapshot.SourceTitle);
        Assert.Equal(DemoNames.SourceTitle, snapshot.SourceTitle);
        Assert.Null(snapshot.SourcePath);
        Assert.Equal(d.Range, snapshot.LoadedRange);
        Assert.Equal(new DateRange(ShiftStart, ShiftStart.AddDays(1)), d.Range);
        Assert.Equal(new DateTime(2026, 12, 8, 12, 0, 1), d.ShiftEnd);
        Assert.Equal(d.ShiftEnd, snapshot.LoadedAt);
        Assert.Equal(snapshot.LoadedAt, d.ProcessedAt);
        Assert.Same(snapshot.Operations, d.Operations);
        Assert.Equal(12, d.Operations.Count);
        Assert.Equal(Enumerable.Range(1, 12), d.Operations.Select(o => o.RowNumber));

        foreach (var op in d.Operations)
        {
            Assert.True(d.Range.Includes(op), $"Операция {op.RowNumber} вне периода {d.Range}");
            Assert.True(op.Start > DateTime.MinValue);
            if (op.End is { } end) Assert.True(end > op.Start);
            Assert.Equal(DemoDataset.UidFor(op.RowNumber), op.Uid);
        }

        // Детерминированность: два вызова на одну смену дают одинаковые данные.
        var again = DemoDataset.CreateAt(ShiftStart);
        Assert.Equal(d.Operations.Select(o => (o.RowNumber, o.Uid, o.SourceName, o.ReceiverName, o.Start, o.End, o.SourceMass, o.ReceiverMass)),
            again.Operations.Select(o => (o.RowNumber, o.Uid, o.SourceName, o.ReceiverName, o.Start, o.End, o.SourceMass, o.ReceiverMass)));
        Assert.Equal(d.Range, again.Range);
        Assert.Equal(d.ResetAt, again.ResetAt);
        Assert.Equal(d.StaleAt, again.StaleAt);
    }

    [Fact]
    public void Dataset_has_demo_prefixed_names_mixed_products_and_object_types()
    {
        var ops = D.Operations;

        Assert.All(ops, o =>
        {
            Assert.StartsWith("ДЕМО:", o.SourceName);
            Assert.StartsWith("ДЕМО:", o.ReceiverName);
            if (o.SourceTag is not null) Assert.StartsWith("DEMO:", o.SourceTag);
            if (o.ReceiverTag is not null) Assert.StartsWith("DEMO:", o.ReceiverTag);
        });

        var products = ops.Select(o => o.SourceProduct).Where(p => p is not null).ToList();
        Assert.Equal(new[] { "Бензин", "Дизель", "Тяжёлый бензин" }, products.Distinct().OrderBy(p => p, StringComparer.Ordinal).ToArray());
        Assert.Equal(6, ops.Count(o => o.SourceProduct == "Бензин"));
        Assert.Equal(4, ops.Count(o => o.SourceProduct == "Дизель"));
        Assert.Equal(2, ops.Count(o => o.SourceProduct == "Тяжёлый бензин"));
        Assert.All(ops, o => Assert.Equal(o.SourceProduct, o.ReceiverProduct));

        var allNames = ops.SelectMany(o => new[] { o.SourceName, o.ReceiverName }).ToList();
        Assert.Contains(allNames, n => n.Contains("Резервуар", StringComparison.Ordinal));
        Assert.Contains(allNames, n => n.Contains("Установка", StringComparison.Ordinal));
        Assert.Contains(allNames, n => n.Contains("Виртуальная линия", StringComparison.Ordinal));

        Assert.Equal(12, ops.Select(o => o.Uid).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ops, o => Assert.False(string.IsNullOrWhiteSpace(o.Uid)));
        Assert.Equal("{D3A00000-0000-4000-8000-000000000001}", ops[0].Uid);
        Assert.Equal("{D3A00000-0000-4000-8000-000000000012}", ops[11].Uid);
    }

    // ------------------------------------------------------------------ audit

    [Fact]
    public void Audit_has_creation_closing_events_for_all_ops_and_manual_event_for_case_7()
    {
        var audit = D.AuditEntries;
        var ops = D.Operations;

        // 12 создания + 11 закрытий + 1 ручной ввод (кейс 7); открытая операция 12 не закрыта.
        Assert.Equal(24, audit.Count);
        Assert.Equal(12, audit.Count(e => e.ActionType == DemoAudit.ActionCreate));
        Assert.Equal(11, audit.Count(e => e.ActionType == DemoAudit.ActionClose));
        Assert.Equal(1, audit.Count(e => e.ActionType == DemoAudit.ActionManualInput));

        var uids = ops.Select(o => o.Uid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(audit, e =>
        {
            Assert.Contains(e.TransferId, uids);
            Assert.False(string.IsNullOrWhiteSpace(e.ActionType));
            Assert.False(string.IsNullOrWhiteSpace(e.UserName));
            Assert.False(string.IsNullOrWhiteSpace(e.ObjectId));
            Assert.False(string.IsNullOrWhiteSpace(e.Changeset));
            Assert.NotNull(e.ActionTime);
        });
        // Хронологический порядок.
        Assert.Equal(audit.Select(e => e.ActionTime!.Value).OrderBy(t => t), audit.Select(e => e.ActionTime!.Value));

        foreach (var op in ops)
        {
            var created = audit.Single(e => e.TransferId == op.Uid && e.ActionType == DemoAudit.ActionCreate);
            Assert.Equal(op.Start, created.ActionTime);
            Assert.Equal(op.Uid, created.ObjectId);

            if (op.End is { } end)
            {
                var closed = audit.Single(e => e.TransferId == op.Uid && e.ActionType == DemoAudit.ActionClose);
                Assert.Equal(end, closed.ActionTime);
                Assert.Equal(created.UserName, closed.UserName);
                Assert.Contains("закрыта", closed.Changeset, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                Assert.DoesNotContain(audit, e => e.TransferId == op.Uid && e.ActionType == DemoAudit.ActionClose);
            }
        }

        // Ручной ввод — только у кейса 7; событие между началом и закрытием, с приборной 70 и ручной 75.
        var manual = Assert.Single(audit, e => e.ActionType == DemoAudit.ActionManualInput);
        var case7 = Op(7);
        Assert.Equal(case7.Uid, manual.TransferId);
        Assert.Equal(DemoNames.OperatorMaster, manual.UserName);
        Assert.Equal(case7.End!.Value.AddMinutes(-3), manual.ActionTime);
        Assert.True(manual.ActionTime > case7.Start && manual.ActionTime < case7.End);
        AssertHasText(manual.Changeset, "приёмник");
        AssertHasText(manual.Changeset, "ручной ввод 75,000");
        AssertHasText(manual.Changeset, "приборная масса 70,000");
        Assert.DoesNotContain(audit, e => e.ActionType == DemoAudit.ActionManualInput && e.TransferId != case7.Uid);

        // Закрытие кейса 3 отражает нулевую массу приёмника; открытая операция 12 имеет только создание.
        var close3 = audit.Single(e => e.TransferId == Op(3).Uid && e.ActionType == DemoAudit.ActionClose);
        AssertHasText(close3.Changeset, "приёмник: приборная масса 0,000 т");
        Assert.Single(audit, e => e.TransferId == Op(12).Uid);
    }

    // ------------------------------------------------------------------ archive / reader / provider

    [Fact]
    public void Provider_and_reader_expose_demo_name_and_cover_all_operation_tags()
    {
        Assert.Equal("Демо-PI", DemoPiProvider.ProviderName);
        Assert.Equal("Демо-PI", DemoNames.ProviderName);
        Assert.Equal("Демо-PI", D.PiProvider.Name);
        Assert.Equal("Демо-PI", D.CreatePiProvider().Name);
        Assert.Equal("Демо-PI", new DemoPiProvider(D).Name);
        Assert.Equal("Демо-PI", new DemoPiProvider(D.Archive).Name);
        Assert.NotSame(D.PiProvider, D.CreatePiProvider());

        var provider = D.PiProvider;
        using var readerA = provider.TryCreate(out var logA);
        using var readerB = D.CreatePiProvider().TryCreate(out var logB);
        Assert.NotNull(readerA);
        Assert.NotNull(readerB);
        Assert.NotSame(readerA, readerB);
        Assert.Equal("Демо-PI", readerA!.ProviderName);
        Assert.Equal("Демо-PI", readerB!.ProviderName);
        Assert.False(string.IsNullOrWhiteSpace(logA));
        Assert.Contains("12", logA);
        Assert.False(string.IsNullOrWhiteSpace(logB));
        Assert.Same(D.Archive, ((DemoPiReader)readerA).Archive);

        Assert.Equal(12, D.Archive.TagCount);
        Assert.Equal(12, D.Archive.Tags.Count);
        Assert.Equal(12, D.Archive.Tags.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(D.Archive.Tags, t => Assert.StartsWith("DEMO:", t));

        var usedTags = D.Operations
            .SelectMany(o => new[] { o.SourceTag, o.ReceiverTag })
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(12, usedTags.Count);
        Assert.All(usedTags, t => Assert.True(D.Archive.Contains(t), $"Тег операции отсутствует в демо-архиве: {t}"));
        Assert.All(usedTags, t => Assert.True(D.Archive.Contains("  " + t.ToLowerInvariant() + "  ")));
        Assert.False(D.Archive.Contains("DEMO:НЕТ:ТЕГА"));
        Assert.False(D.Archive.Contains(""));
        Assert.False(D.Archive.Contains(null));

        // Чтение нечувствительно к регистру/пробелам, возвращает каноническое имя тега.
        var reading = readerA.ReadAt(" demo:1140:m_r5:l ", ShiftStart.AddMinutes(20));
        Assert.True(reading.Ok);
        Assert.True(reading.HasValue);
        Assert.Equal("DEMO:1140:M_R5:L", reading.Tag);
        Assert.Equal(ShiftStart.AddMinutes(20), reading.RequestedAt);
        Assert.Equal(1200, reading.Value);
        Assert.Equal(ShiftStart.AddMinutes(20), reading.ArchiveTime);

        // ValueAt — тот же расчёт значения; неизвестный тег → null.
        Assert.Equal(1200, D.Archive.ValueAt("DEMO:1140:M_R5:L", ShiftStart.AddMinutes(20)));
        Assert.Equal(1080, D.Archive.ValueAt("DEMO:1140:M_R5:L", ShiftStart.AddMinutes(100)));
        Assert.Null(D.Archive.ValueAt("DEMO:НЕТ:ТЕГА", ShiftStart));
    }

    [Fact]
    public void Reader_unknown_tag_returns_error_instead_of_throwing()
    {
        using var reader = D.PiProvider.TryCreate(out _);
        Assert.NotNull(reader);
        var moment = ShiftStart.AddHours(3);

        foreach (var tag in new[] { "DEMO:НЕТ:ТЕГА", "demo:unknown", "", "   ", null! })
        {
            var reading = reader!.ReadAt(tag, moment);
            Assert.False(reading.Ok);
            Assert.False(reading.HasValue);
            Assert.Equal("тег не найден в демо-архиве", reading.Error);
            Assert.Equal(DemoPiArchive.UnknownTagError, reading.Error);
            Assert.Null(reading.Value);
            Assert.Null(reading.ArchiveTime);
            Assert.Equal(moment, reading.RequestedAt);
            Assert.Equal((tag ?? "").Trim(), reading.Tag);
            Assert.False(reading.IsStale(TimeSpan.FromMinutes(15)));
        }
    }

    [Fact]
    public void Reader_returns_exact_boundary_values_and_archive_times_for_every_operation_side()
    {
        var provider = D.CreatePiProvider();
        using var reader = provider.TryCreate(out _);
        Assert.NotNull(reader);

        // (кейс, сторона, значение на начало, значение на конец/время разбора)
        var expected = new (int Row, bool Source, double StartValue, double EndValue)[]
        {
            (1, true, 1200, 1080), (1, false, 5000, 5120),
            (2, true, 1000, 1080), (2, false, 480, 560),
            (3, true, 95, 140), (3, false, 500, 500),
            (4, true, 650, 650), (4, false, 3000, 3000),
            (5, true, 140, 350), (5, false, 500, 696),
            (6, true, 700, 580), (6, false, 5120, 5231.5),
            (7, true, 650, 575), (7, false, 3000, 3075),
            (8, true, 350, 38.5), (8, false, 300, 338.5),
            (9, true, 420, 362), (9, false, 38.5, 96.5),
            (10, true, 1080, 1122),
            (11, true, 200, 218), (11, false, 560, 578),
            (12, true, 580, 547), (12, false, 5231.5, 5264.5)
        };

        foreach (var item in expected)
        {
            var op = Op(item.Row);
            var tag = item.Source ? op.SourceTag : op.ReceiverTag;
            Assert.False(string.IsNullOrWhiteSpace(tag), $"Кейс {item.Row}: нет тега");
            var endMoment = op.End ?? D.ProcessedAt;
            var startMoment = op.Start;

            var start = reader!.ReadAt(tag!, startMoment);
            var end = reader.ReadAt(tag!, endMoment);

            Assert.True(start.Ok, $"Кейс {item.Row} {tag}: {start.Error}");
            Assert.True(end.Ok, $"Кейс {item.Row} {tag}: {end.Error}");
            Assert.Equal(tag, start.Tag);
            Assert.Equal(tag, end.Tag);
            Assert.Equal(startMoment, start.RequestedAt);
            Assert.Equal(endMoment, end.RequestedAt);
            Assert.Equal(item.StartValue, start.Value!.Value, 9);
            Assert.Equal(item.EndValue, end.Value!.Value, 9);

            // Все границы свежие, кроме начала источника в кейсе 9 (устаревшее значение).
            var expectedStartArchive = item.Row == 9 && item.Source ? D.StaleArchiveTime : startMoment;
            Assert.Equal(expectedStartArchive, start.ArchiveTime);
            Assert.Equal(endMoment, end.ArchiveTime);
        }
    }

    [Fact]
    public void Reset_totalizer_drops_to_zero_at_reset_and_stays_low_after()
    {
        var tag = DemoDataset.ResetTag;
        Assert.Equal("DEMO:1120:Q_DIESEL_OUT_SUM:T", tag);
        Assert.Equal(DemoNames.TagUnit1120Out, tag);
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(tag));

        var reset = D.ResetAt;
        Assert.Equal(ShiftStart.AddHours(5), reset);
        Assert.Equal(new DateTime(2026, 12, 7, 17, 0, 1), reset);
        Assert.Equal(reset, D.Archive.ResetAt);
        Assert.Equal(reset, D.Archive.StaleArchiveAt);
        Assert.Equal(ShiftStart.AddMinutes(360), D.Archive.StaleRequestedAt);

        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        // До сброса сумматор накопил 350 т (после операций 3 и 5) и стоит на месте до 17:00:01.
        var before1s = reader!.ReadAt(tag, reset.AddSeconds(-1));
        Assert.True(before1s.Ok);
        Assert.Equal(350, before1s.Value);
        Assert.Equal(reset.AddSeconds(-1), before1s.ArchiveTime);
        Assert.Equal(350, reader.ReadAt(tag, reset.AddMinutes(-20)).Value); // 16:40:01 — начало операции 8
        Assert.Equal(350, reader.ReadAt(tag, reset.AddMinutes(-30)).Value);
        // 16:00:01 — середина операции 5 (15:30:01–16:20:01): линейный рост 140 → 350, поэтому 266.
        Assert.Equal(266, reader.ReadAt(tag, reset.AddMinutes(-60)).Value);

        // В момент сброса — ровно 0.
        var atReset = reader.ReadAt(tag, reset);
        Assert.Equal(0, atReset.Value);
        Assert.Equal(reset, atReset.ArchiveTime);
        Assert.Equal(reset, atReset.RequestedAt);

        // После сброса растёт с нуля и остаётся низко относительно 350; к концу операции 8 — 38,5.
        var after1 = reader.ReadAt(tag, reset.AddMinutes(1));
        var after10 = reader.ReadAt(tag, reset.AddMinutes(10));
        Assert.InRange(after1.Value!.Value, 0.1, 5.0);
        Assert.InRange(after10.Value!.Value, 5.0, 20.0);
        Assert.True(after1.Value < after10.Value);
        Assert.Equal(38.5, reader.ReadAt(tag, reset.AddMinutes(30)).Value);
        Assert.Equal(reset.AddMinutes(30), Op(8).End);
        Assert.Equal(38.5, reader.ReadAt(tag, D.Operations[7].End!.Value).Value);

        // В окне после сброса значение не превышает 38,5 и не уходит в 350.
        double previous = -1;
        for (var minute = 0; minute <= 30; minute++)
        {
            var value = reader.ReadAt(tag, reset.AddMinutes(minute)).Value!.Value;
            Assert.InRange(value, 0.0, 38.5);
            if (minute > 0) Assert.True(value > previous, $"После сброса значение должно расти: минута {minute}, {value} <= {previous}");
            previous = value;
        }

        // Далее (операция 9) сумматор продолжает расти с 38,5 до 96,5 — всё ещё значительно ниже 350.
        Assert.Equal(38.5, reader.ReadAt(tag, D.Operations[8].Start).Value);
        Assert.Equal(96.5, reader.ReadAt(tag, D.Operations[8].End!.Value).Value);
        Assert.True(reader.ReadAt(tag, D.Operations[8].End!.Value).Value < 350);
        Assert.Equal(96.5, reader.ReadAt(tag, D.ShiftEnd).Value);

        // Семантика: сырое «конец − начало» отрицательное → подозрение на сброс, арифметическая Δ недействительна.
        var startValue = reader.ReadAt(tag, Op(8).Start).Value!.Value;
        var endValue = reader.ReadAt(tag, Op(8).End!.Value).Value!.Value;
        Assert.True(endValue < startValue);
        var evaluation = TagSemantics.Evaluate(startValue, endValue, TagKind.Totalizer, Side.Source);
        Assert.True(evaluation.ResetSuspected);
        Assert.Null(evaluation.ExpectedPositiveDelta);
        Assert.True(evaluation.SignedDelta < 0);
    }

    [Fact]
    public void Reset_totalizer_trend_sampling_drops_at_reset_time_and_keeps_uniform_requested_times()
    {
        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);
        var series = Assert.Single(PiTrend.Read(reader!, new[] { DemoDataset.ResetTag }, D.ShiftStart, D.ShiftEnd, 121));

        Assert.Equal(DemoDataset.ResetTag, series.Tag);
        Assert.Null(series.Error);
        Assert.Equal(121, series.Points.Count);
        Assert.Equal(D.ShiftStart, series.Points[0].RequestedAt);
        Assert.Equal(D.ShiftEnd, series.Points[^1].RequestedAt);
        // 24 часа / 120 интервалов = 12 минут; сброс на +300 мин = точка 25.
        var reset = D.ResetAt;
        var resetPoint = series.Points[25];
        Assert.Equal(reset, resetPoint.RequestedAt);
        Assert.Equal(0, resetPoint.Value);
        Assert.Equal(reset, resetPoint.Timestamp);

        var before = series.Points[24]; // 16:48:01
        Assert.Equal(reset.AddMinutes(-12), before.RequestedAt);
        Assert.Equal(350, before.Value);
        var after = series.Points[26]; // 17:12:01
        Assert.Equal(reset.AddMinutes(12), after.RequestedAt);
        Assert.InRange(after.Value!.Value, 1.0, 20.0);
        Assert.True(after.Value < 350);

        // Рост операции 5 (15:30:01–16:20:01): точки 19..21 — 15:48:01, 16:00:01, 16:12:01.
        Assert.Equal(140 + 210 * 18.0 / 50.0, series.Points[19].Value!.Value, 9);
        Assert.Equal(266, series.Points[20].Value!.Value, 9);
        Assert.Equal(140 + 210 * 42.0 / 50.0, series.Points[21].Value!.Value, 9);
        // После окончания операции 5 и до сброса — плато 350 (точки 22..24: 16:24:01, 16:36:01, 16:48:01).
        for (var i = 22; i <= 24; i++)
        {
            Assert.Equal(350, series.Points[i].Value);
            Assert.Equal(series.Points[i].RequestedAt, series.Points[i].Timestamp);
        }
        Assert.All(series.Points, p => Assert.Equal(p.RequestedAt, p.Timestamp));
        Assert.True(series.Points[25].Value < series.Points[26].Value);
        Assert.Equal(15.4, series.Points[26].Value!.Value, 9);
        Assert.Equal(38.5, series.Points[30].Value); // 18:00:01 — начало операции 9

        for (var i = 25; i <= 30; i++)
        {
            var p = series.Points[i];
            Assert.Equal(reset.AddMinutes((i - 25) * 12), p.RequestedAt);
            Assert.Equal(reset.AddMinutes((i - 25) * 12), p.Timestamp);
            Assert.InRange(p.Value!.Value, 0.0, 38.5);
        }
    }

    [Fact]
    public void Stale_tag_returns_old_archive_time_with_curve_value_and_other_boundaries_stay_fresh()
    {
        var tag = DemoDataset.StaleTag;
        Assert.Equal("DEMO:1190:M_R5:L", tag);
        Assert.Equal(DemoNames.TagTank1190, tag);
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(tag));

        var requested = D.StaleAt;
        var archiveTime = D.StaleArchiveTime;
        Assert.Equal(ShiftStart.AddMinutes(360), requested);
        Assert.Equal(new DateTime(2026, 12, 7, 18, 0, 1), requested);
        Assert.Equal(D.ResetAt, archiveTime);
        Assert.Equal(ShiftStart.AddMinutes(300), archiveTime);
        Assert.Equal(TimeSpan.FromMinutes(60), D.Archive.StaleAge);
        Assert.Equal(TimeSpan.FromMinutes(60), requested - archiveTime);
        Assert.Equal(requested, Op(9).Start);
        Assert.Equal(archiveTime.AddMinutes(30), Op(8).End); // конец операции 8 — 17:30:01, через 30 минут после сброса

        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        // Запрошенное начало операции 9: значение ещё 420 (тег не менялся с 17:00:01), но архивная запись старая.
        var stale = reader!.ReadAt(tag, requested);
        Assert.True(stale.Ok);
        Assert.True(stale.HasValue);
        Assert.Equal(420, stale.Value);
        Assert.Equal(requested, stale.RequestedAt);
        Assert.Equal(archiveTime, stale.ArchiveTime);
        Assert.Equal(requested - archiveTime, stale.ArchiveAge!.Value);
        Assert.True(stale.IsStale(TimeSpan.FromMinutes(15)));
        Assert.True(stale.IsStale(TimeSpan.FromMinutes(30)));
        Assert.False(stale.IsStale(TimeSpan.FromMinutes(60))); // ровно 60 минут — не «больше 60»
        Assert.True(stale.IsStale(TimeSpan.FromMinutes(59)));
        Assert.Equal(archiveTime, stale.EffectiveTime);

        // Конец операции 9 — свежее значение 362.
        var end = reader.ReadAt(tag, Op(9).End!.Value);
        Assert.Equal(362, end.Value);
        Assert.Equal(Op(9).End!.Value, end.ArchiveTime);
        Assert.False(end.IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal(TimeSpan.Zero, end.ArchiveAge!.Value);

        // Сразу после запрошенного момента архив «оживает»: значение меняется, время = моменту запроса.
        var freshAfter = reader.ReadAt(tag, requested.AddSeconds(1));
        Assert.Equal(requested.AddSeconds(1), freshAfter.ArchiveTime);
        Assert.False(freshAfter.IsStale(TimeSpan.FromMinutes(15)));
        Assert.True(freshAfter.Value < 420 && freshAfter.Value > 361);

        // Внутри окна [17:00:01; 18:00:01] ArchiveTime = 17:00:01; до окна — свежие записи.
        var atReset = reader.ReadAt(tag, archiveTime);
        Assert.Equal(420, atReset.Value);
        Assert.Equal(archiveTime, atReset.ArchiveTime);
        Assert.Equal(TimeSpan.Zero, atReset.ArchiveAge!.Value);
        Assert.False(atReset.IsStale(TimeSpan.FromMinutes(15)));

        var at1710 = reader.ReadAt(tag, archiveTime.AddMinutes(10));
        Assert.Equal(420, at1710.Value);
        Assert.Equal(archiveTime, at1710.ArchiveTime);
        Assert.Equal(TimeSpan.FromMinutes(10), at1710.ArchiveAge!.Value);
        Assert.False(at1710.IsStale(TimeSpan.FromMinutes(15)));

        var at1730 = reader.ReadAt(tag, archiveTime.AddMinutes(30));
        Assert.Equal(420, at1730.Value);
        Assert.Equal(archiveTime, at1730.ArchiveTime);
        Assert.Equal(TimeSpan.FromMinutes(30), at1730.ArchiveAge!.Value);
        Assert.True(at1730.IsStale(TimeSpan.FromMinutes(15)));

        var beforeWindow = reader.ReadAt(tag, archiveTime.AddSeconds(-1));
        Assert.Equal(420, beforeWindow.Value);
        Assert.Equal(archiveTime.AddSeconds(-1), beforeWindow.ArchiveTime);
        Assert.False(beforeWindow.IsStale(TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public async Task Demo_provider_integrates_with_PiReadingService_for_boundaries_and_trend()
    {
        var service = new PiReadingService(D.PiProvider);
        var op9 = Op(9);
        var keys = new[]
        {
            PiReadKey.Create(op9.SourceTag!, op9.Start),
            PiReadKey.Create(op9.ReceiverTag!, op9.Start),
            PiReadKey.Create("DEMO:НЕТ:ТЕГА", D.ProcessedAt)
        };

        var boundary = await service.ReadBoundaryAsync(keys);
        Assert.True(boundary.Available);
        Assert.Equal("Демо-PI", boundary.Provider);
        Assert.False(string.IsNullOrWhiteSpace(boundary.ProviderLog));
        Assert.Equal(3, boundary.Readings.Count);
        Assert.Equal(2, boundary.ValueCount);
        Assert.Equal(1, boundary.ErrorCount);

        var stale = boundary.Readings[0];
        Assert.Equal(op9.SourceTag, stale.Tag);
        Assert.Equal(op9.Start, stale.RequestedAt);
        Assert.Equal(420, stale.Value);
        Assert.Equal(D.StaleArchiveTime, stale.ArchiveTime);
        Assert.True(stale.IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal(38.5, boundary.Readings[1].Value);
        Assert.Equal(op9.Start, boundary.Readings[1].ArchiveTime);
        Assert.False(boundary.Readings[1].IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal("тег не найден в демо-архиве", boundary.Readings[2].Error);
        Assert.Equal(D.ProcessedAt, boundary.Readings[2].RequestedAt);

        var trend = await service.ReadTrendAsync(new[] { DemoDataset.ResetTag, "DEMO:НЕТ:ТЕГА" }, D.ShiftStart, D.ShiftEnd, 121);
        Assert.True(trend.Available);
        Assert.Equal("Демо-PI", trend.Provider);
        Assert.False(string.IsNullOrWhiteSpace(trend.ProviderLog));
        Assert.Equal(2, trend.Series.Count);
        Assert.Null(trend.Series[0].Error);
        Assert.Equal(121, trend.Series[0].Points.Count);
        Assert.Equal(0, trend.Series[0].Points[25].Value);
        Assert.Equal(D.ResetAt, trend.Series[0].Points[25].RequestedAt);
        Assert.NotNull(trend.Series[1].Error);
        Assert.Equal("тег не найден в демо-архиве", trend.Series[1].Error);
        Assert.Empty(trend.Series[1].Points);
        Assert.Equal(121, trend.ValueCount);
    }

    // ------------------------------------------------------------------ архивный диапазон (ReadRange / ReadTrendAllAsync)

    [Fact]
    public void Reader_ReadRange_returns_dense_archive_records_within_range_sorted_and_unique()
    {
        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        var tag = DemoDataset.ResetTag;
        var from = D.ShiftStart.AddMinutes(20); // 12:20:01
        var to = D.ShiftStart.AddMinutes(150);  // 14:30:01
        var series = reader!.ReadRange(tag, from, to);

        Assert.Equal(tag, series.Tag);
        Assert.Null(series.Error);
        Assert.True(series.HasValues);
        Assert.True(series.Points.Count > 120); // 130 минут / 1 мин + 1 = 131 > 120

        var times = series.Points.Select(p => p.RequestedAt).ToList();
        Assert.Equal(times.OrderBy(t => t), times);              // по возрастанию времени
        Assert.Equal(times.Count, times.Distinct().Count());     // без дублей
        Assert.Equal(from, times[0]);
        Assert.Equal(to, times[^1]);
        Assert.Equal(131, times.Count);

        var expectedTimes = new List<DateTime>();
        for (var t = from; t <= to; t = t.AddSeconds(DemoPiArchive.ArchiveStepSeconds))
            expectedTimes.Add(t);
        Assert.Equal(expectedTimes, times);

        Assert.All(series.Points, p =>
        {
            Assert.InRange(p.RequestedAt, from, to);
            Assert.Equal(p.RequestedAt, p.Timestamp); // время архивной записи = она же
            Assert.NotNull(p.Value);
            Assert.Equal(D.Archive.ValueAt(tag, p.RequestedAt)!.Value, p.Value!.Value, 9);
        });
    }

    [Fact]
    public void Reader_ReadRange_includes_points_before_and_after_reset_for_reset_detection()
    {
        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        var tag = DemoDataset.ResetTag;
        var reset = D.ResetAt; // 17:00:01
        // Окно не выровнено по сетке от начала смены: 16:55:00 .. 17:05:00.
        var from = reset.AddMinutes(-5).AddSeconds(-1);
        var to = reset.AddMinutes(5).AddSeconds(-1);
        var series = reader!.ReadRange(tag, from, to);

        Assert.Equal(tag, series.Tag);
        Assert.Null(series.Error);
        var times = series.Points.Select(p => p.RequestedAt).ToList();
        Assert.Equal(times.OrderBy(t => t), times);
        Assert.Equal(times.Count, times.Distinct().Count());
        Assert.InRange(series.Points.Count, 10, 13);

        // Обязательные ключевые точки до и после сброса.
        var beforeIndex = times.IndexOf(reset.AddSeconds(-1));
        var resetIndex = times.IndexOf(reset);
        Assert.True(beforeIndex >= 0, "нет точки за секунду до сброса");
        Assert.True(resetIndex >= 0, "нет точки в момент сброса");
        Assert.Equal(beforeIndex + 1, resetIndex);

        var before = series.Points[beforeIndex];
        var atReset = series.Points[resetIndex];
        Assert.Equal(350, before.Value);
        Assert.Equal(350, D.Archive.ValueAt(tag, reset.AddSeconds(-1)));
        Assert.Equal(0, atReset.Value);
        Assert.Equal(reset, atReset.RequestedAt);
        Assert.Equal(reset, atReset.Timestamp);

        // Ровно тот же критерий, что у TrendChart.DetectResets (TagKind.Totalizer):
        // prev > 0.05 && v < prev * 0.5; RequestedAt точки = время архивной записи.
        var prev = before.Value!.Value;
        var current = atReset.Value!.Value;
        Assert.True(prev > 0.05);
        Assert.True(current < prev * 0.5);
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(tag));

        // В этом окне падение больше чем вдвое ровно одно — в момент сброса.
        var detected = new List<DateTime>();
        for (var i = 1; i < series.Points.Count; i++)
        {
            var a = series.Points[i - 1].Value ?? 0;
            var b = series.Points[i].Value ?? 0;
            if (a > 0.05 && b < a * 0.5) detected.Add(series.Points[i].RequestedAt);
        }
        Assert.Equal(new[] { reset }, detected);
        Assert.Equal(reset, detected[0]);
        Assert.Equal(350, D.Archive.ValueAt(tag, reset.AddSeconds(-1)));
        Assert.Equal(0, D.Archive.ValueAt(tag, reset));
    }

    [Fact]
    public void Reader_ReadRange_unknown_tag_returns_error_and_empty_points()
    {
        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        foreach (var tag in new[] { "DEMO:НЕТ:ТЕГА", "demo:unknown", "", "   ", null! })
        {
            var series = reader!.ReadRange(tag, D.ShiftStart, D.ShiftEnd);
            Assert.Equal(DemoPiArchive.UnknownTagError, series.Error);
            Assert.Equal("тег не найден в демо-архиве", series.Error);
            Assert.Equal((tag ?? "").Trim(), series.Tag);
            Assert.Empty(series.Points);
            Assert.False(series.HasValues);
        }

        // Тот же контракт у самого архива.
        var direct = D.Archive.ReadRange("DEMO:НЕТ:ТЕГА", D.ShiftStart, D.ShiftEnd);
        Assert.Equal(DemoPiArchive.UnknownTagError, direct.Error);
        Assert.Empty(direct.Points);
    }

    [Fact]
    public void Reader_ReadRange_full_shift_is_dense_deterministic_and_gt_120_points()
    {
        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        // Каждый тег демо-архива за полные сутки: сетка 1 минута + точка за секунду до сброса.
        foreach (var tag in D.Archive.Tags)
        {
            var series = reader!.ReadRange(tag, D.ShiftStart, D.ShiftEnd);
            Assert.Equal(tag, series.Tag);
            Assert.Null(series.Error);
            Assert.True(series.Points.Count > 120, $"{tag}: {series.Points.Count} точек");
            Assert.Equal(1442, series.Points.Count); // 1441 точка сетки (24 ч / 60 с + 1) + 17:00:00

            var times = series.Points.Select(p => p.RequestedAt).ToList();
            Assert.Equal(times.OrderBy(t => t), times);
            Assert.Equal(times.Count, times.Distinct().Count());
            Assert.Equal(D.ShiftStart, times[0]);
            Assert.Equal(D.ShiftEnd, times[^1]);
            Assert.All(series.Points, p =>
            {
                Assert.InRange(p.RequestedAt, D.ShiftStart, D.ShiftEnd);
                Assert.Equal(p.RequestedAt, p.Timestamp);
                Assert.NotNull(p.Value);
                Assert.Equal(D.Archive.ValueAt(tag, p.RequestedAt)!.Value, p.Value!.Value, 9);
            });
        }

        // Детерминированность: два вызова дают одинаковые времена и значения.
        var first = reader!.ReadRange(DemoDataset.ResetTag, D.ShiftStart, D.ShiftEnd);
        var second = reader.ReadRange(DemoDataset.ResetTag, D.ShiftStart, D.ShiftEnd);
        Assert.Equal(first.Points.Select(p => (p.RequestedAt, p.Timestamp, p.Value)),
            second.Points.Select(p => (p.RequestedAt, p.Timestamp, p.Value)));

        // Пустой/обратный диапазон — без ошибки; from == to — одна запись на момент.
        var single = reader.ReadRange(DemoDataset.ResetTag, D.ShiftStart, D.ShiftStart);
        Assert.Null(single.Error);
        var only = Assert.Single(single.Points);
        Assert.Equal(D.ShiftStart, only.RequestedAt);
        Assert.Equal(D.Archive.ValueAt(DemoDataset.ResetTag, D.ShiftStart), only.Value);

        var reversed = reader.ReadRange(DemoDataset.ResetTag, D.ShiftStart.AddHours(2), D.ShiftStart.AddHours(1));
        Assert.Null(reversed.Error);
        Assert.Empty(reversed.Points);
    }

    [Fact]
    public void Reader_ReadRange_stale_tag_keeps_actual_archive_times()
    {
        using var reader = D.CreatePiProvider().TryCreate(out _);
        Assert.NotNull(reader);

        // Окно [17:00:00; 17:10:00], внутри которого (17:00:01..17:10:00) ReadAt для StaleTag
        // отдаёт старое время архивной записи 17:00:01.
        var tag = DemoDataset.StaleTag;
        var from = D.ResetAt.AddSeconds(-1);
        var to = D.ResetAt.AddMinutes(10).AddSeconds(-1);
        var series = reader!.ReadRange(tag, from, to);

        Assert.Equal(tag, series.Tag);
        Assert.Null(series.Error);
        var times = series.Points.Select(p => p.RequestedAt).ToList();
        Assert.Equal(times.OrderBy(t => t), times);
        Assert.Equal(times.Count, times.Distinct().Count());
        Assert.Equal(from, times[0]);
        Assert.Equal(to, times[^1]);
        Assert.Equal(12, times.Count); // 11 точек минутной сетки + 17:00:01 (момент сброса)

        // У архивных записей фактическое время каждой записи, а не «устаревшее» 17:00:01.
        Assert.All(series.Points, p =>
        {
            Assert.InRange(p.RequestedAt, from, to);
            Assert.Equal(p.RequestedAt, p.Timestamp);
            Assert.Equal(420, p.Value);
        });
        Assert.True(series.Points.Select(p => p.Timestamp!.Value).Distinct().Count() > 1);
        Assert.Equal(D.ResetAt.AddSeconds(-1), times[0]);
        Assert.Equal(D.ResetAt, times[1]); // 17:00:01 добавлен как ключевой момент сброса
        Assert.True(D.ResetAt >= from && D.ResetAt <= to);

        // Старый sampled-путь не изменился: ReadAt на начало операции 9 всё ещё отдаёт старое время.
        var sampled = reader.ReadAt(tag, D.StaleAt);
        Assert.Equal(D.StaleArchiveTime, sampled.ArchiveTime);
        Assert.Equal(D.StaleAt, sampled.RequestedAt);
    }

    [Fact]
    public async Task Demo_provider_integrates_with_PiReadingService_for_all_archive_values()
    {
        var service = new PiReadingService(D.PiProvider);

        var result = await service.ReadTrendAllAsync(
            new[] { DemoDataset.ResetTag, "DEMO:НЕТ:ТЕГА" }, D.ShiftStart, D.ShiftEnd);

        Assert.True(result.Available);
        Assert.Equal("Демо-PI", result.Provider);
        Assert.False(string.IsNullOrWhiteSpace(result.ProviderLog));
        Assert.Equal(new[] { DemoDataset.ResetTag, "DEMO:НЕТ:ТЕГА" }, result.Series.Select(s => s.Tag));

        var reset = result.Series[0];
        Assert.Null(reset.Error);
        Assert.True(reset.HasValues);
        Assert.True(reset.Points.Count > 120); // 1442 > 120: без лимита sampled-сетки
        Assert.Equal(1442, reset.Points.Count);

        var times = reset.Points.Select(p => p.RequestedAt).ToList();
        Assert.Equal(times.OrderBy(t => t), times);
        Assert.Equal(times.Count, times.Distinct().Count());
        Assert.Equal(D.ShiftStart, times[0]);
        Assert.Equal(D.ShiftEnd, times[^1]);
        Assert.All(reset.Points, p =>
        {
            Assert.InRange(p.RequestedAt, D.ShiftStart, D.ShiftEnd);
            Assert.Equal(p.RequestedAt, p.Timestamp);
            Assert.NotNull(p.Value);
        });

        var resetIndex = times.IndexOf(D.ResetAt);
        Assert.True(resetIndex >= 1);
        Assert.Equal(D.ResetAt.AddSeconds(-1), times[resetIndex - 1]);
        Assert.Equal(350, reset.Points[resetIndex - 1].Value);
        Assert.Equal(0, reset.Points[resetIndex].Value);
        Assert.Equal(D.ResetAt, reset.Points[resetIndex].Timestamp);

        var unknown = result.Series[1];
        Assert.Equal("тег не найден в демо-архиве", unknown.Error);
        Assert.Empty(unknown.Points);
        Assert.Equal(reset.Points.Count, result.ValueCount);
    }

    // ------------------------------------------------------------------ tag semantics on demo tags

    [Fact]
    public void Demo_tag_kinds_are_inferred_as_expected()
    {
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(DemoNames.TagTank1140));
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(DemoNames.TagTank1150));
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(DemoNames.TagTank1160));
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(DemoNames.TagTank1170));
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(DemoNames.TagTank1180));
        Assert.Equal(TagKind.Inventory, TagSemantics.Infer(DemoNames.TagTank1190));
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(DemoNames.TagUnit1110In));
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(DemoNames.TagUnit1120Out));
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(DemoNames.TagUnit1130In));
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(DemoNames.TagUnit1130Out));
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(DemoNames.TagTank1160In));
        Assert.Equal(TagKind.Totalizer, TagSemantics.Infer(DemoNames.TagVirtualLine12));
        Assert.Equal(TagKind.Unknown, TagSemantics.Infer(null));

        // Запас источника при откачке уменьшается: масса 120 ≈ (нач − кон) = 1200 − 1080.
        var inventory = TagSemantics.Evaluate(1200, 1080, DemoNames.TagTank1140, Side.Source);
        Assert.Equal(120, inventory.ExpectedPositiveDelta);
        Assert.Equal(-120, inventory.SignedDelta);
        Assert.False(inventory.ResetSuspected);
        Assert.False(inventory.DirectionAnomaly);

        // Сумматор приёмника растёт: 5000 → 5120.
        var totalizer = TagSemantics.Evaluate(5000, 5120, DemoNames.TagUnit1130In, Side.Receiver);
        Assert.Equal(120, totalizer.ExpectedPositiveDelta);
        Assert.Equal(120, totalizer.SignedDelta);

        // Запас приёмника растёт: 480 → 560.
        var receiverInventory = TagSemantics.Evaluate(480, 560, DemoNames.TagTank1150, Side.Receiver);
        Assert.Equal(80, receiverInventory.ExpectedPositiveDelta);
        Assert.Equal(80, receiverInventory.SignedDelta);
    }

    // ------------------------------------------------------------------ cases 1..12

    [Fact]
    public void Case01_normal_tank_to_unit_inventory_decreases_totalizer_increases()
    {
        var op = Op(1);
        var d = Diag(1);
        Assert.Equal(1, op.RowNumber);
        Assert.Equal(DemoNames.Tank1140, op.SourceName);
        Assert.Equal(DemoNames.Unit1130, op.ReceiverName);
        Assert.Equal(DemoNames.ProductBenzin, op.SourceProduct);
        Assert.Equal(DemoNames.TagTank1140, op.SourceTag);
        Assert.Equal(DemoNames.TagUnit1130In, op.ReceiverTag);
        Assert.Equal(120.0, op.SourceMass);
        Assert.Equal(120.0, op.ReceiverMass);
        Assert.Equal(0.0, op.DeltaPct);

        Assert.Equal(IssueFlags.None, d.Assessment.Flags);
        Assert.False(d.RequiresAttention);
        Assert.False(d.Assessment.HasImbalance);
        Assert.Equal(FindingSeverity.Info, d.Assessment.Severity);
        Assert.False(d.HasAlarm);
        Assert.Equal(FindingSeverity.Info, d.Severity);

        var s = d.Source;
        Assert.Equal(TagKind.Inventory, s.TagKind);
        Assert.Equal(1200, s.StartReading!.Value);
        Assert.Equal(1080, s.EndReading!.Value);
        Assert.Equal(op.Start, s.StartReading.ArchiveTime);
        Assert.Equal(op.End, s.EndReading.ArchiveTime);
        Assert.Equal(-120, s.SignedTagDelta);
        Assert.Equal(120, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.Equal(0, s.DifferencePct);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.False(s.IsStale);

        var r = d.Receiver;
        Assert.Equal(TagKind.Totalizer, r.TagKind);
        Assert.Equal(5000, r.StartReading!.Value);
        Assert.Equal(5120, r.EndReading!.Value);
        Assert.Equal(op.Start, r.StartReading.ArchiveTime);
        Assert.Equal(op.End, r.EndReading.ArchiveTime);
        Assert.Equal(120, r.SignedTagDelta);
        Assert.Equal(120, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);
        Assert.False(r.IsStale);

        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        AssertNoAlarmFindings(d);
        AssertHasText(d.Verdict, "обе стороны подтверждаются тегами");
        AssertHasText(d.NextStep, "Действий не требуется");
    }

    [Fact]
    public void Case02_normal_unit_to_tank_totalizer_increases_inventory_increases()
    {
        var op = Op(2);
        var d = Diag(2);
        Assert.Equal(DemoNames.Unit1130, op.SourceName);
        Assert.Equal(DemoNames.Tank1150, op.ReceiverName);
        Assert.Equal(80.0, op.SourceMass);
        Assert.Equal(80.0, op.ReceiverMass);
        Assert.Equal(IssueFlags.None, d.Assessment.Flags);
        Assert.False(d.RequiresAttention);

        var s = d.Source;
        Assert.Equal(DemoNames.TagUnit1130Out, op.SourceTag);
        Assert.Equal(TagKind.Totalizer, s.TagKind);
        Assert.Equal(1000, s.StartReading!.Value);
        Assert.Equal(1080, s.EndReading!.Value);
        Assert.Equal(80, s.SignedTagDelta);
        Assert.Equal(80, s.ExpectedTagDelta);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);

        var r = d.Receiver;
        Assert.Equal(DemoNames.TagTank1150, op.ReceiverTag);
        Assert.Equal(TagKind.Inventory, r.TagKind);
        Assert.Equal(480, r.StartReading!.Value);
        Assert.Equal(560, r.EndReading!.Value);
        Assert.Equal(80, r.SignedTagDelta);
        Assert.Equal(80, r.ExpectedTagDelta);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);

        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        AssertNoAlarmFindings(d);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        AssertHasText(d.Verdict, "обе стороны подтверждаются тегами");
    }

    [Fact]
    public void Case03_receiver_zero_source_positive_source_confirmed_receiver_totalizer_unchanged()
    {
        var op = Op(3);
        var d = Diag(3);
        Assert.Equal(DemoNames.Unit1120, op.SourceName);
        Assert.Equal(DemoNames.Tank1160, op.ReceiverName);
        Assert.Equal(DemoNames.ProductDiesel, op.SourceProduct);
        Assert.Equal(45.0, op.SourceMass);
        Assert.Equal(0.0, op.ReceiverMass);
        Assert.Equal(0.0, op.ReceiverMeasuredMass); // ноль — валидная масса, не «нет данных»

        var a = d.Assessment;
        Assert.True(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.False(a.HasImbalance);
        Assert.False(a.HasManualInput);
        Assert.True(a.RequiresAttention);
        Assert.Equal(FindingSeverity.Critical, a.Severity);
        Assert.Equal(IssueAnalyzer.IssueZero, a.LegacyIssue);
        AssertHasText(a.IssueLabel, "приёмник 0 т");
        Assert.NotNull(Find(d, "mass.zero.receiver"));
        Assert.Equal(FindingSeverity.Critical, Find(d, "mass.zero.receiver")!.Severity);
        Assert.True(d.HasAlarm);
        Assert.Equal(FindingSeverity.Critical, d.Severity);

        // Источник: сумматор вырос на 45 → масса 45 подтверждена.
        var s = d.Source;
        Assert.Equal(TagKind.Totalizer, s.TagKind);
        Assert.Equal(95, s.StartReading!.Value);
        Assert.Equal(140, s.EndReading!.Value);
        Assert.Equal(45, s.ExpectedTagDelta);
        Assert.Equal(45, s.SignedTagDelta);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.NotNull(Find(d, "tag.confirmed.source"));

        // Приёмник: сумматор не менялся (500 → 500), Δ = 0; масса 0.
        var r = d.Receiver;
        Assert.Equal(TagKind.Totalizer, r.TagKind);
        Assert.Equal(500, r.StartReading!.Value);
        Assert.Equal(500, r.EndReading!.Value);
        Assert.Equal(0, r.SignedTagDelta);
        Assert.Equal(0, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.Equal(SideTagState.TagUnchanged, r.State);
        Assert.True(r.ConfirmedByTag); // нулевое изменение соответствует нулевой массе
        var unchanged = Find(d, "tag.unchanged.receiver");
        Assert.NotNull(unchanged);
        Assert.Equal(FindingSeverity.Warning, unchanged!.Severity);
        Assert.Equal(Side.Receiver, unchanged.Side);
        Assert.Null(Find(d, "tag.unaccounted.receiver")); // по тегу расхода не было
        Assert.Null(Find(d, "imbalance.confirmed"));
        Assert.Null(Find(d, "tag.mismatch.receiver"));
        Assert.Null(Find(d, "tag.stale.receiver"));
        Assert.Null(Find(d, "tag.reset.receiver"));

        AssertHasText(d.Verdict, "Нулевая масса приёмника");
        AssertHasText(d.Verdict, "тег не менялся");
        AssertHasText(d.Verdict, "источник подтверждается тегом");
        AssertHasText(d.NextStep, "Проверить, была ли фактическая перекачка");
    }

    [Fact]
    public void Case04_both_masses_zero_both_tags_unchanged_is_critical()
    {
        var op = Op(4);
        var d = Diag(4);
        Assert.Equal(DemoNames.Tank1170, op.SourceName);
        Assert.Equal(DemoNames.Unit1110, op.ReceiverName);
        Assert.Equal(DemoNames.ProductHeavyBenzin, op.SourceProduct);
        Assert.Equal(0.0, op.SourceMass);
        Assert.Equal(0.0, op.ReceiverMass);

        var a = d.Assessment;
        Assert.True(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.False(a.HasImbalance);
        Assert.True(a.RequiresAttention);
        Assert.Equal(FindingSeverity.Critical, a.Severity);
        Assert.Equal(IssueAnalyzer.IssueZero, a.LegacyIssue);
        Assert.NotNull(Find(d, "mass.zero.both"));
        Assert.Equal(FindingSeverity.Critical, Find(d, "mass.zero.both")!.Severity);
        Assert.Equal(FindingSeverity.Critical, d.Severity);
        Assert.True(d.HasAlarm);

        var s = d.Source;
        Assert.Equal(TagKind.Inventory, s.TagKind);
        Assert.Equal(650, s.StartReading!.Value);
        Assert.Equal(650, s.EndReading!.Value);
        Assert.Equal(0, s.SignedTagDelta);
        Assert.Equal(0, s.ExpectedTagDelta);
        Assert.Equal(SideTagState.TagUnchanged, s.State);
        Assert.True(s.ConfirmedByTag);

        var r = d.Receiver;
        Assert.Equal(TagKind.Totalizer, r.TagKind);
        Assert.Equal(3000, r.StartReading!.Value);
        Assert.Equal(3000, r.EndReading!.Value);
        Assert.Equal(0, r.SignedTagDelta);
        Assert.Equal(0, r.ExpectedTagDelta);
        Assert.Equal(SideTagState.TagUnchanged, r.State);
        Assert.True(r.ConfirmedByTag);

        Assert.Equal(FindingSeverity.Warning, Find(d, "tag.unchanged.source")!.Severity);
        Assert.Equal(FindingSeverity.Warning, Find(d, "tag.unchanged.receiver")!.Severity);
        Assert.Null(Find(d, "tag.confirmed.source"));
        Assert.Null(Find(d, "tag.confirmed.receiver"));
        Assert.Null(Find(d, "tag.unaccounted.source"));
        Assert.Null(Find(d, "tag.unaccounted.receiver"));
        Assert.Null(Find(d, "imbalance.confirmed"));

        AssertHasText(d.Verdict, "Обе массы нулевые");
        AssertHasText(d.Verdict, "источник — тег не менялся");
        AssertHasText(d.Verdict, "приёмник — тег не менялся");
        AssertHasText(d.NextStep, "Проверить, была ли фактическая перекачка");
    }

    [Fact]
    public void Case05_imbalance_confirmed_by_both_tags_is_instrument_or_loss_discrepancy()
    {
        var op = Op(5);
        var d = Diag(5);
        Assert.Equal(DemoNames.Unit1120, op.SourceName);
        Assert.Equal(DemoNames.Tank1160, op.ReceiverName);
        Assert.Equal(210.0, op.SourceMass);
        Assert.Equal(196.0, op.ReceiverMass);
        Assert.Equal(-14.0, op.Delta);
        Assert.Equal(14.0 / 210.0 * 100.0, op.DeltaPct!.Value, 9);
        Assert.Equal(6.6666666667, op.DeltaPct!.Value, 9);

        var a = d.Assessment;
        Assert.True(a.HasImbalance);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.False(a.HasManualInput);
        Assert.True(a.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, a.Severity);
        AssertHasText(a.LegacyIssue, "расхождение 6,7%");
        AssertHasText(a.IssueLabel, "Δ 6,7%");

        var s = d.Source;
        Assert.Equal(140, s.StartReading!.Value);
        Assert.Equal(350, s.EndReading!.Value);
        Assert.Equal(210, s.SignedTagDelta);
        Assert.Equal(210, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);

        var r = d.Receiver;
        Assert.Equal(500, r.StartReading!.Value);
        Assert.Equal(696, r.EndReading!.Value);
        Assert.Equal(196, r.SignedTagDelta);
        Assert.Equal(196, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);

        Assert.Equal(FindingSeverity.Warning, Find(d, "mass.imbalance")!.Severity);
        var confirmed = Find(d, "imbalance.confirmed");
        Assert.NotNull(confirmed);
        Assert.Equal(FindingSeverity.Warning, confirmed!.Severity);
        AssertHasText(confirmed.Detail, "Расхождение");
        AssertHasText(confirmed.Detail, "расхождение измерений или фактические потери");
        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        Assert.Null(Find(d, "tag.mismatch.source"));
        Assert.Null(Find(d, "tag.mismatch.receiver"));
        Assert.Null(Find(d, "tag.stale.source"));
        Assert.Null(Find(d, "tag.stale.receiver"));
        Assert.Null(Find(d, "tag.reset.source"));

        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.True(d.HasAlarm);
        AssertHasText(d.Verdict, "Расхождение 14 т (6,7%): приёмник меньше источника");
        AssertHasText(d.Verdict, "Обе массы подтверждаются тегами");
        AssertHasText(d.Verdict, "расхождение измерений или фактические потери");
        AssertHasText(d.NextStep, "Проверить погрешность приборов");
    }

    [Fact]
    public void Case06_imbalance_with_unconfirmed_receiver_mass_points_to_accounting_side()
    {
        var op = Op(6);
        var d = Diag(6);
        Assert.Equal(DemoNames.Tank1180, op.SourceName);
        Assert.Equal(DemoNames.Unit1130, op.ReceiverName);
        Assert.Equal(120.0, op.SourceMass);
        Assert.Equal(104.0, op.ReceiverMass);
        Assert.Equal(16.0 / 120.0 * 100.0, op.DeltaPct!.Value, 9);
        Assert.Equal(13.3333333333, op.DeltaPct!.Value, 9);

        var a = d.Assessment;
        Assert.True(a.HasImbalance);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.True(a.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, a.Severity);
        AssertHasText(a.LegacyIssue, "расхождение 13,3%");

        // Источник: запас 700 → 580, снижение 120 совпадает с массой 120 → подтверждён.
        var s = d.Source;
        Assert.Equal(TagKind.Inventory, s.TagKind);
        Assert.Equal(700, s.StartReading!.Value);
        Assert.Equal(580, s.EndReading!.Value);
        Assert.Equal(-120, s.SignedTagDelta);
        Assert.Equal(120, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.NotNull(Find(d, "tag.confirmed.source"));

        // Приёмник: масса 104, а сумматор вырос на 111,5 (5120 → 5231,5) → не подтверждается.
        var r = d.Receiver;
        Assert.Equal(TagKind.Totalizer, r.TagKind);
        Assert.Equal(5120, r.StartReading!.Value);
        Assert.Equal(5231.5, r.EndReading!.Value);
        Assert.Equal(111.5, r.SignedTagDelta);
        Assert.Equal(111.5, r.ExpectedTagDelta);
        Assert.Equal(104 - 111.5, r.MassMinusExpected!.Value, 9);
        Assert.Equal(7.5 / 111.5 * 100.0, r.DifferencePct!.Value, 9);
        Assert.False(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Inconsistent, r.State);
        Assert.Equal(104.0, r.Mass);
        Assert.Equal(104.0, r.MeasuredMass);
        Assert.Null(r.ManualMass);

        var mismatch = Find(d, "tag.mismatch.receiver");
        Assert.NotNull(mismatch);
        Assert.Equal(FindingSeverity.Warning, mismatch!.Severity);
        Assert.Equal(Side.Receiver, mismatch.Side);
        AssertHasText(mismatch.Title, "не подтверждается тегом");
        AssertHasText(mismatch.Detail, "104");
        AssertHasText(mismatch.Detail, "111,5");
        Assert.Null(Find(d, "tag.mismatch.source"));
        Assert.Null(Find(d, "imbalance.confirmed")); // одна сторона не подтверждена
        Assert.NotNull(Find(d, "mass.imbalance"));
        Assert.Null(Find(d, "tag.reset.source"));
        Assert.Null(Find(d, "tag.stale.source"));
        Assert.Null(Find(d, "tag.stale.receiver"));

        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.True(d.HasAlarm);
        AssertHasText(d.Verdict, "Расхождение 16 т (13,3%): приёмник меньше источника");
        AssertHasText(d.Verdict, "Сторона приёмника не подтверждается тегом");
        AssertHasText(d.Verdict, "Источник тегом подтверждается");
        Assert.DoesNotContain("Обе массы подтверждаются тегами", d.Verdict);
        AssertHasText(d.NextStep, "Сверить массу неподтверждённой стороны");
        AssertHasText(d.NextStep, "искать причину в учёте");
    }

    [Fact]
    public void Case07_manual_receiver_input_uses_effective_masses_and_both_tags_confirm()
    {
        var op = Op(7);
        var d = Diag(7);
        Assert.Equal(DemoNames.Tank1170, op.SourceName);
        Assert.Equal(DemoNames.Unit1110, op.ReceiverName);
        Assert.Equal(DemoNames.ProductHeavyBenzin, op.SourceProduct);

        // Приборные и ручные массы хранятся раздельно; эффективные — 75 / 75.
        Assert.Equal(75.0, op.SourceMeasuredMass);
        Assert.Null(op.ManualSourceMass);
        Assert.Equal(70.0, op.ReceiverMeasuredMass);
        Assert.Equal(75.0, op.ManualReceiverMass);
        Assert.Equal(75.0, op.AppliedManualReceiverMass);
        Assert.Null(op.AppliedManualSourceMass);
        Assert.True(op.HasManualReceiver);
        Assert.False(op.HasManualSource);
        Assert.True(op.HasManualInput);
        Assert.Equal(75.0, op.SourceMass);
        Assert.Equal(75.0, op.ReceiverMass);
        Assert.Equal(0.0, op.DeltaPct);

        var a = d.Assessment;
        Assert.Equal(IssueFlags.ManualInput, a.Flags);
        Assert.False(a.RequiresAttention);
        Assert.False(a.HasImbalance);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.Equal(FindingSeverity.Info, a.Severity);
        Assert.Equal("", a.LegacyIssue);
        AssertHasText(a.IssueLabel, "ручной ввод");
        var manual = Find(d, "mass.manual");
        Assert.NotNull(manual);
        Assert.Equal(FindingSeverity.Info, manual!.Severity);
        AssertHasText(manual.Detail, "приёмник: вручную 75 т");
        AssertHasText(manual.Detail, "приборная 70 т");
        Assert.DoesNotContain("источник: вручную", manual.Detail, StringComparison.OrdinalIgnoreCase);

        // Оба тега соответствуют ЭФФЕКТИВНЫМ массам 75 / 75.
        var s = d.Source;
        Assert.Equal(650, s.StartReading!.Value);
        Assert.Equal(575, s.EndReading!.Value);
        Assert.Equal(-75, s.SignedTagDelta);
        Assert.Equal(75, s.ExpectedTagDelta);
        Assert.Equal(75, s.Mass);
        Assert.Equal(75, s.MeasuredMass);
        Assert.Null(s.ManualMass);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.False(s.IsStale);

        var r = d.Receiver;
        Assert.Equal(3000, r.StartReading!.Value);
        Assert.Equal(3075, r.EndReading!.Value);
        Assert.Equal(75, r.SignedTagDelta);
        Assert.Equal(75, r.ExpectedTagDelta);
        Assert.Equal(75, r.Mass);
        Assert.Equal(70, r.MeasuredMass);
        Assert.Equal(75, r.ManualMass);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);
        Assert.False(r.IsStale);

        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        AssertNoAlarmFindings(d);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        Assert.True(d.HasManualInput);
        Assert.False(d.HasAlarm);
        AssertHasText(d.Verdict, "Массы в допуске");
        AssertHasText(d.Verdict, "есть ручной ввод массы");
        AssertHasText(d.Verdict, "Обе массы подтверждаются тегами");
        AssertHasText(d.NextStep, "Сверить ручной ввод");
    }

    [Fact]
    public void Case08_totalizer_reset_is_suspected_and_receiver_stock_still_confirms_balance()
    {
        var op = Op(8);
        var d = Diag(8);
        Assert.Equal(DemoNames.Unit1120, op.SourceName);
        Assert.Equal(DemoNames.Tank1160, op.ReceiverName);
        Assert.Equal(38.5, op.SourceMass);
        Assert.Equal(38.5, op.ReceiverMass);
        Assert.Equal(0.0, op.DeltaPct);
        Assert.True(op.Start < D.ResetAt && D.ResetAt < op.End, "Операция 8 должна пересекать момент сброса");
        Assert.Equal(ShiftStart.AddMinutes(280), op.Start);
        Assert.Equal(ShiftStart.AddMinutes(330), op.End);
        Assert.Equal(D.ResetAt, ShiftStart.AddMinutes(300));

        var a = d.Assessment;
        Assert.Equal(IssueFlags.None, a.Flags);
        Assert.False(a.RequiresAttention);
        Assert.False(a.HasImbalance);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.Equal(FindingSeverity.Info, a.Severity);
        Assert.Equal("", a.LegacyIssue);

        // Источник: сырое начало 350, конец 38,5 — показания снизились → сброс, Δ недействительна.
        var s = d.Source;
        Assert.Equal(TagKind.Totalizer, s.TagKind);
        Assert.Equal(350, s.StartReading!.Value);
        Assert.Equal(38.5, s.EndReading!.Value);
        Assert.True(s.EndReading.Value < s.StartReading.Value);
        Assert.Equal(op.Start, s.StartReading.ArchiveTime);
        Assert.Equal(op.End, s.EndReading.ArchiveTime);
        Assert.Equal(38.5 - 350, s.SignedTagDelta!.Value, 9);
        Assert.Equal(-311.5, s.SignedTagDelta!.Value, 9);
        Assert.Null(s.ExpectedTagDelta);
        Assert.Null(s.MassMinusExpected);
        Assert.Null(s.DifferencePct);
        Assert.Null(s.ConfirmedByTag);
        Assert.Equal(SideTagState.ResetSuspected, s.State);
        Assert.True(s.IsResetSuspected);
        Assert.False(s.IsStale);
        var resetFinding = Find(d, "tag.reset.source");
        Assert.NotNull(resetFinding);
        Assert.Equal(FindingSeverity.Warning, resetFinding!.Severity);
        Assert.Equal(Side.Source, resetFinding.Side);
        AssertHasText(resetFinding.Title, "сброс/обнуление сумматора");
        AssertHasText(resetFinding.Detail, "350");
        AssertHasText(resetFinding.Detail, "38,5");
        Assert.Null(Find(d, "tag.reset.receiver"));
        Assert.Null(Find(d, "tag.mismatch.source"));
        Assert.Null(Find(d, "tag.unchanged.source"));

        // Приёмник: запас резервуара 300 → 338,5 (+38,5) подтверждает массу 38,5.
        var r = d.Receiver;
        Assert.Equal(TagKind.Inventory, r.TagKind);
        Assert.Equal(300, r.StartReading!.Value);
        Assert.Equal(338.5, r.EndReading!.Value);
        Assert.Equal(38.5, r.SignedTagDelta);
        Assert.Equal(38.5, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);
        Assert.False(r.IsStale);
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        Assert.Null(Find(d, "tag.stale.source"));
        Assert.Null(Find(d, "tag.stale.receiver"));

        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.True(d.HasAlarm);
        AssertHasText(d.Verdict, "Массы в допуске, но есть замечания по тегам");
        AssertHasText(d.Verdict, "сброс/обнуление сумматора");
        AssertHasText(d.Verdict, "Δ недостоверна");
        Assert.DoesNotContain("Действий не требуется", d.NextStep, StringComparison.OrdinalIgnoreCase);
        AssertHasText(d.NextStep, "Проверить сброс/обнуление сумматора в тренде");
        AssertHasText(d.NextStep, "арифметическую Δ тега использовать нельзя");
    }

    [Fact]
    public void Case09_stale_source_reading_warns_but_delta_still_confirms_mass()
    {
        var op = Op(9);
        var d = Diag(9);
        Assert.Equal(DemoNames.Tank1190, op.SourceName);
        Assert.Equal(DemoNames.Unit1120, op.ReceiverName);
        Assert.Equal(DemoNames.ProductDiesel, op.SourceProduct);
        Assert.Equal(58.0, op.SourceMass);
        Assert.Equal(58.0, op.ReceiverMass);
        Assert.Equal(0.0, op.DeltaPct);
        Assert.Equal(D.StaleAt, op.Start);
        Assert.Equal(ShiftStart.AddMinutes(360), op.Start);
        Assert.Equal(D.StaleArchiveTime, ShiftStart.AddMinutes(300));

        var a = d.Assessment;
        Assert.Equal(IssueFlags.None, a.Flags);
        Assert.False(a.RequiresAttention);
        Assert.False(a.HasImbalance);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.Equal(FindingSeverity.Info, a.Severity);
        Assert.Equal("", a.LegacyIssue);

        // Источник: запас 420 → 362, Δ = −58 совпадает с массой 58; НО начало устарело на 60 минут.
        var s = d.Source;
        Assert.Equal(TagKind.Inventory, s.TagKind);
        Assert.Equal(420, s.StartReading!.Value);
        Assert.Equal(362, s.EndReading!.Value);
        Assert.Equal(op.Start, s.StartReading.RequestedAt);
        Assert.Equal(D.StaleArchiveTime, s.StartReading.ArchiveTime);
        Assert.Equal(TimeSpan.FromMinutes(60), op.Start - s.StartReading.ArchiveTime!.Value);
        Assert.True((op.Start - s.StartReading.ArchiveTime!.Value) >= TimeSpan.FromMinutes(30));
        Assert.Equal(TimeSpan.FromMinutes(60), s.StartReading.ArchiveAge!.Value);
        Assert.True(s.StartReading.IsStale(TimeSpan.FromMinutes(15)));
        Assert.True(s.StartReading.IsStale(TimeSpan.FromMinutes(30)));
        Assert.False(s.EndReading.IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal(op.End, s.EndReading.ArchiveTime);
        Assert.Equal(TimeSpan.Zero, s.EndReading.ArchiveAge!.Value);
        Assert.Equal(-58, s.SignedTagDelta);
        Assert.Equal(58, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.True(s.IsStale);
        AssertHasText(s.StatusLabel, "устарело");

        // Приёмник: сумматор 38,5 → 96,5 (+58), обе границы свежие.
        var r = d.Receiver;
        Assert.Equal(TagKind.Totalizer, r.TagKind);
        Assert.Equal(38.5, r.StartReading!.Value);
        Assert.Equal(96.5, r.EndReading!.Value);
        Assert.Equal(op.Start, r.StartReading.ArchiveTime);
        Assert.Equal(op.End, r.EndReading.ArchiveTime);
        Assert.False(r.StartReading.IsStale(TimeSpan.FromMinutes(15)));
        Assert.False(r.EndReading.IsStale(TimeSpan.FromMinutes(15)));
        Assert.Equal(58, r.SignedTagDelta);
        Assert.Equal(58, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);
        Assert.False(r.IsStale);

        var staleFinding = Find(d, "tag.stale.source");
        Assert.NotNull(staleFinding);
        Assert.Equal(FindingSeverity.Warning, staleFinding!.Severity);
        Assert.Equal(Side.Source, staleFinding.Side);
        AssertHasText(staleFinding.Title, "Устаревшее значение PI по тегу источника");
        AssertHasText(staleFinding.Detail, "на 1 ч раньше");
        AssertHasText(staleFinding.Detail, "17:00:01");
        Assert.Null(Find(d, "tag.stale.receiver"));
        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        Assert.Null(Find(d, "tag.mismatch.source"));
        Assert.Null(Find(d, "tag.mismatch.receiver"));
        Assert.Null(Find(d, "tag.reset.source"));
        Assert.Null(Find(d, "tag.unchanged.source"));
        Assert.Null(Find(d, "tag.unchanged.receiver"));
        Assert.Null(Find(d, "mass.imbalance"));
        Assert.Null(Find(d, "imbalance.confirmed"));
        Assert.Null(Find(d, "mass.zero.source"));
        Assert.Null(Find(d, "mass.zero.receiver"));

        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.True(d.HasAlarm);
        AssertHasText(d.Verdict, "Массы в допуске, но есть замечания по тегам");
        AssertHasText(d.Verdict, "значение PI устарело");
        Assert.DoesNotContain("Действий не требуется", d.Verdict, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Действий не требуется", d.NextStep, StringComparison.OrdinalIgnoreCase);
        AssertHasText(d.NextStep, "Проверить, обновляется ли тег");
        AssertHasText(d.NextStep, "не оборвался ли сбор");
    }

    [Fact]
    public void Case10_virtual_line_without_receiver_tag_gets_tag_suggestion_from_other_operation()
    {
        var op = Op(10);
        var d = Diag(10);
        Assert.Equal(DemoNames.Unit1130, op.SourceName);
        Assert.Equal(DemoNames.VirtualLine12, op.ReceiverName);
        Assert.Equal(DemoNames.TagUnit1130Out, op.SourceTag);
        Assert.Null(op.ReceiverTag); // тег приёмника на операции не указан
        Assert.Equal(42.0, op.SourceMass);
        Assert.Equal(42.0, op.ReceiverMass);
        Assert.Equal(0.0, op.DeltaPct);

        var a = d.Assessment;
        Assert.Equal(IssueFlags.None, a.Flags);
        Assert.False(a.RequiresAttention);
        Assert.False(a.HasMissingMass);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasImbalance);
        Assert.Equal(FindingSeverity.Info, a.Severity);

        // Источник: сумматор 1080 → 1122 (+42) подтверждает массу 42.
        var s = d.Source;
        Assert.Equal(TagKind.Totalizer, s.TagKind);
        Assert.Equal(1080, s.StartReading!.Value);
        Assert.Equal(1122, s.EndReading!.Value);
        Assert.Equal(42, s.SignedTagDelta);
        Assert.Equal(42, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.NotNull(Find(d, "tag.confirmed.source"));

        // Приёмник: тега нет, PI не читается; масса 42.
        var r = d.Receiver;
        Assert.Null(r.Tag);
        Assert.False(r.HasTag);
        Assert.False(r.HasReadings);
        Assert.False(r.HasValues);
        Assert.Equal(SideTagState.NoTag, r.State);
        Assert.Null(r.ConfirmedByTag);
        Assert.Null(r.SignedTagDelta);
        Assert.Null(r.ExpectedTagDelta);
        Assert.Null(r.StartReading);
        Assert.Null(r.EndReading);
        Assert.Equal(42, r.Mass);

        // Подсказка TagGraph: у виртуальной линии есть тег в операции 11 (она там источник).
        var other = Op(11);
        Assert.Equal(DemoNames.VirtualLine12, other.SourceName);
        Assert.Equal(DemoNames.TagVirtualLine12, other.SourceTag);
        Assert.Equal("DEMO:VL12:Q_BENZIN_OUT_SUM:T", other.SourceTag);

        var directContext = TagGraph.BuildContext(op, D.Operations);
        var suggestion = Assert.Single(directContext.Suggestions, sg => sg.Side == Side.Receiver);
        Assert.Equal(DemoNames.TagVirtualLine12, suggestion.Tag);
        Assert.Equal(Side.Receiver, suggestion.Side);
        Assert.True(suggestion.Occurrences >= 1);
        AssertHasText(suggestion.Reason, "Виртуальная линия 12");
        Assert.DoesNotContain(directContext.Suggestions, sg => sg.Side == Side.Source);
        Assert.Equal(DemoNames.TagVirtualLine12, d.TagContext.Suggestions.Single(sg => sg.Side == Side.Receiver).Tag);
        Assert.All(d.TagContext.Suggestions, sg => Assert.Equal(DemoNames.TagVirtualLine12, sg.Tag));

        var suggestionFinding = Find(d, "tag.suggestion.receiver");
        Assert.NotNull(suggestionFinding);
        Assert.Equal(FindingSeverity.Info, suggestionFinding!.Severity);
        Assert.Equal(Side.Receiver, suggestionFinding.Side);
        AssertHasText(suggestionFinding.Title, "Тег стороны не указан");
        AssertHasText(suggestionFinding.Detail, "DEMO:VL12:Q_BENZIN_OUT_SUM:T");
        Assert.Null(Find(d, "tag.suggestion.source"));
        Assert.Null(Find(d, "tag.readerror.receiver"));
        AssertNoAlarmFindings(d);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        Assert.False(d.HasAlarm);
        // Отсутствие тега приёмника — замечание в вердикте (не Warning-finding): масса подтверждена
        // источником, но сторона приёмника тегом не проверена; в следующем шаге — привязка тега и подсказки.
        AssertHasText(d.Verdict, "Массы в допуске");
        AssertHasText(d.Verdict, "замечания по тегам");
        AssertHasText(d.Verdict, "приёмник: тег не указан");
        AssertHasText(d.NextStep, "Проверить привязку тега стороны");
        AssertHasText(d.NextStep, "возможные теги из других операций");
    }

    [Fact]
    public void Case11_virtual_line_to_tank_totalizer_and_inventory_confirm_each_other()
    {
        var op = Op(11);
        var d = Diag(11);
        Assert.Equal(DemoNames.VirtualLine12, op.SourceName);
        Assert.Equal(DemoNames.Tank1150, op.ReceiverName);
        Assert.Equal(DemoNames.TagVirtualLine12, op.SourceTag);
        Assert.Equal(DemoNames.TagTank1150, op.ReceiverTag);
        Assert.Equal(18.0, op.SourceMass);
        Assert.Equal(18.0, op.ReceiverMass);

        Assert.Equal(IssueFlags.None, d.Assessment.Flags);
        Assert.False(d.RequiresAttention);
        Assert.False(d.Assessment.HasImbalance);

        var s = d.Source;
        Assert.Equal(TagKind.Totalizer, s.TagKind);
        Assert.Equal(200, s.StartReading!.Value);
        Assert.Equal(218, s.EndReading!.Value);
        Assert.Equal(18, s.SignedTagDelta);
        Assert.Equal(18, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);

        var r = d.Receiver;
        Assert.Equal(TagKind.Inventory, r.TagKind);
        Assert.Equal(560, r.StartReading!.Value);
        Assert.Equal(578, r.EndReading!.Value);
        Assert.Equal(18, r.SignedTagDelta);
        Assert.Equal(18, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);

        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        AssertNoAlarmFindings(d);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        Assert.False(d.HasAlarm);
        AssertHasText(d.Verdict, "обе стороны подтверждаются тегами");
        AssertHasText(d.NextStep, "Действий не требуется");
    }

    [Fact]
    public void Case12_open_operation_uses_processed_time_as_end_and_tags_confirm()
    {
        var op = Op(12);
        var d = Diag(12);
        Assert.Equal(12, op.RowNumber);
        Assert.Equal(DemoNames.Tank1180, op.SourceName);
        Assert.Equal(DemoNames.Unit1130, op.ReceiverName);
        Assert.Null(op.End);
        Assert.True(op.IsOpen);
        Assert.Equal(ShiftStart.AddHours(23), op.Start);
        Assert.Equal(ShiftStart.AddMinutes(23 * 60), op.Start);
        Assert.Equal(new DateTime(2026, 12, 8, 11, 0, 1), op.Start);
        Assert.Equal(ShiftStart.AddDays(1), op.Start.AddHours(1)); // ровно за час до конца смены
        Assert.Equal(D.ShiftEnd, D.Snapshot.LoadedAt); // время разбора = LoadedAt = конец смены
        Assert.Equal(D.Snapshot.LoadedAt, D.ProcessedAt);
        Assert.True(D.Range.Includes(op));
        Assert.Equal(33.0, op.SourceMass);
        Assert.Equal(33.0, op.ReceiverMass);

        var a = d.Assessment;
        Assert.Equal(IssueFlags.OpenOperation, a.Flags);
        Assert.True(a.IsOpen);
        Assert.False(a.RequiresAttention);
        Assert.False(a.HasImbalance);
        Assert.False(a.HasZeroMass);
        Assert.False(a.HasMissingMass);
        Assert.False(a.HasManualInput);
        Assert.Equal(FindingSeverity.Info, a.Severity);
        Assert.Equal("", a.LegacyIssue);
        AssertHasText(a.IssueLabel, "не закрыта");
        var openFinding = Find(d, "operation.open");
        Assert.NotNull(openFinding);
        Assert.Equal(FindingSeverity.Info, openFinding!.Severity);
        AssertHasText(openFinding.Title, "Операция не закрыта");

        Assert.True(d.IsOpen);
        Assert.True(d.ProcessedAt == D.ProcessedAt);
        Assert.Equal(D.ShiftEnd, d.ProcessedAt);
        Assert.Equal(op.Start, d.Source.StartMoment);
        Assert.Equal(D.ProcessedAt, d.Source.EndMoment);
        Assert.Equal(op.Start, d.Receiver.StartMoment);
        Assert.Equal(D.ProcessedAt, d.Receiver.EndMoment);

        // Источник: запас 580 → 547 на момент разбора (12:00:01 следующего дня); снижение 33 = массе 33.
        var s = d.Source;
        Assert.Equal(TagKind.Inventory, s.TagKind);
        Assert.Equal(580, s.StartReading!.Value);
        Assert.Equal(547, s.EndReading!.Value);
        Assert.Equal(op.Start, s.StartReading.RequestedAt);
        Assert.Equal(D.ProcessedAt, s.EndReading.RequestedAt);
        Assert.Equal(D.ProcessedAt, s.EndReading.ArchiveTime);
        Assert.Equal(D.Snapshot.LoadedAt, s.EndReading.ArchiveTime);
        Assert.Equal(-33, s.SignedTagDelta);
        Assert.Equal(33, s.ExpectedTagDelta);
        Assert.Equal(0, s.MassMinusExpected);
        Assert.True(s.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, s.State);
        Assert.False(s.IsStale);

        // Приёмник: сумматор 5231,5 → 5264,5 (+33) подтверждает 33 т.
        var r = d.Receiver;
        Assert.Equal(TagKind.Totalizer, r.TagKind);
        Assert.Equal(5231.5, r.StartReading!.Value);
        Assert.Equal(5264.5, r.EndReading!.Value);
        Assert.Equal(op.Start, r.StartReading.RequestedAt);
        Assert.Equal(D.ProcessedAt, r.EndReading.RequestedAt);
        Assert.Equal(D.ProcessedAt, r.EndReading.ArchiveTime);
        Assert.Equal(33, r.SignedTagDelta);
        Assert.Equal(33, r.ExpectedTagDelta);
        Assert.Equal(0, r.MassMinusExpected);
        Assert.True(r.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, r.State);
        Assert.False(r.IsStale);

        Assert.NotNull(Find(d, "tag.confirmed.source"));
        Assert.NotNull(Find(d, "tag.confirmed.receiver"));
        AssertNoAlarmFindings(d);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        Assert.False(d.HasAlarm);
        AssertHasText(d.Verdict, "Массы в допуске");
        AssertHasText(d.Verdict, "операция не закрыта");
        AssertHasText(d.Verdict, "Обе массы подтверждаются тегами");
        AssertHasText(d.NextStep, "Проверить, должна ли операция быть закрыта");
        AssertHasText(d.NextStep, "конец периода — время разбора");
    }

    // ------------------------------------------------------------------ aggregate checks

    [Fact]
    public void Assessment_summary_matches_expected_flags_attention_and_severity()
    {
        var expectedFlags = new Dictionary<int, IssueFlags>
        {
            [1] = IssueFlags.None,
            [2] = IssueFlags.None,
            [3] = IssueFlags.ZeroMass,
            [4] = IssueFlags.ZeroMass,
            [5] = IssueFlags.Imbalance,
            [6] = IssueFlags.Imbalance,
            [7] = IssueFlags.ManualInput,
            [8] = IssueFlags.None,
            [9] = IssueFlags.None,
            [10] = IssueFlags.None,
            [11] = IssueFlags.None,
            [12] = IssueFlags.OpenOperation
        };

        foreach (var (row, flags) in expectedFlags)
        {
            var d = Diag(row);
            Assert.Equal(row, d.Operation.RowNumber);
            Assert.Equal(flags, d.Assessment.Flags);
        }

        // Требуют разбора только 3 (нулевой приёмник), 4 (оба нуля), 5 и 6 (разбаланс).
        Assert.Equal(new[] { 3, 4, 5, 6 }, All.Where(d => d.RequiresAttention).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 3, 4 }, All.Where(d => d.Assessment.Severity == FindingSeverity.Critical).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 5, 6 }, All.Where(d => d.Assessment.Severity == FindingSeverity.Warning).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 1, 2, 7, 8, 9, 10, 11, 12 }, All.Where(d => d.Assessment.Severity == FindingSeverity.Info).Select(d => d.Operation.RowNumber).ToArray());

        // Все «не требующие внимания» кейсы действительно без missing/zero/imbalance и в допуске 5%.
        foreach (var d in All.Where(d => !d.RequiresAttention))
        {
            var op = d.Operation;
            Assert.False(d.Assessment.HasMissingMass, $"Кейс {op.RowNumber}: неожиданно нет массы");
            Assert.False(d.Assessment.HasZeroMass, $"Кейс {op.RowNumber}: неожиданный ноль");
            Assert.False(d.Assessment.HasImbalance, $"Кейс {op.RowNumber}: неожиданный разбаланс");
            Assert.NotNull(op.SourceMass);
            Assert.NotNull(op.ReceiverMass);
            Assert.True(op.SourceMass > 0, $"Кейс {op.RowNumber}: источник должен быть > 0");
            Assert.True(op.ReceiverMass > 0, $"Кейс {op.RowNumber}: приёмник должен быть > 0");
            Assert.True(op.DeltaPct is null or <= 5.0, $"Кейс {op.RowNumber}: расхождение {op.DeltaPct}% > 5%");
        }
        foreach (var d in All.Where(d => d.RequiresAttention))
        {
            Assert.True(d.Assessment.HasZeroMass || d.Assessment.HasImbalance || d.Assessment.HasMissingMass);
        }

        // Итоговая тяжесть разбора: Critical — 3,4; Warning — 5,6,8,9 (сброс/устаревание — замечания по тегам); Info — остальные.
        Assert.Equal(new[] { 3, 4 }, All.Where(d => d.Severity == FindingSeverity.Critical).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 5, 6, 8, 9 }, All.Where(d => d.Severity == FindingSeverity.Warning).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 1, 2, 7, 10, 11, 12 }, All.Where(d => d.Severity == FindingSeverity.Info).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 3, 4, 5, 6, 8, 9 }, All.Where(d => d.HasAlarm).Select(d => d.Operation.RowNumber).ToArray());

        Assert.All(All, d => Assert.True(d.HasPiValues, $"Кейс {d.Operation.RowNumber}: хотя бы одна сторона должна иметь значения PI"));
        Assert.Equal(1, All.Count(d => d.HasManualInput));
        Assert.Equal(1, All.Count(d => d.IsOpen));
        Assert.Equal(0, All.Count(d => d.Findings.Any(f => f.Code.StartsWith("tag.readerror", StringComparison.Ordinal))));
        Assert.Equal(new[] { 10 }, All.Where(d => d.Findings.Any(f => f.Code.StartsWith("tag.suggestion", StringComparison.Ordinal))).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 8 }, All.Where(d => d.Findings.Any(f => f.Code == "tag.reset.source" || f.Code == "tag.reset.receiver" || f.Code == "tag.direction.source" || f.Code == "tag.direction.receiver")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 9 }, All.Where(d => d.Findings.Any(f => f.Code == "tag.stale.source" || f.Code == "tag.stale.receiver")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 5 }, All.Where(d => d.Findings.Any(f => f.Code == "imbalance.confirmed")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 6 }, All.Where(d => d.Findings.Any(f => f.Code == "tag.mismatch.source" || f.Code == "tag.mismatch.receiver")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 3 }, All.Where(d => d.Findings.Any(f => f.Code == "tag.unchanged.source" || f.Code == "tag.unchanged.receiver") && d.Operation.RowNumber == 3).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 3, 4 }, All.Where(d => d.Findings.Any(f => f.Code.StartsWith("tag.unchanged", StringComparison.Ordinal))).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 7 }, All.Where(d => d.Findings.Any(f => f.Code == "mass.manual")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 3 }, All.Where(d => d.Findings.Any(f => f.Code == "mass.zero.receiver")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 4 }, All.Where(d => d.Findings.Any(f => f.Code == "mass.zero.both")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 12 }, All.Where(d => d.Findings.Any(f => f.Code == "operation.open")).Select(d => d.Operation.RowNumber).ToArray());
        Assert.Equal(new[] { 5, 6 }, All.Where(d => d.Findings.Any(f => f.Code == "mass.imbalance")).Select(d => d.Operation.RowNumber).ToArray());
        // Ни один кейс не даёт «по тегу расход есть, а масса 0»: нулевые кейсы 3/4 имеют неизменные теги.
        Assert.DoesNotContain(All.SelectMany(d => d.Findings), f => f.Code.StartsWith("tag.unaccounted", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildBoundaryCache_provides_readings_used_by_diagnoses_including_open_end_and_stale_start()
    {
        var cache = D.BuildBoundaryCache();
        var op9 = Op(9);
        var cachedStale = cache.Get(op9.SourceTag, op9.Start);
        Assert.NotNull(cachedStale);
        Assert.Equal(420, cachedStale!.Value);
        Assert.Equal(D.StaleArchiveTime, cachedStale.ArchiveTime);
        Assert.True(cachedStale.IsStale(TimeSpan.FromMinutes(15)));

        var op12 = Op(12);
        var cachedOpenEnd = cache.Get(op12.ReceiverTag, D.ProcessedAt);
        Assert.NotNull(cachedOpenEnd);
        Assert.Equal(5264.5, cachedOpenEnd!.Value);
        Assert.Equal(D.ProcessedAt, cachedOpenEnd.ArchiveTime);
        Assert.Equal(D.Snapshot.LoadedAt, cachedOpenEnd.RequestedAt);
        Assert.Null(cache.Get(op12.ReceiverTag, op12.Start.AddMinutes(30))); // в кэше только границы, не произвольные моменты
        Assert.Null(cache.Get(null, D.ProcessedAt));

        // Кэш покрывает все непустые теги на обеих границах каждой операции.
        foreach (var op in D.Operations)
        {
            var end = op.End ?? D.ProcessedAt;
            foreach (var tag in new[] { op.SourceTag, op.ReceiverTag }.Where(t => !string.IsNullOrWhiteSpace(t)))
            {
                Assert.NotNull(cache.Get(tag, op.Start));
                Assert.NotNull(cache.Get(tag, end));
            }
        }
        Assert.True(cache.Count > 0);
    }
}
