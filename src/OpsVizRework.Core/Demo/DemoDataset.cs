using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Demo;

/// <summary>
/// Встроенный демонстрационный набор: 12 синтетических операций за предыдущие
/// завершённые операционные сутки (12:00–12:00) и согласованный с ними
/// детерминированный архив PI. Явно помечен: Origin = Demo, все объекты с
/// префиксом «ДЕМО:», теги — «DEMO:».
///
/// Кейсы (RowNumber = 1..12, он же идентификатор кейса; порядок списка — по кейсам):
///  1. Резервуар 1140 → Установка 1130, бензин, 120/120 т: запас источника −120, сумматор приёмника +120.
///  2. Установка 1130 → Резервуар 1150, бензин, 80/80 т: сумматор источника +80, запас приёмника +80.
///  3. Установка 1120 → Резервуар 1160, дизель, 45/0 т: приёмник 0, его сумматор не менялся → Critical.
///  4. Резервуар 1170 → Установка 1110, тяжёлый бензин, 0/0 т: оба тега не менялись → Critical.
///  5. Установка 1120 → Резервуар 1160, дизель, 210/196 т: разбаланс 6,67%, оба тега подтверждают свои массы.
///  6. Резервуар 1180 → Установка 1130, бензин, 120/104 т: разбаланс 13,33%; источник −120 подтверждён,
///     сумматор приёмника +111,5 при массе 104 → приёмник не подтверждён (Inconsistent).
///  7. Резервуар 1170 → Установка 1110, тяжёлый бензин: приборные 75/70, ручной ввод приёмника 75;
///     эффективные 75/75, оба тега соответствуют эффективным массам; есть base-finding manual.
///  8. Установка 1120 → Резервуар 1160, дизель, 38,5/38,5 т: операция пересекает сброс сумматора
///     источника в 17:00:01 (350 → 0), конец 38,5 < начала 350 → ResetSuspected; приёмник подтверждён.
///  9. Резервуар 1190 → Установка 1120, дизель, 58/58 т: на начало операции значение источника
///     устарело на 60 минут (ArchiveTime 17:00:01 при запросе 18:00:01), Δ = −58 совпадает с массой;
///     остальные границы свежие → IsStale, предупреждение tag.stale.source.
/// 10. Установка 1130 → Виртуальная линия 12, бензин, 42/42 т: у приёмника нет тега; у линии есть тег
///     в операции 11 → TagGraph даёт подсказку для стороны «приёмник».
/// 11. Виртуальная линия 12 → Резервуар 1150, бензин, 18/18 т: свой сумматор +18, запас приёмника +18.
/// 12. Резервуар 1180 → Установка 1130, бензин, 33/33 т: открытая (End = null), началась за час до конца
///     смены; конец для чтения PI/разбора = ProcessedAt = LoadedAt = конец смены; теги подтверждают.
///
/// Все остальные кейсы (кроме 3, 4, 5, 6, 8, 9 как источников предупреждений/критики)
/// не имеют missing/zero/imbalance сверх допуска 5%.
/// </summary>
public sealed class DemoDataset
{
    private DemoDataset(DataSnapshot snapshot, DemoPiArchive archive, IReadOnlyList<AuditEntry> auditEntries, DateRange range)
    {
        Snapshot = snapshot;
        Archive = archive;
        AuditEntries = auditEntries;
        Range = range;
        PiProvider = new DemoPiProvider(archive);
    }

    public const string SourceTitle = DemoNames.SourceTitle;
    public const string ResetTag = DemoPiArchive.ResetTag;
    public const string StaleTag = DemoPiArchive.StaleTag;

    /// <summary>Снимок данных: Origin=Demo, LoadedAt=конец смены, LoadedRange=Range.</summary>
    public DataSnapshot Snapshot { get; }
    public DemoPiArchive Archive { get; }
    public IReadOnlyList<AuditEntry> AuditEntries { get; }
    public DateRange Range { get; }

    public DateTime ShiftStart => Range.From;
    public DateTime ShiftEnd => Range.To;

    /// <summary>Время разбора для демо-набора = LoadedAt = конец смены (для открытой операции — её конец).</summary>
    public DateTime ProcessedAt => ShiftEnd;

    public IReadOnlyList<Operation> Operations => Snapshot.Operations;

    /// <summary>Момент сброса сумматора источника (17:00:01 для смены с 12:00:01).</summary>
    public DateTime ResetAt => Archive.ResetAt;

    /// <summary>Запрошенный момент устаревшего значения (начало операции 9).</summary>
    public DateTime StaleAt => Archive.StaleRequestedAt;

    /// <summary>Фактическое время архивной записи устаревшего значения (17:00:01).</summary>
    public DateTime StaleArchiveTime => Archive.StaleArchiveAt;

    /// <summary>Провайдер PI для демо-архива (всегда доступен, без сети).</summary>
    public DemoPiProvider PiProvider { get; }

    public DemoPiProvider CreatePiProvider() => new(Archive);

    /// <summary>
    /// Демо за предыдущие завершённые операционные сутки: предыдущая смена
    /// относительно текущей (<see cref="OperationalDay.Current"/>), т.е. 12:00–12:00.
    /// </summary>
    public static DemoDataset Create(DateTime now)
    {
        var current = OperationalDay.Current(now);
        var previous = OperationalDay.Shift(current, -1);
        return CreateAt(previous.From);
    }

    /// <summary>
    /// Детерминированный набор для смены, начинающейся в <paramref name="shiftStart"/>
    /// (для операционных суток — 12:00:01); конец смены = shiftStart + 24 часа.
    /// </summary>
    public static DemoDataset CreateAt(DateTime shiftStart)
    {
        var archive = new DemoPiArchive(shiftStart);
        var range = new DateRange(shiftStart, shiftStart.AddDays(1));
        var operations = BuildOperations(shiftStart);
        var snapshot = new DataSnapshot
        {
            Operations = operations,
            Origin = DataOrigin.Demo,
            SourceTitle = DemoNames.SourceTitle,
            SourcePath = null,
            LoadedRange = range,
            LoadedAt = range.To
        };
        var audit = DemoAudit.Build(operations);
        return new DemoDataset(snapshot, archive, audit, range);
    }

    /// <summary>Детерминированный UID операции демо-набора по номеру кейса 1..12.</summary>
    public static string UidFor(int rowNumber) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{{D3A00000-0000-4000-8000-{rowNumber:D12}}}");

    private static IReadOnlyList<Operation> BuildOperations(DateTime shiftStart)
    {
        DateTime T(int minutes) => shiftStart.AddMinutes(minutes);

        Operation Op(
            int row,
            string source,
            string receiver,
            string product,
            int startMinutes,
            int? endMinutes,
            double? sourceMeasured,
            double? receiverMeasured,
            double? manualSource,
            double? manualReceiver,
            string? sourceTag,
            string? receiverTag) => new()
        {
            RowNumber = row,
            Uid = UidFor(row),
            SourceName = source,
            ReceiverName = receiver,
            Start = T(startMinutes),
            End = endMinutes is { } end ? T(end) : null,
            SourceProduct = product,
            ReceiverProduct = product,
            SourceMeasuredMass = sourceMeasured,
            ReceiverMeasuredMass = receiverMeasured,
            ManualSourceMass = manualSource,
            ManualReceiverMass = manualReceiver,
            SourceTag = sourceTag,
            ReceiverTag = receiverTag,
            ShiftMasses = null
        };

        return new[]
        {
            // 1. Норма: резервуар → установка (запас источника уменьшается, сумматор приёмника растёт).
            Op(1, DemoNames.Tank1140, DemoNames.Unit1130, DemoNames.ProductBenzin,
                DemoTimeline.Op1Start, DemoTimeline.Op1End, 120, 120, null, null,
                DemoNames.TagTank1140, DemoNames.TagUnit1130In),

            // 2. Норма: установка → резервуар (сумматор источника растёт, запас приёмника растёт).
            Op(2, DemoNames.Unit1130, DemoNames.Tank1150, DemoNames.ProductBenzin,
                DemoTimeline.Op2Start, DemoTimeline.Op2End, 80, 80, null, null,
                DemoNames.TagUnit1130Out, DemoNames.TagTank1150),

            // 3. Нулевая масса приёмника при положительном источнике; сумматор приёмника не менялся.
            Op(3, DemoNames.Unit1120, DemoNames.Tank1160, DemoNames.ProductDiesel,
                DemoTimeline.Op3Start, DemoTimeline.Op3End, 45, 0, null, null,
                DemoNames.TagUnit1120Out, DemoNames.TagTank1160In),

            // 4. Обе массы нулевые; оба тега не менялись.
            Op(4, DemoNames.Tank1170, DemoNames.Unit1110, DemoNames.ProductHeavyBenzin,
                DemoTimeline.Op4Start, DemoTimeline.Op4End, 0, 0, null, null,
                DemoNames.TagTank1170, DemoNames.TagUnit1110In),

            // 5. Разбаланс 210 / 196 т (Δ 6,67%), подтверждён обоими тегами.
            Op(5, DemoNames.Unit1120, DemoNames.Tank1160, DemoNames.ProductDiesel,
                DemoTimeline.Op5Start, DemoTimeline.Op5End, 210, 196, null, null,
                DemoNames.TagUnit1120Out, DemoNames.TagTank1160In),

            // 6. Разбаланс 120 / 104 т; источник подтверждён (–120), приёмник — нет (+111,5 при массе 104).
            Op(6, DemoNames.Tank1180, DemoNames.Unit1130, DemoNames.ProductBenzin,
                DemoTimeline.Op6Start, DemoTimeline.Op6End, 120, 104, null, null,
                DemoNames.TagTank1180, DemoNames.TagUnit1130In),

            // 7. Ручной ввод: приборные 75 / 70, ручной ввод приёмника 75 → эффективные 75 / 75, теги +75.
            Op(7, DemoNames.Tank1170, DemoNames.Unit1110, DemoNames.ProductHeavyBenzin,
                DemoTimeline.Op7Start, DemoTimeline.Op7End, 75, 70, null, 75,
                DemoNames.TagTank1170, DemoNames.TagUnit1110In),

            // 8. Сброс сумматора источника: 350 (на 16:40) → 0 в 17:00:01 → 38,5 к концу; массы 38,5 / 38,5.
            Op(8, DemoNames.Unit1120, DemoNames.Tank1160, DemoNames.ProductDiesel,
                DemoTimeline.Op8Start, DemoTimeline.Op8End, 38.5, 38.5, null, null,
                DemoNames.TagUnit1120Out, DemoNames.TagTank1160),

            // 9. Устаревшее значение источника на начало (ArchiveTime 17:00:01 vs запрос 18:00:01), Δ = −58.
            Op(9, DemoNames.Tank1190, DemoNames.Unit1120, DemoNames.ProductDiesel,
                DemoTimeline.Op9Start, DemoTimeline.Op9End, 58, 58, null, null,
                DemoNames.TagTank1190, DemoNames.TagUnit1120Out),

            // 10. Виртуальная линия без тега приёмника; тот же объект — источник в операции 11 со своим тегом.
            Op(10, DemoNames.Unit1130, DemoNames.VirtualLine12, DemoNames.ProductBenzin,
                DemoTimeline.Op10Start, DemoTimeline.Op10End, 42, 42, null, null,
                DemoNames.TagUnit1130Out, null),

            // 11. Виртуальная линия → резервуар: сумматор линии +18, запас приёмника +18.
            Op(11, DemoNames.VirtualLine12, DemoNames.Tank1150, DemoNames.ProductBenzin,
                DemoTimeline.Op11Start, DemoTimeline.Op11End, 18, 18, null, null,
                DemoNames.TagVirtualLine12, DemoNames.TagTank1150),

            // 12. Открытая операция: End = null, старт за час до конца смены; массы 33 / 33, теги подтверждают.
            Op(12, DemoNames.Tank1180, DemoNames.Unit1130, DemoNames.ProductBenzin,
                DemoTimeline.OpenStart, null, 33, 33, null, null,
                DemoNames.TagTank1180, DemoNames.TagUnit1130In)
        };
    }

    /// <summary>
    /// Заполняет кэш PI значениями демо-архива на границах всех операций (начало и
    /// конец; для открытой — <paramref name="processedAt"/> или ProcessedAt). Удобно
    /// для тестов/самопроверки: дальше кэш передаётся в DiagnosisBuilder.BuildMany.
    /// </summary>
    public PiReadCache BuildBoundaryCache(DateTime? processedAt = null)
    {
        var at = processedAt ?? ProcessedAt;
        var cache = new PiReadCache();
        foreach (var op in Snapshot.Operations)
        {
            var end = op.End ?? at;
            if (!string.IsNullOrWhiteSpace(op.SourceTag))
            {
                cache.Put(Archive.ReadAt(op.SourceTag!, op.Start));
                cache.Put(Archive.ReadAt(op.SourceTag!, end));
            }
            if (!string.IsNullOrWhiteSpace(op.ReceiverTag))
            {
                cache.Put(Archive.ReadAt(op.ReceiverTag!, op.Start));
                cache.Put(Archive.ReadAt(op.ReceiverTag!, end));
            }
        }
        return cache;
    }
}
