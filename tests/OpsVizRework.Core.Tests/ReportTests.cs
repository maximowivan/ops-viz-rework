using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Tests;

public class ReportTests
{
    private const string SrcTag = "Q_SRC_SUM:T";
    private const string RcvTag = "Q_DST_SUM:T";
    private static readonly DateTime Start = new(2026, 12, 22, 9, 0, 0);
    private static readonly DateTime End = Start.AddHours(1);
    private static readonly DateTime Processed = Start.AddHours(9);
    private static readonly DateTime Generated = new(2026, 12, 22, 17, 30, 0);

    private static Operation Make(
        double? sourceMeasured = 100, double? receiverMeasured = 100,
        double? manualSource = null, double? manualReceiver = null,
        string? sourceTag = SrcTag, string? receiverTag = RcvTag,
        bool open = false, string? uid = "UID-REPORT", int row = 1) => new()
        {
            RowNumber = row,
            Uid = uid,
            SourceName = "Резервуар Р-5",
            ReceiverName = "Установка 5",
            SourceProduct = "Бензин",
            ReceiverProduct = "Бензин",
            Start = Start,
            End = open ? null : End,
            SourceMeasuredMass = sourceMeasured,
            ReceiverMeasuredMass = receiverMeasured,
            ManualSourceMass = manualSource,
            ManualReceiverMass = manualReceiver,
            SourceTag = sourceTag,
            ReceiverTag = receiverTag
        };

    private static PiReading R(string tag, DateTime requested, double? value, DateTime? archive = null, string? error = null) =>
        new()
        {
            Tag = tag,
            RequestedAt = requested,
            Value = value,
            ArchiveTime = archive ?? requested,
            Error = error
        };

    private static PiReadCache Cache(params PiReading[] readings)
    {
        var cache = new PiReadCache();
        cache.PutRange(readings);
        return cache;
    }

    private static OperationDiagnosis Diagnose(Operation op, PiReadCache? cache = null, TagContext? context = null) =>
        DiagnosisBuilder.Build(op, readings: cache, tagContext: context, processedAt: Processed);

    private static OperationDiagnosis MakeHealthy(int row = 1, string uid = "UID-HEALTHY")
    {
        var op = Make(100, 100, uid: uid, row: row);
        return Diagnose(op, Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 600),
            R(RcvTag, Start, 300), R(RcvTag, End, 400)));
    }

    private static OperationDiagnosis MakeZero(int row, string sourceName, string receiverName, string uid = "UID-ZERO")
    {
        var op = Make(210, 0, uid: uid, row: row) with { SourceName = sourceName, ReceiverName = receiverName };
        return Diagnose(op, Cache(
            R(SrcTag, Start, 1000), R(SrcTag, End, 1210),
            R(RcvTag, Start, 500), R(RcvTag, End, 500)));
    }

    private static OperationDiagnosis MakeImbalance(int row = 3, string uid = "UID-IMB")
    {
        var op = Make(210, 196, uid: uid, row: row);
        return Diagnose(op, Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 710),
            R(RcvTag, Start, 300), R(RcvTag, End, 496)));
    }

    private static OperationDiagnosis MakeManual(int row = 4, string uid = "UID-MAN")
    {
        var op = Make(sourceMeasured: 70, receiverMeasured: 75, manualSource: 75, uid: uid, row: row);
        return Diagnose(op, Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 575),
            R(RcvTag, Start, 300), R(RcvTag, End, 375)));
    }

    private static OperationDiagnosis MakeReset(int row = 5, string uid = "UID-RST")
    {
        var op = Make(196, 196, uid: uid, row: row);
        return Diagnose(op, Cache(
            R(SrcTag, Start, 350), R(SrcTag, End, 196),
            R(RcvTag, Start, 300), R(RcvTag, End, 496)));
    }

    private static OperationDiagnosis MakeNotRead(int row = 6, string uid = "UID-NR", string sourceTag = "Q_NR_SRC:T", string receiverTag = "Q_NR_DST:T")
    {
        var op = Make(100, 100, sourceTag: sourceTag, receiverTag: receiverTag, uid: uid, row: row);
        return Diagnose(op, cache: null);
    }

    [Fact]
    public void Healthy_report_has_sections_values_verdict_and_audit()
    {
        var op = Make(100, 100, uid: "UID-HEALTHY-1") with { SourceProduct = "Бензин", ReceiverProduct = "Бензин" };
        var diagnosis = Diagnose(op, Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 600),
            R(RcvTag, Start, 300), R(RcvTag, End, 400)));
        var audit = new[]
        {
            // Переданы в обратном порядке — отчёт сортирует по времени действия.
            new AuditEntry("UID-HEALTHY-1", new DateTime(2026, 12, 22, 9, 55, 0), "Update", "ivanov", "Transfer", "End=10:00; Recalc"),
            new AuditEntry("UID-HEALTHY-1", new DateTime(2026, 12, 22, 8, 59, 0), "Create", "petrov", "Transfer", "SourceMass=100; ReceiverMass=100")
        };

        var md = ReportBuilder.BuildMarkdown(diagnosis, "PI", audit, Generated);

        // Разделы и их порядок (шапка → Итог → Массы → Выводы → Теги и PI → Аудит → Что проверить).
        var headings = new[]
        {
            "# Разбор операции: Резервуар Р-5 → Установка 5",
            "## Итог",
            "## Массы",
            "## Выводы",
            "## Теги и PI",
            "## Аудит",
            "## Что проверить"
        };
        var lastIndex = -1;
        foreach (var heading in headings)
        {
            var index = md.IndexOf(heading, StringComparison.Ordinal);
            Assert.True(index > lastIndex, $"Ожидался раздел «{heading}» после позиции {lastIndex}, найден {index}.");
            lastIndex = index;
        }
        Assert.DoesNotContain("## Связанные теги", md);
        Assert.DoesNotContain("Демо-набор", md);

        // Шапка.
        Assert.Contains("- **Начало:** 22.12.2026 09:00:00", md);
        Assert.Contains("- **Конец:** 22.12.2026 10:00:00", md);
        Assert.Contains("- **Продукт:** Бензин", md);
        Assert.Contains("- **UID операции:** UID-HEALTHY-1", md);
        Assert.Contains("- **Сформировано:** 22.12.2026 17:30:00 · **Время разбора:** 22.12.2026 18:00:00 · **PI:** PI", md);

        // Итог.
        Assert.Contains("**Важность:** 🔵 Информация · **Требует внимания:** нет", md);
        Assert.Contains("**Вердикт:** Массы в допуске; обе стороны подтверждаются тегами.", md);
        Assert.Contains("**Следующий шаг:** Действий не требуется.", md);

        // Массы.
        Assert.Contains("| Источник | 100,000 | 100,000 | — |", md);
        Assert.Contains("| Приёмник | 100,000 | 100,000 | — |", md);
        Assert.Contains("**Δ (приёмник − источник):** 0 т · **Δ %:** 0% · **Допуск:** 5% — в пределах допуска.", md);
        Assert.Contains("**Признаки операции:** нет", md);
        Assert.DoesNotContain("Ручной ввод заменяет приборную массу", md);

        // Выводы: группа подтверждений с маркерами и деталями, без критичных/предупреждений.
        Assert.Contains("### ✅ Подтверждения", md);
        Assert.Contains("- ✅ **Масса источника подтверждается тегом** — Масса стороны 100 т ≈ Δ тега +100 т (прирост сумматора); разница 0 т (0%).", md);
        Assert.Contains("- ✅ **Масса приёмника подтверждается тегом** — Масса стороны 100 т ≈ Δ тега +100 т (прирост сумматора); разница 0 т (0%).", md);
        Assert.DoesNotContain("### 🔴 Критично", md);
        Assert.DoesNotContain("### 🟠 Предупреждения", md);
        Assert.DoesNotContain("### 🔵 Информация", md);
        Assert.DoesNotContain("_Значения PI на границах операции не читались", md);

        // Таблица тегов и PI: значения, Δ, ожидаемое Δ, масса − Δ, статус.
        Assert.Contains("| Источник | `Q_SRC_SUM:T` | суточный сумматор | 100,000 | 500,000 | 600,000 | +100,000 | 100,000 | 0 | подтверждается тегом |", md);
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 100,000 | 300,000 | 400,000 | +100,000 | 100,000 | 0 | подтверждается тегом |", md);

        // Аудит: записи по времени действия, с пользователем/действием/изменениями.
        var createIndex = md.IndexOf("**22.12.2026 08:59:00** · Create · пользователь: petrov · объект: Transfer", StringComparison.Ordinal);
        var updateIndex = md.IndexOf("**22.12.2026 09:55:00** · Update · пользователь: ivanov · объект: Transfer", StringComparison.Ordinal);
        Assert.True(createIndex > 0 && updateIndex > createIndex, "Записи аудита должны идти по возрастанию времени действия.");
        Assert.Contains("изменения: SourceMass=100; ReceiverMass=100", md);
        Assert.Contains("изменения: End=10:00; Recalc", md);

        // Что проверить: только следующий шаг (у подтверждений рекомендаций нет).
        var tail = md.Substring(md.IndexOf("## Что проверить", StringComparison.Ordinal)).TrimEnd();
        Assert.Equal("## Что проверить\n\n1. Действий не требуется.", tail);
    }

    [Fact]
    public void Audit_is_optional_and_empty_audit_is_reported_explicitly()
    {
        var diagnosis = MakeHealthy();

        var withoutAudit = ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated);
        Assert.DoesNotContain("## Аудит", withoutAudit);
        Assert.Contains("## Что проверить", withoutAudit);

        var withEmptyAudit = ReportBuilder.BuildMarkdown(diagnosis, "PI", Array.Empty<AuditEntry>(), Generated);
        Assert.Contains("## Аудит\n\n_Записей аудита по операции не найдено._", withEmptyAudit);
        Assert.True(withEmptyAudit.IndexOf("## Аудит", StringComparison.Ordinal) < withEmptyAudit.IndexOf("## Что проверить", StringComparison.Ordinal));
    }

    [Fact]
    public void Zero_receiver_report_shows_critical_zero_and_unchanged_receiver_tag()
    {
        var op = Make(210, 0) with { SourceName = "Резервуар Р-5", ReceiverName = "Установка 5" };
        var diagnosis = Diagnose(op, Cache(
            R(SrcTag, Start, 1000), R(SrcTag, End, 1210),
            R(RcvTag, Start, 500), R(RcvTag, End, 500)));

        var md = ReportBuilder.BuildMarkdown(diagnosis, providerName: null, audit: null, generatedAt: Generated);

        Assert.Contains("**PI:** не указан", md);
        Assert.Contains("**Важность:** 🔴 Критично · **Требует внимания:** да", md);
        Assert.Contains("**Вердикт:** Нулевая масса приёмника: тег не менялся — прибор не зафиксировал изменение; источник подтверждается тегом.", md);
        Assert.Contains("**Следующий шаг:** Проверить, была ли фактическая перекачка", md);

        Assert.Contains("| Источник | 210,000 | 210,000 | — |", md);
        Assert.Contains("| Приёмник | 0,000 | 0,000 | — |", md);
        Assert.Contains("**Δ (приёмник − источник):** -210 т · **Δ %:** 100% · **Допуск:** 5% — разбаланс не оценивается (нулевая масса).", md);
        Assert.Contains("**Признаки операции:** приёмник 0 т", md);
        Assert.DoesNotContain("Ручной ввод заменяет приборную массу", md);

        // Выводы: критичный факт, предупреждение о неизменном теге, подтверждение стороны-источника.
        Assert.Contains("### 🔴 Критично", md);
        Assert.Contains("- 🔴 **Нулевая масса приёмника** — Масса приёмника = 0 т; масса источника — 210 т.", md);
        Assert.Contains("- _Рекомендация:_ Проверить тег приёмника: менялся ли он за операцию; проверить ручной ввод, закрытие операции и аудит.", md);
        Assert.Contains("### 🟠 Предупреждения", md);
        Assert.Contains("- 🟠 **Тег приёмника не менялся за операцию** — Начало 500 т (22.12 09:00:00), конец 500 т (22.12 10:00:00), Δ = 0. Масса стороны = 0 т. Прибор не зафиксировал изменения.", md);
        // Для нулевой массы рекомендация — проверить фактическую перекачку/обновление тега/закрытие операции.
        Assert.Contains("- _Рекомендация:_ Проверить, была ли фактическая перекачка; обновляется ли тег/архив; корректно ли закрыта операция. Если расход был — искать причину в приборе/сборе данных.", md);
        Assert.Contains("### ✅ Подтверждения", md);
        Assert.Contains("- ✅ **Масса источника подтверждается тегом**", md);

        // Таблица тегов: неизменный тег приёмника — Δ 0, ожидаемое Δ 0, масса − Δ 0.
        Assert.Contains("| Источник | `Q_SRC_SUM:T` | суточный сумматор | 210,000 |", md);
        Assert.Contains("| +210,000 | 210,000 | 0 | подтверждается тегом |", md);
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 0,000 | 500,000 | 500,000 | 0 | 0,000 | 0 | тег не менялся |", md);

        // Чек-лист: следующий шаг, затем рекомендации критичных и предупреждающих выводов
        // (рекомендация об изменении тега отличается от следующего шага «... и сверить аудит» и не дедуплицируется).
        Assert.Contains("1. Проверить, была ли фактическая перекачка", md);
        Assert.Contains("2. Проверить тег приёмника: менялся ли он за операцию; проверить ручной ввод, закрытие операции и аудит.", md);
        Assert.Contains("3. Проверить, была ли фактическая перекачка; обновляется ли тег/архив; корректно ли закрыта операция. Если расход был — искать причину в приборе/сборе данных.", md);
        Assert.DoesNotContain("4. ", md);
    }

    [Fact]
    public void Imbalance_report_shows_both_tags_confirmed_and_measurement_verdict()
    {
        var diagnosis = MakeImbalance();

        var md = ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated);

        Assert.Contains("**Важность:** 🟠 Предупреждение · **Требует внимания:** да", md);
        Assert.Contains("**Вердикт:** Расхождение 14 т (6,7%): приёмник меньше источника. Обе массы подтверждаются тегами — это расхождение измерений или фактические потери, а не ошибка ввода масс.", md);
        Assert.Contains("**Следующий шаг:** Проверить погрешность приборов и фактические потери; данные I-OMS по обеим сторонам согласуются с тегами. Искать ошибку в массе операции не нужно.", md);

        Assert.Contains("| Источник | 210,000 | 210,000 | — |", md);
        Assert.Contains("| Приёмник | 196,000 | 196,000 | — |", md);
        Assert.Contains("**Δ (приёмник − источник):** -14 т · **Δ %:** 6,67% · **Допуск:** 5% — **превышает допуск**.", md);
        Assert.Contains("**Признаки операции:** Δ 6,7%", md);

        Assert.Contains("### 🟠 Предупреждения", md);
        Assert.Contains("- 🟠 **Расхождение масс 6,7%** — Источник 210 т, приёмник 196 т: приёмник меньше источника на 14 т (Δ -14 т). Допуск 5%.", md);
        Assert.Contains("- 🟠 **Расхождение подтверждается приборами с обеих сторон** — Источник: масса 210 т ≈ Δ тега +210 т; приёмник: масса 196 т ≈ Δ тега +196 т. Расхождение 14 т (6,7%) — это расхождение измерений или фактические потери.", md);
        Assert.Contains("### ✅ Подтверждения", md);

        Assert.Contains("| Источник | `Q_SRC_SUM:T` | суточный сумматор | 210,000 | 500,000 | 710,000 | +210,000 | 210,000 | 0 | подтверждается тегом |", md);
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 196,000 | 300,000 | 496,000 | +196,000 | 196,000 | 0 | подтверждается тегом |", md);

        Assert.Contains("1. Проверить погрешность приборов и фактические потери;", md);
        Assert.Contains("2. Сверить обе массы с изменением их тегов, проверить ручной ввод и аудит.", md);
        Assert.Contains("3. Проверить погрешность приборов и фактические потери. Массы в I-OMS согласуются со своими тегами; искать ошибку ввода масс не нужно.", md);
    }

    [Fact]
    public void Imbalance_with_unconfirmed_receiver_report_names_the_receiver_side()
    {
        var op = Make(120, 104);
        var diagnosis = Diagnose(op, Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 620),
            R(RcvTag, Start, 200), R(RcvTag, End, 311.5)));

        var md = ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated);

        Assert.Contains("**Вердикт:** Расхождение 16 т (13,3%): приёмник меньше источника. Сторона приёмника не подтверждается тегом:", md);
        Assert.Contains("Сторона приёмника не подтверждается тегом", md);
        Assert.Contains("Источник тегом подтверждается.", md);
        Assert.DoesNotContain("Обе массы подтверждаются тегами", md);
        Assert.DoesNotContain("Расхождение подтверждается приборами с обеих сторон", md);
        Assert.Contains("- 🟠 **Масса приёмника не подтверждается тегом** —", md);
        Assert.Contains("### ✅ Подтверждения", md);
        // Приёмник: Δ тега +111,500, ожидаемое +111,500, масса − Δ = -7,500; статус — не подтверждается.
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 104,000 | 200,000 | 311,500 | +111,500 | 111,500 | -7,500 | масса не подтверждается тегом |", md);
        Assert.Contains("1. Сверить массу неподтверждённой стороны с Δ её тега;", md);
    }

    [Fact]
    public void Reset_report_shows_reset_warning_raw_delta_and_does_not_use_it_as_expected()
    {
        var diagnosis = MakeReset();

        var md = ReportBuilder.BuildMarkdown(diagnosis, null, null, Generated);

        Assert.Contains("**Важность:** 🟠 Предупреждение · **Требует внимания:** нет", md);
        Assert.Contains("**Вердикт:** Массы в допуске, но есть замечания по тегам: источник: на теге возможен сброс/обнуление сумматора — Δ недостоверна.", md);
        Assert.Contains("**Следующий шаг:** Проверить сброс/обнуление сумматора в тренде; арифметическую Δ тега использовать нельзя — оценить расход по участкам до/после сброса.", md);

        Assert.Contains("- 🟠 **Подозрение на сброс/обнуление сумматора** — Тег источника «Q_SRC_SUM:T»: начало 350 т (22.12 09:00:00), конец 196 т (22.12 10:00:00), Δ -154 т. Показания сумматора снизились — вероятен сброс или обнуление; вычитать «конец − начало» для массы нельзя.", md);
        Assert.Contains("### ✅ Подтверждения", md);
        Assert.Contains("- ✅ **Масса приёмника подтверждается тегом**", md);

        // У источника: фактическая Δ -154,000 показана, но ожидаемая Δ и «масса − Δ» не рассчитываются (—).
        Assert.Contains("| Источник | `Q_SRC_SUM:T` | суточный сумматор | 196,000 | 350,000 | 196,000 | -154,000 | — | — | сброс сумматора |", md);
        // У приёмника обычное подтверждение +196 т.
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 196,000 | 300,000 | 496,000 | +196,000 | 196,000 | 0 | подтверждается тегом |", md);

        Assert.Contains("_Тип тега определён по имени (эвристика):", md);
        Assert.DoesNotContain("старше 15 мин до запрошенного момента", md);
        Assert.Contains("1. Проверить сброс/обнуление сумматора в тренде;", md);
        Assert.Contains("2. Проверить в тренде момент сброса/обнуления и оценить расход по участкам до/после сброса; арифметическую Δ не использовать как подтверждение массы.", md);
    }

    [Fact]
    public void Stale_report_shows_actual_archive_time_age_and_warning()
    {
        var op = Make(200, 200);
        var diagnosis = Diagnose(op, Cache(
            R(SrcTag, Start, 500),
            R(SrcTag, End, 700, archive: End.AddMinutes(-40)),   // архив 09:20 при запросе на 10:00
            R(RcvTag, Start, 300), R(RcvTag, End, 500)));

        var md = ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated);

        Assert.Contains("**Важность:** 🟠 Предупреждение · **Требует внимания:** нет", md);
        Assert.Contains("**Вердикт:** Массы в допуске, но есть замечания по тегам: источник: значение PI устарело.", md);
        Assert.Contains("**Следующий шаг:** Проверить, обновляется ли тег и не оборвался ли сбор; сравнить с трендом около границы операции.", md);

        Assert.Contains("- 🟠 **Устаревшее значение PI по тегу источника** — на конец запрошено 22.12 10:00:00, последняя архивная запись — 22.12 09:20:00 (на 40 мин раньше). Последнее архивное значение могло не обновиться к границе операции.", md);
        Assert.Contains("_Устаревшим считается значение, последняя архивная запись которого старше 15 мин до запрошенного момента; фактическое время архивной записи показано в скобках, если отличается от запрошенного._", md);

        // У источника на конце: значение 700,000 + фактическое время архива + признак устаревания; на начале — без пометок.
        Assert.Contains("| Источник | `Q_SRC_SUM:T` | суточный сумматор | 200,000 | 500,000 | 700,000 (архив 09:20:00, устарело) | +200,000 | 200,000 | 0 | подтверждается тегом · значение устарело |", md);
        // У приёмника архив совпадает с запрошенным временем — без пометок и без «устарело».
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 200,000 | 300,000 | 500,000 | +200,000 | 200,000 | 0 | подтверждается тегом |", md);
    }

    [Fact]
    public void Not_read_report_is_graceful_and_demo_data_is_marked()
    {
        var diagnosis = MakeNotRead();
        var md = ReportBuilder.BuildMarkdown(diagnosis, "Демо-PI", null, Generated);

        Assert.Contains("**PI:** Демо-PI", md);
        Assert.Contains("> **Демо-набор (синтетические данные).** Операция и показания PI относятся к встроенному демо-набору; отчёт не предназначен для реальной заявки.", md);
        Assert.Contains("**Вердикт:** Массы в допуске; теги PI не проверялись.", md);
        Assert.Contains("**Следующий шаг:** При необходимости прочитать PI на границы операции или открыть тренд; явных проблем с массами нет.", md);
        Assert.Contains("_Замечаний и подтверждений по операции нет._", md);
        Assert.Contains("_Значения PI на границах операции не читались — подтверждение масс тегами не проверено._", md);
        Assert.Contains("_Значения PI на границах операции не читались: в таблице только теги и статусы; подтверждение масс тегами не проверено._", md);
        Assert.Contains("| Источник | `Q_NR_SRC:T` | суточный сумматор | 100,000 | — | — | — | — | — | PI не прочитан |", md);
        Assert.Contains("| Приёмник | `Q_NR_DST:T` | суточный сумматор | 100,000 | — | — | — | — | — | PI не прочитан |", md);
        Assert.DoesNotContain("(архив", md);

        // Демо-маркер срабатывает и по данным операции, даже если имя провайдера PI не «демо».
        var demoOp = Make(100, 100, sourceTag: "DEMO:1140:M_R5:L", receiverTag: "DEMO:1130:Q_BENZIN_OUT_SUM:T") with
        {
            SourceName = "ДЕМО:Резервуар Р-5",
            ReceiverName = "ДЕМО:Установка 5"
        };
        var demoMd = ReportBuilder.BuildMarkdown(Diagnose(demoOp, cache: null), "PI", null, Generated);
        Assert.Contains("> **Демо-набор (синтетические данные).**", demoMd);
        // Провайдер — обычный «PI», но данные операции помечены как демо: шапка остаётся согласованной,
        // а демо-предупреждение выводится отдельной строкой.
        Assert.Contains("**PI:** PI", demoMd);
        Assert.DoesNotContain("**PI:** Демо", demoMd);
        Assert.DoesNotContain("> **Демо-набор", ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated));
    }

    [Fact]
    public void Related_tags_suggestions_and_operations_are_rendered()
    {
        var target = Make(100, 100, uid: "UID-REL", row: 10) with
        {
            SourceName = "Установка 5",
            ReceiverName = "Виртуальная линия 12",
            SourceTag = "T_SRC",
            ReceiverTag = null
        };
        var other1 = Make(100, 100, sourceTag: "VL12_TAG", receiverTag: "T_TANK", uid: "UID-O1", row: 11) with
        {
            SourceName = "Виртуальная линия 12",
            ReceiverName = "Резервуар 9",
            Start = Start.AddHours(2),
            End = Start.AddHours(3)
        };
        var other2 = Make(100, 100, sourceTag: "T_SRC", receiverTag: "T_REL", uid: "UID-O2", row: 12) with
        {
            SourceName = "Резервуар 1",
            ReceiverName = "Установка 2",
            Start = Start.AddHours(4),
            End = Start.AddHours(5)
        };

        var context = TagGraph.BuildContext(target, new[] { target, other1, other2 });
        Assert.NotEmpty(context.Suggestions);
        Assert.NotEmpty(context.RelatedTags);
        Assert.NotEmpty(context.RelatedOperations);

        var cache = Cache(R("T_SRC", Start, 500), R("T_SRC", End, 600));
        var diagnosis = DiagnosisBuilder.Build(target, readings: cache, tagContext: context, processedAt: Processed);
        var md = ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated);

        Assert.Contains("## Связанные теги", md);
        Assert.True(md.IndexOf("## Теги и PI", StringComparison.Ordinal) < md.IndexOf("## Связанные теги", StringComparison.Ordinal));
        Assert.True(md.IndexOf("## Связанные теги", StringComparison.Ordinal) < md.IndexOf("## Что проверить", StringComparison.Ordinal));
        Assert.DoesNotContain("## Аудит", md);

        Assert.Contains("**Подсказки для сторон без тега** — по другим операциям того же объекта (это не подтверждение массы):", md);
        Assert.Contains("- приёмник: `VL12_TAG` — в других операциях объекта «Виртуальная линия 12» (1 вхождение)", md);
        Assert.DoesNotContain("T_TANK", md);

        Assert.Contains("**Связанные теги** — достижимы через другие операции; не являются прямыми тегами операции и не подтверждают массу, использовать для тренда и проверки:", md);
        Assert.Contains("- `T_REL` — глубина 1, через операцию «Резервуар 1 → Установка 2»", md);

        Assert.Contains("**Связанные операции:**", md);
        Assert.Contains("- 22.12.2026 13:00:00–14:00:00 · «Резервуар 1 → Установка 2» · глубина 1 · общие теги: `T_SRC`, `T_REL`", md);

        // Сторона без тега: прочерки в значениях и статус «тег не указан»; отсутствие тега и подсказка — Info-выводы.
        Assert.Contains("| Приёмник | — | — | 100,000 | — | — | — | — | — | тег не указан |", md);
        Assert.Contains("### 🔵 Информация", md);
        Assert.Contains("- 🔵 **Тег приёмника не указан** — В операции отсутствует тег стороны «приёмник»; подтвердить массу по прибору нельзя.", md);
        Assert.Contains("  - _Рекомендация:_ Проверить привязку тега к объекту/операции. Если тег не хранится в операции (например, виртуальная линия), искать его в других операциях объекта и в связанных тегах.", md);
        Assert.Contains("- 🔵 **Тег стороны не указан — есть возможные теги** — У объекта этой стороны в других операциях встречаются теги: «VL12_TAG» (в других операциях объекта «Виртуальная линия 12»).", md);
        Assert.Contains("  - _Рекомендация:_ Проверить эти теги в тренде и привязку тега к объекту/операции. Это подсказка по другим операциям, а не подтверждение массы.", md);
        // Отсутствие тега отражается в итоге как замечание по тегам (важность остаётся Info), следующий шаг — привязка/подсказки.
        Assert.Contains("**Важность:** 🔵 Информация · **Требует внимания:** нет", md);
        Assert.Contains("**Вердикт:** Массы в допуске, но есть замечания по тегам: приёмник: тег не указан.", md);
        Assert.Contains("**Следующий шаг:** Проверить привязку тега стороны к объекту/операции; возможные теги из других операций того же объекта — в подсказках и тренде. Если тег есть, но не попадает в операцию — проверить выгрузку/закрытие.", md);
        // PI читался (источник), поэтому общей пометки «PI не читался» нет.
        Assert.DoesNotContain("_Значения PI на границах операции не читались", md);
        Assert.DoesNotContain("### 🔴 Критично", md);
        Assert.DoesNotContain("### 🟠 Предупреждения", md);
    }

    [Fact]
    public void Missing_mass_report_handles_absent_values_without_optional_sections()
    {
        var op = new Operation
        {
            RowNumber = 99,
            Uid = null,
            SourceName = "Резервуар 1",
            ReceiverName = "Установка 2",
            SourceProduct = null,
            ReceiverProduct = "Дизель",
            Start = Start,
            End = End,
            SourceMeasuredMass = null,
            ReceiverMeasuredMass = 100,
            SourceTag = null,
            ReceiverTag = null
        };
        var diagnosis = Diagnose(op, cache: null);

        var md = ReportBuilder.BuildMarkdown(diagnosis, null, null, Generated);

        Assert.Contains("- **Начало:** 22.12.2026 09:00:00", md);
        Assert.Contains("- **Конец:** 22.12.2026 10:00:00", md);
        Assert.Contains("- **Продукт:** Дизель", md);
        Assert.Contains("- **UID операции:** —", md);
        Assert.Contains("**Важность:** 🔴 Критично · **Требует внимания:** да", md);
        Assert.Contains("**Вердикт:** Нет массы: источник: тег не указан.", md);
        Assert.Contains("**Следующий шаг:** Проверить привязку тега стороны к объекту/операции и возможные теги из других операций;", md);

        Assert.Contains("| Источник | — | — | — | — | — | — | — | — | тег не указан |", md);
        Assert.Contains("| Приёмник | — | — | 100,000 | — | — | — | — | — | тег не указан |", md);
        Assert.Contains("**Δ (приёмник − источник):** не рассчитана · **Допуск:** 5% — расхождение не оценивается: нет массы одной из сторон.", md);
        Assert.Contains("**Признаки операции:** нет массы: источник", md);

        Assert.Contains("### 🔴 Критично", md);
        Assert.Contains("- 🔴 **Нет массы: источник** — Масса стороны «источник» отсутствует; масса другой стороны — 100 т.", md);
        Assert.DoesNotContain("### ✅ Подтверждения", md);
        Assert.DoesNotContain("## Связанные теги", md);
        Assert.DoesNotContain("## Аудит", md);

        Assert.Contains("1. Проверить привязку тега стороны к объекту/операции", md);
        Assert.Contains("2. Проверить приборный тег стороны, закрытие операции и запись массы в I-OMS; сверить с PI и аудитом.", md);
    }

    [Fact]
    public void Open_operation_report_uses_processed_time_as_end_and_marks_open()
    {
        var op = Make(50, 50, open: true);
        var diagnosis = Diagnose(op, Cache(
            R(SrcTag, Start, 100), R(SrcTag, Processed, 150),
            R(RcvTag, Start, 200), R(RcvTag, Processed, 250)));

        var md = ReportBuilder.BuildMarkdown(diagnosis, "PI", null, Generated);

        Assert.Contains("- **Конец:** операция не закрыта — принято время разбора 22.12.2026 18:00:00", md);
        Assert.Contains("**Важность:** 🔵 Информация · **Требует внимания:** нет", md);
        Assert.Contains("**Вердикт:** Массы в допуске; операция не закрыта. Обе массы подтверждаются тегами.", md);
        Assert.Contains("**Следующий шаг:** Проверить, должна ли операция быть закрыта; для незакрытой операции конец периода — время разбора.", md);
        Assert.Contains("**Признаки операции:** не закрыта", md);
        Assert.Contains("- 🔵 **Операция не закрыта** — Время начала — 22.12.2026 09:00, время окончания отсутствует.", md);
        // Значения на конец прочитаны на время разбора (18:00), а не на пустой End.
        Assert.Contains("| Источник | `Q_SRC_SUM:T` | суточный сумматор | 50,000 | 100,000 | 150,000 | +50,000 | 50,000 | 0 | подтверждается тегом |", md);
        Assert.Contains("| Приёмник | `Q_DST_SUM:T` | суточный сумматор | 50,000 | 200,000 | 250,000 | +50,000 | 50,000 | 0 | подтверждается тегом |", md);
        Assert.Contains("### ✅ Подтверждения", md);
        Assert.Contains("1. Проверить, должна ли операция быть закрыта; для незакрытой операции конец периода — время разбора.", md);
        // Вторая рекомендация — из info-вывода operation.open (формулировка отличается от следующего шага).
        Assert.Contains("2. Проверить, должна ли операция быть закрыта; для чтения PI на конец используется время разбора.", md);
        Assert.DoesNotContain("3. ", md);
    }

    [Fact]
    public void Summary_has_counts_problem_table_and_escaped_cells()
    {
        var healthy = MakeHealthy(row: 1);
        var zero = MakeZero(row: 2, sourceName: "Источник | А", receiverName: "Приёмник\nB");
        var imbalance = MakeImbalance(row: 3);
        var manual = MakeManual(row: 4);
        var reset = MakeReset(row: 5);
        var notRead = MakeNotRead(row: 6);
        var list = new[] { healthy, zero, imbalance, manual, reset, notRead };

        var md = ReportBuilder.BuildSummaryMarkdown(list, "Смена 22.12.2026 (тест)", Generated, 5.0, "PI");

        Assert.StartsWith("# Сводка по смене\n", md);
        Assert.Contains("- **Источник:** Смена 22.12.2026 (тест)", md);
        Assert.Contains("- **Сформировано:** 22.12.2026 17:30:00 · **PI:** PI · **Допуск:** 5%", md);
        Assert.DoesNotContain("Демо-набор", md);

        // Счётчики: 6 операций; внимания требуют zero и imbalance; критична zero; предупреждения — imbalance и reset;
        // без критичных/предупреждающих выводов — healthy, manual, notRead; ручной ввод — manual; незакрытых нет.
        Assert.Contains("| Всего операций | 6 |", md);
        Assert.Contains("| Требуют внимания (массы: нет / нуль / разбаланс) | 2 |", md);
        Assert.Contains("| 🔴 Критичных | 1 |", md);
        Assert.Contains("| 🟠 С предупреждениями | 2 |", md);
        Assert.Contains("| 🔵 Без критичных и предупреждающих выводов | 3 |", md);
        Assert.Contains("| С ручным вводом масс | 1 |", md);
        Assert.Contains("| Не закрыты | 0 |", md);

        Assert.Contains("## Проблемные операции", md);
        Assert.Contains("| Строка | Операция | Массы (ист → приём), т | Δ % | Важность | Вердикт |", md);

        // В таблицу попадают только проблемные операции: zero (2), imbalance (3), reset (5).
        var section = md.Substring(md.IndexOf("## Проблемные операции", StringComparison.Ordinal));
        var dataRows = section.Split('\n')
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal) && !line.Contains("Строка", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(3, dataRows.Count);
        Assert.DoesNotContain("| 1 |", section);
        Assert.DoesNotContain("| 4 |", section);
        Assert.DoesNotContain("| 6 |", section);

        // Строка zero: «|» в имени источника экранирован, перевод строки в имени приёмника заменён пробелом.
        Assert.Contains("| 2 | Источник \\| А → Приёмник B | 210,000 → 0,000 | 100% | 🔴 Критично | Нулевая масса приёмника:", md);
        Assert.DoesNotContain("Приёмник\nB", md);

        Assert.Contains("| 3 | Резервуар Р-5 → Установка 5 | 210,000 → 196,000 | 6,67% | 🟠 Предупреждение | Расхождение 14 т (6,7%): приёмник меньше источника.", md);
        Assert.Contains("| 5 | Резервуар Р-5 → Установка 5 | 196,000 → 196,000 | 0% | 🟠 Предупреждение | Массы в допуске, но есть замечания по тегам: источник: на теге возможен сброс/обнуление сумматора — Δ недостоверна.", md);

        // Каждая строка таблицы имеет ровно 6 ячеек (экранированный «\|» не считается разделителем).
        foreach (var row in dataRows)
        {
            var cells = row.Trim().Trim('|').Split(" | ");
            Assert.Equal(6, cells.Length);
        }
    }

    [Fact]
    public void Summary_marks_demo_and_handles_empty_or_healthy_only_lists()
    {
        var demo = ReportBuilder.BuildSummaryMarkdown(new[] { MakeHealthy() }, "Демо-набор (синтетические данные)", Generated, 5.0, "Демо-PI");
        Assert.Contains("- **Источник:** Демо-набор (синтетические данные)", demo);
        Assert.Contains("**PI:** Демо-PI", demo);
        Assert.Contains("> **Демо-набор (синтетические данные).** Данные и показания PI относятся к встроенному демо-набору; отчёт не предназначен для реальной заявки.", demo);
        Assert.Contains("_Операций, требующих внимания, нет: критичных и предупреждающих выводов не найдено._", demo);
        Assert.DoesNotContain("| Строка |", demo);

        // Демо-маркер по данным операции, даже если источник/провайдер не помечены.
        var demoOp = Make(100, 100, uid: "UID-DEMO") with { SourceTag = "DEMO:1140:M_R5:L", ReceiverTag = "DEMO:1130:Q_BENZIN_OUT_SUM:T" };
        var demoByData = ReportBuilder.BuildSummaryMarkdown(
            new[] { Diagnose(demoOp, cache: null) }, "Рабочая смена", Generated, 5.0, "PI");
        Assert.Contains("> **Демо-набор (синтетические данные).**", demoByData);

        var empty = ReportBuilder.BuildSummaryMarkdown(Array.Empty<OperationDiagnosis>(), "Пустая смена", Generated, 7.5, null);
        Assert.Contains("- **Источник:** Пустая смена", empty);
        Assert.Contains("- **Сформировано:** 22.12.2026 17:30:00 · **PI:** не указан · **Допуск:** 7,5%", empty);
        Assert.Contains("| Всего операций | 0 |", empty);
        Assert.Contains("| 🔴 Критичных | 0 |", empty);
        Assert.Contains("_Операций нет._", empty);
        Assert.DoesNotContain("| Строка |", empty);
        Assert.DoesNotContain("Демо-набор", empty);
    }
}
