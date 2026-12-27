using System.Globalization;
using System.Text;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Analysis;

/// <summary>
/// Генерация текстовых отчётов для заявки: разбор одной операции и сводка по смене.
/// Отчёты — обычный Markdown, который читается при вставке в заявку/тикет и не
/// зависит от UI. Данные берутся только из готового <see cref="OperationDiagnosis"/>
/// (сетевых вызовов нет); аудит и имя провайдера PI передаются вызывающим кодом.
/// </summary>
public static class ReportBuilder
{
    private const string DemoCallout =
        "> **Демо-набор (синтетические данные).** Операция и показания PI относятся к встроенному демо-набору; отчёт не предназначен для реальной заявки.";

    private const string DemoSummaryCallout =
        "> **Демо-набор (синтетические данные).** Данные и показания PI относятся к встроенному демо-набору; отчёт не предназначен для реальной заявки.";

    private static readonly (FindingSeverity Severity, string Heading)[] FindingGroups =
    {
        (FindingSeverity.Critical, "🔴 Критично"),
        (FindingSeverity.Warning, "🟠 Предупреждения"),
        (FindingSeverity.Info, "🔵 Информация"),
        (FindingSeverity.Success, "✅ Подтверждения")
    };

    /// <summary>
    /// Подробный Markdown-разбор операции для заявки: шапка с реквизитами, итог и
    /// следующий шаг, массы, выводы с рекомендациями, таблица тегов и значений PI,
    /// связанные теги/операции, аудит (если передан) и чек-лист «Что проверить».
    /// </summary>
    /// <param name="diagnosis">Готовый разбор операции (см. <see cref="DiagnosisBuilder"/>).</param>
    /// <param name="providerName">Имя провайдера PI для отметки в шапке; «Демо…» помечает отчёт как демо.</param>
    /// <param name="audit">Записи аудита по операции; null — раздел «Аудит» не выводится.</param>
    /// <param name="generatedAt">Момент формирования отчёта; по умолчанию — текущее время.</param>
    public static string BuildMarkdown(
        OperationDiagnosis diagnosis,
        string? providerName = null,
        IReadOnlyList<AuditEntry>? audit = null,
        DateTime? generatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(diagnosis);
        var op = diagnosis.Operation ?? throw new ArgumentException("В разборе отсутствует операция.", nameof(diagnosis));
        var generated = generatedAt ?? DateTime.Now;
        var processedAt = diagnosis.ProcessedAt == default ? generated : diagnosis.ProcessedAt;
        var options = diagnosis.Options ?? DiagnosisOptions.Default;
        var context = diagnosis.TagContext ?? TagContext.Empty;
        var findings = diagnosis.Findings ?? Array.Empty<Finding>();
        var auditEntries = audit?.Where(e => e is not null).ToList();
        var demo = IsDemoContext(providerName, null, new[] { op });

        var sb = new StringBuilder();
        var label = OperationLabel(op);
        var threshold = diagnosis.Assessment.ThresholdPct;

        // ---------- Шапка ----------
        sb.AppendLine($"# Разбор операции: {label}");
        sb.AppendLine();
        sb.AppendLine($"- **Начало:** {(op.Start > DateTime.MinValue ? FormatDateTime(op.Start) : "не указано")}");
        if (op.End.HasValue)
            sb.AppendLine($"- **Конец:** {FormatDateTime(op.End.Value)}");
        else
            sb.AppendLine($"- **Конец:** операция не закрыта — принято время разбора {FormatDateTime(processedAt)}");
        sb.AppendLine($"- **Продукт:** {ProductText(op)}");
        var uid = OneLine(op.Uid);
        sb.AppendLine($"- **UID операции:** {(uid.Length > 0 ? uid : "—")}");
        sb.AppendLine($"- **Сформировано:** {FormatDateTime(generated)} · **Время разбора:** {FormatDateTime(processedAt)} · **PI:** {ProviderText(providerName)}");
        sb.AppendLine();
        if (demo)
        {
            sb.AppendLine(DemoCallout);
            sb.AppendLine();
        }

        // ---------- Итог ----------
        sb.AppendLine("## Итог");
        sb.AppendLine();
        sb.AppendLine($"**Важность:** {SeverityBadge(diagnosis.Severity)} · **Требует внимания:** {(diagnosis.RequiresAttention ? "да" : "нет")}");
        sb.AppendLine();
        var verdict = OneLine(diagnosis.Verdict);
        var nextStep = OneLine(diagnosis.NextStep);
        sb.AppendLine($"**Вердикт:** {(verdict.Length > 0 ? verdict : "—")}");
        sb.AppendLine();
        sb.AppendLine($"**Следующий шаг:** {(nextStep.Length > 0 ? nextStep : "—")}");
        sb.AppendLine();

        // ---------- Массы ----------
        sb.AppendLine("## Массы");
        sb.AppendLine();
        sb.AppendLine("| Сторона | Масса (эфф.), т | Приборная масса, т | Ручной ввод, т |");
        sb.AppendLine("|---|---:|---:|---:|");
        foreach (var side in new[] { diagnosis.Source, diagnosis.Receiver })
        {
            var sideName = side.Side == Side.Source ? "Источник" : "Приёмник";
            var manual = side.HasManual ? MassCell(side.ManualMass) : "—";
            sb.AppendLine($"| {sideName} | {MassCell(side.Mass)} | {MassCell(side.MeasuredMass)} | {manual} |");
        }
        sb.AppendLine();
        sb.AppendLine(BuildDeltaLine(op, diagnosis.HasImbalance, threshold));
        sb.AppendLine();
        var issueLabel = OneLine(diagnosis.Assessment.IssueLabel);
        sb.AppendLine($"**Признаки операции:** {(issueLabel.Length > 0 ? issueLabel : "нет")}");
        sb.AppendLine();
        if (op.HasManualInput)
        {
            var parts = new List<string>();
            if (op.HasManualSource)
            {
                parts.Add($"источник — вручную {Num.Tons(op.AppliedManualSourceMass)}" +
                          (op.SourceMeasuredMass.HasValue ? $" при приборной {Num.Tons(op.SourceMeasuredMass)}" : " (приборная отсутствует)"));
            }
            if (op.HasManualReceiver)
            {
                parts.Add($"приёмник — вручную {Num.Tons(op.AppliedManualReceiverMass)}" +
                          (op.ReceiverMeasuredMass.HasValue ? $" при приборной {Num.Tons(op.ReceiverMeasuredMass)}" : " (приборная отсутствует)"));
            }
            sb.AppendLine("_Ручной ввод заменяет приборную массу в расчёте: " + string.Join("; ", parts) + "._");
            sb.AppendLine();
        }

        // ---------- Выводы ----------
        sb.AppendLine("## Выводы");
        sb.AppendLine();
        var anyFinding = false;
        foreach (var group in FindingGroups)
        {
            var items = findings.Where(f => f.Severity == group.Severity).ToList();
            if (items.Count == 0) continue;
            anyFinding = true;
            sb.AppendLine($"### {group.Heading}");
            sb.AppendLine();
            foreach (var finding in items)
            {
                var title = OneLine(finding.Title);
                var detail = OneLine(finding.Detail);
                var line = $"- {Marker(finding.Severity)} **{(title.Length > 0 ? title : "Вывод")}**";
                if (detail.Length > 0) line += $" — {detail}";
                sb.AppendLine(line);
                var recommendation = OneLine(finding.Recommendation);
                if (recommendation.Length > 0)
                    sb.AppendLine($"  - _Рекомендация:_ {recommendation}");
            }
            sb.AppendLine();
        }
        if (!anyFinding)
        {
            sb.AppendLine("_Замечаний и подтверждений по операции нет._");
            sb.AppendLine();
        }
        if (!diagnosis.HasPiReadings && (diagnosis.Source.HasTag || diagnosis.Receiver.HasTag))
        {
            sb.AppendLine("_Значения PI на границах операции не читались — подтверждение масс тегами не проверено._");
            sb.AppendLine();
        }

        // ---------- Теги и PI ----------
        sb.AppendLine("## Теги и PI");
        sb.AppendLine();
        sb.AppendLine("| Сторона | Тег | Тип тега | Масса, т | На начало | На конец | Δ тега, т | Ожид. Δ, т | Масса − ожид. Δ, т | Статус |");
        sb.AppendLine("|---|---|---|---:|---|---|---:|---:|---:|---|");
        foreach (var side in new[] { diagnosis.Source, diagnosis.Receiver })
        {
            var cells = new[]
            {
                side.Side == Side.Source ? "Источник" : "Приёмник",
                TagCode(side.Tag),
                side.Tag is null ? "—" : OneLine(side.TagKindLabel),
                MassCell(side.Mass),
                ReadingCell(side.StartReading, side.StartMoment, options),
                ReadingCell(side.EndReading, side.EndMoment, options),
                SignedCell(side.SignedTagDelta),
                side.ExpectedTagDelta.HasValue ? Num.Mass(side.ExpectedTagDelta) : "—",
                SignedCell(side.MassMinusExpected),
                StatusText(side)
            };
            sb.AppendLine("| " + string.Join(" | ", cells.Select(Cell)) + " |");
        }
        sb.AppendLine();

        if (!diagnosis.HasPiReadings)
        {
            sb.AppendLine("_Значения PI на границах операции не читались: в таблице только теги и статусы; подтверждение масс тегами не проверено._");
            sb.AppendLine();
        }
        var anyTag = diagnosis.Source.Tag is not null || diagnosis.Receiver.Tag is not null;
        if (anyTag)
        {
            sb.AppendLine("_Тип тега определён по имени (эвристика): «суточный сумматор» (Q_…SUM…, Q_…DAY…) ожидается растущим; «масса резервуара» (M_R…, M_E…, M_LINEREZ…, MASS…) и «уровень резервуара» у источника убывают, у приёмника растут; для «другого тега» (давление, температура, мгновенный расход и т.п.) сравнивается модуль изменения. Сброс/обнуление ищется только у суточного сумматора._");
            sb.AppendLine();
        }
        if (diagnosis.Source.IsStale || diagnosis.Receiver.IsStale)
        {
            sb.AppendLine($"_Устаревшим считается значение, последняя архивная запись которого старше {FormatAge(options.StaleAfter)} до запрошенного момента; фактическое время архивной записи показано в скобках, если отличается от запрошенного._");
            sb.AppendLine();
        }

        // ---------- Связанные теги ----------
        AppendRelated(sb, context, processedAt);

        // ---------- Аудит ----------
        if (auditEntries is not null) AppendAudit(sb, auditEntries);

        // ---------- Что проверить ----------
        sb.AppendLine("## Что проверить");
        sb.AppendLine();
        var steps = new List<string>();
        void AddStep(string? text)
        {
            var t = OneLine(text);
            if (t.Length > 0 && !steps.Contains(t, StringComparer.OrdinalIgnoreCase)) steps.Add(t);
        }
        AddStep(diagnosis.NextStep);
        foreach (var finding in findings.OrderByDescending(f => (int)f.Severity)) AddStep(finding.Recommendation);
        if (steps.Count == 0)
        {
            sb.AppendLine("_Действий не требуется._");
        }
        else
        {
            for (var i = 0; i < steps.Count; i++) sb.AppendLine($"{i + 1}. {steps[i]}");
        }

        return ToLf(sb);
    }

    /// <summary>
    /// Компактная Markdown-сводка по смене: счётчики, таблица проблемных операций
    /// с вердиктами. Операции без критичных/предупреждающих выводов в таблицу не
    /// попадают (учтены в счётчиках). Ячейки таблицы экранируются от «|» и переводов строк.
    /// </summary>
    public static string BuildSummaryMarkdown(
        IReadOnlyList<OperationDiagnosis> diagnoses,
        string sourceTitle,
        DateTime generatedAt,
        double thresholdPct,
        string? providerName = null)
    {
        ArgumentNullException.ThrowIfNull(diagnoses);
        var list = diagnoses.Where(d => d is not null).ToList();
        var title = OneLine(sourceTitle);
        var demo = IsDemoContext(providerName, title, list.Select(d => d.Operation));
        var sb = new StringBuilder();

        sb.AppendLine("# Сводка за выбранный период");
        sb.AppendLine();
        sb.AppendLine($"- **Источник:** {(title.Length > 0 ? title : "не указан")}");
        sb.AppendLine($"- **Сформировано:** {FormatDateTime(generatedAt)} · **PI:** {ProviderText(providerName)} · **Допуск:** {Num.Short(thresholdPct, "0.##")}%");
        sb.AppendLine();
        if (demo)
        {
            sb.AppendLine(DemoSummaryCallout);
            sb.AppendLine();
        }

        var total = list.Count;
        var attention = list.Count(d => d.RequiresAttention);
        var critical = list.Count(d => d.Severity == FindingSeverity.Critical);
        var warning = list.Count(d => d.Severity == FindingSeverity.Warning);
        var info = list.Count(d => d.Severity == FindingSeverity.Info);
        var manual = list.Count(d => d.Assessment.HasManualInput);
        var open = list.Count(d => d.Assessment.IsOpen);

        sb.AppendLine("## Сводка");
        sb.AppendLine();
        sb.AppendLine("| Показатель | Значение |");
        sb.AppendLine("|---|---:|");
        sb.AppendLine($"| Всего операций | {total} |");
        sb.AppendLine($"| Требуют внимания (массы: нет / нуль / разбаланс) | {attention} |");
        sb.AppendLine($"| 🔴 Критичных | {critical} |");
        sb.AppendLine($"| 🟠 С предупреждениями | {warning} |");
        sb.AppendLine($"| 🔵 Без критичных и предупреждающих выводов | {info} |");
        sb.AppendLine($"| С ручным вводом масс | {manual} |");
        sb.AppendLine($"| Не закрыты | {open} |");
        sb.AppendLine();

        sb.AppendLine("## Проблемные операции");
        sb.AppendLine();
        var problematic = list
            .Where(d => d.RequiresAttention || d.HasAlarm || d.Severity >= FindingSeverity.Warning)
            .ToList();
        if (total == 0)
        {
            sb.AppendLine("_Операций нет._");
        }
        else if (problematic.Count == 0)
        {
            sb.AppendLine("_Операций, требующих внимания, нет: критичных и предупреждающих выводов не найдено._");
        }
        else
        {
            sb.AppendLine("| Строка | Операция | Массы (ист → приём), т | Δ % | Важность | Вердикт |");
            sb.AppendLine("|---:|---|---|---:|---|---|");
            foreach (var diagnosis in problematic)
            {
                var op = diagnosis.Operation;
                var rowNumber = op.RowNumber > 0
                    ? op.RowNumber.ToString(CultureInfo.InvariantCulture)
                    : (list.IndexOf(diagnosis) + 1).ToString(CultureInfo.InvariantCulture);
                var deltaPct = op.DeltaPct.HasValue ? Num.Pct(op.DeltaPct, "0.##") + "%" : "—";
                var verdictText = OneLine(diagnosis.Verdict);
                var cells = new[]
                {
                    rowNumber,
                    OperationLabel(op),
                    MassPair(op),
                    deltaPct,
                    SeverityBadge(diagnosis.Severity),
                    verdictText.Length > 0 ? verdictText : "—"
                };
                sb.AppendLine("| " + string.Join(" | ", cells.Select(Cell)) + " |");
            }
        }

        return ToLf(sb);
    }

    /// <summary>
    /// Фактический отчёт по операции для заявки: только реквизиты, массы, теги/PI,
    /// связанные теги и операции, аудит. Без вердиктов, выводов, рекомендаций и
    /// чек-листа «что проверить».
    /// </summary>
    public static string BuildFactMarkdown(
        OperationDiagnosis diagnosis,
        string? providerName = null,
        IReadOnlyList<AuditEntry>? audit = null,
        DateTime? generatedAt = null)
    {
        var md = BuildMarkdown(diagnosis, providerName, audit, generatedAt);
        md = md.Replace("# Разбор операции:", "# Операция:", StringComparison.Ordinal);
        md = RemoveSection(md, "## Итог", "## Массы");
        md = RemoveSection(md, "## Выводы", "## Теги и PI");
        var check = md.IndexOf("\n## Что проверить", StringComparison.Ordinal);
        if (check >= 0) md = md[..check];
        return md.TrimEnd() + "\n";
    }

    /// <summary>
    /// Фактическая сводка за период: счётчики и таблица операций с массами, Δ и
    /// фактическими признаками. Без вердиктов и оценок важности.
    /// </summary>
    public static string BuildFactSummaryMarkdown(
        IReadOnlyList<OperationDiagnosis> diagnoses,
        string sourceTitle,
        DateTime generatedAt,
        double thresholdPct,
        string? providerName = null)
    {
        ArgumentNullException.ThrowIfNull(diagnoses);
        var list = diagnoses.Where(d => d is not null).ToList();
        var title = OneLine(sourceTitle);
        var demo = IsDemoContext(providerName, title, list.Select(d => d.Operation));
        var sb = new StringBuilder();
        sb.AppendLine("# Сводка за выбранный период");
        sb.AppendLine();
        sb.AppendLine($"- **Источник:** {(title.Length > 0 ? title : "не указан")}");
        sb.AppendLine($"- **Сформировано:** {FormatDateTime(generatedAt)} · **PI:** {ProviderText(providerName)} · **Допуск:** {Num.Short(thresholdPct, "0.##")}%");
        sb.AppendLine();
        if (demo)
        {
            sb.AppendLine(DemoSummaryCallout);
            sb.AppendLine();
        }
        var open = list.Count(d => d.Assessment.IsOpen);
        var manual = list.Count(d => d.Assessment.HasManualInput);
        var zeroMissing = list.Count(d => d.Assessment.HasZeroMass || d.Assessment.HasMissingMass);
        var imbalance = list.Count(d => d.Assessment.HasImbalance);
        sb.AppendLine("## Сводка");
        sb.AppendLine();
        sb.AppendLine("| Показатель | Значение |");
        sb.AppendLine("|---|---:|");
        sb.AppendLine($"| Всего операций | {list.Count} |");
        sb.AppendLine($"| С нулевой или отсутствующей массой | {zeroMissing} |");
        sb.AppendLine($"| С расхождением масс выше допуска | {imbalance} |");
        sb.AppendLine($"| С ручным вводом масс | {manual} |");
        sb.AppendLine($"| Не закрыты | {open} |");
        sb.AppendLine();
        sb.AppendLine("## Операции");
        sb.AppendLine();
        if (list.Count == 0)
        {
            sb.AppendLine("_Операций нет._");
            return ToLf(sb);
        }
        sb.AppendLine("| Строка | Начало | Операция | Массы (ист → приём), т | Δ, т | Δ % | Признаки |");
        sb.AppendLine("|---:|---|---|---|---:|---:|---|");
        foreach (var d in list)
        {
            var op = d.Operation;
            var rowNumber = op.RowNumber > 0 ? op.RowNumber.ToString(CultureInfo.InvariantCulture) : (list.IndexOf(d) + 1).ToString(CultureInfo.InvariantCulture);
            var delta = op.Delta.HasValue ? Num.Signed(op.Delta.Value) : "—";
            var deltaPct = op.DeltaPct.HasValue ? Num.Pct(op.DeltaPct, "0.##") + "%" : "—";
            var flags = OneLine(d.Assessment.IssueLabel);
            var cells = new[] { rowNumber, op.Start > DateTime.MinValue ? FormatDateTime(op.Start) : "—", OperationLabel(op), MassPair(op), delta, deltaPct, flags.Length > 0 ? flags : "—" };
            sb.AppendLine("| " + string.Join(" | ", cells.Select(Cell)) + " |");
        }
        return ToLf(sb);
    }

    private static string RemoveSection(string markdown, string startHeading, string nextHeading)
    {
        var start = markdown.IndexOf("\n" + startHeading, StringComparison.Ordinal);
        if (start < 0 && markdown.StartsWith(startHeading, StringComparison.Ordinal)) start = 0;
        else if (start >= 0) start++;
        if (start < 0) return markdown;
        var end = markdown.IndexOf("\n" + nextHeading, start + startHeading.Length, StringComparison.Ordinal);
        if (end < 0) return markdown;
        return markdown[..start] + markdown[(end + 1)..];
    }

    /// <summary>
    /// Markdown отдаётся с переводами строк LF на любой платформе: так отчёт
    /// одинаково выглядит в тикете, файле и тестах (StringBuilder.AppendLine на
    /// Windows даёт CRLF).
    /// </summary>
    private static string ToLf(StringBuilder sb) => sb.ToString().Replace("\r\n", "\n");

    // ------------------------------------------------------------------ секции

    private static string BuildDeltaLine(Operation op, bool hasImbalance, double thresholdPct)
    {
        var sb = new StringBuilder("**Δ (приёмник − источник):** ");
        if (op.Delta.HasValue)
            sb.Append(Num.Signed(op.Delta.Value)).Append(" т");
        else
            sb.Append("не рассчитана");
        if (op.DeltaPct.HasValue)
            sb.Append($" · **Δ %:** {Num.Pct(op.DeltaPct, "0.##")}%");
        sb.Append($" · **Допуск:** {Num.Short(thresholdPct, "0.##")}%");
        if (op.SourceMass.HasValue && op.ReceiverMass.HasValue)
        {
            if (hasImbalance)
                sb.Append(" — **превышает допуск**.");
            else if (op.SourceMass.Value > 0 && op.ReceiverMass.Value > 0)
                sb.Append(" — в пределах допуска.");
            else
                sb.Append(" — разбаланс не оценивается (нулевая масса).");
        }
        else
        {
            sb.Append(" — расхождение не оценивается: нет массы одной из сторон.");
        }
        return sb.ToString();
    }

    private static void AppendRelated(StringBuilder sb, TagContext context, DateTime processedAt)
    {
        var suggestions = context.Suggestions ?? Array.Empty<TagSuggestion>();
        var relatedTags = context.RelatedTags ?? Array.Empty<RelatedTag>();
        var relatedOps = context.RelatedOperations ?? Array.Empty<RelatedOperation>();
        if (suggestions.Count == 0 && relatedTags.Count == 0 && relatedOps.Count == 0) return;

        sb.AppendLine("## Связанные теги");
        sb.AppendLine();

        if (suggestions.Count > 0)
        {
            sb.AppendLine("**Подсказки для сторон без тега** — по другим операциям того же объекта (это не подтверждение массы):");
            sb.AppendLine();
            foreach (var suggestion in suggestions)
            {
                var sideName = suggestion.Side == Side.Source ? "источник" : "приёмник";
                var reason = OneLine(suggestion.Reason);
                var occurrences = OccurrencesText(suggestion.Occurrences);
                sb.AppendLine($"- {sideName}: {TagCode(suggestion.Tag)} — {(reason.Length > 0 ? reason : "другая операция того же объекта")} ({occurrences})");
            }
            sb.AppendLine();
        }

        if (relatedTags.Count > 0)
        {
            sb.AppendLine("**Связанные теги** — достижимы через другие операции; не являются прямыми тегами операции и не подтверждают массу, использовать для тренда и проверки:");
            sb.AppendLine();
            foreach (var tag in relatedTags)
            {
                var reason = OneLine(tag.Reason);
                sb.AppendLine($"- {TagCode(tag.Tag)} — глубина {tag.Depth}{(reason.Length > 0 ? ", " + reason : "")}");
            }
            sb.AppendLine();
        }

        if (relatedOps.Count > 0)
        {
            sb.AppendLine("**Связанные операции:**");
            sb.AppendLine();
            foreach (var related in relatedOps)
            {
                var shared = related.SharedTags ?? Array.Empty<string>();
                var sharedText = shared.Count > 0
                    ? string.Join(", ", shared.Select(tag => TagCode(tag)))
                    : "—";
                sb.AppendLine($"- {PeriodText(related.Operation, processedAt)} · «{OperationLabel(related.Operation)}» · глубина {related.Depth} · общие теги: {sharedText}");
            }
            sb.AppendLine();
        }
    }

    private static void AppendAudit(StringBuilder sb, IReadOnlyList<AuditEntry> audit)
    {
        sb.AppendLine("## Аудит");
        sb.AppendLine();
        if (audit.Count == 0)
        {
            sb.AppendLine("_Записей аудита по операции не найдено._");
            sb.AppendLine();
            return;
        }

        foreach (var entry in audit.OrderBy(e => e.ActionTime ?? DateTime.MaxValue))
        {
            var time = entry.ActionTime.HasValue ? FormatDateTime(entry.ActionTime.Value) : "время не указано";
            var action = NonEmpty(entry.ActionType, "действие не указано");
            var user = NonEmpty(entry.UserName, "пользователь не указан");
            var obj = NonEmpty(entry.ObjectId, "объект не указан");
            sb.AppendLine($"- **{time}** · {action} · пользователь: {user} · объект: {obj}");

            var details = new List<string>();
            var transfer = OneLine(entry.TransferId);
            if (transfer.Length > 0) details.Add($"операция {transfer}");
            var changes = OneLine(entry.Changeset);
            if (changes.Length > 0) details.Add($"изменения: {changes}");
            if (details.Count > 0) sb.AppendLine("  - " + string.Join(" · ", details));
        }
        sb.AppendLine();
    }

    // ------------------------------------------------------------------ форматирование

    private static string FormatDateTime(DateTime value) =>
        value.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    private static string ProviderText(string? providerName) =>
        string.IsNullOrWhiteSpace(providerName) ? "не указан" : OneLine(providerName);

    private static string OperationLabel(Operation op)
    {
        var source = OneLine(op.SourceName);
        var receiver = OneLine(op.ReceiverName);
        return $"{(source.Length > 0 ? source : "источник")} → {(receiver.Length > 0 ? receiver : "приёмник")}";
    }

    private static string ProductText(Operation op)
    {
        var source = OneLine(op.SourceProduct);
        var receiver = OneLine(op.ReceiverProduct);
        if (source.Length == 0 && receiver.Length == 0) return "—";
        if (source.Length == 0) return receiver;
        if (receiver.Length == 0) return source;
        if (string.Equals(source, receiver, StringComparison.OrdinalIgnoreCase)) return source;
        return $"{source} (источник) / {receiver} (приёмник)";
    }

    private static string MassCell(double? value) => value.HasValue ? Num.Mass(value) : "—";

    private static string SignedCell(double? value) => value.HasValue ? Num.Signed(value, "+0.000;-0.000;0") : "—";

    private static string MassPair(Operation op)
    {
        var source = op.SourceMass.HasValue ? Num.Mass(op.SourceMass) : "—";
        var receiver = op.ReceiverMass.HasValue ? Num.Mass(op.ReceiverMass) : "—";
        return $"{source} → {receiver}";
    }

    private static string TagCode(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "—";
        var clean = OneLine(tag).Replace("`", "'");
        return clean.Length > 0 ? "`" + clean + "`" : "—";
    }

    /// <summary>Значение PI на границе: значение + фактическое время архива (если отличается) + признак устаревания.</summary>
    private static string ReadingCell(PiReading? reading, DateTime requested, DiagnosisOptions options)
    {
        if (reading is null) return "—";
        if (!string.IsNullOrEmpty(reading.Error)) return "ошибка PI";
        if (!reading.Value.HasValue) return "нет значения";

        var sb = new StringBuilder(Num.Mass(reading.Value));
        var notes = new List<string>();
        if (reading.ArchiveTime.HasValue && reading.ArchiveTime.Value != requested)
        {
            var archive = reading.ArchiveTime.Value;
            var text = archive.Date == requested.Date
                ? archive.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : FormatDateTime(archive);
            notes.Add($"архив {text}");
        }
        if (reading.IsStale(options.StaleAfter)) notes.Add("устарело");
        if (notes.Count > 0) sb.Append(" (").Append(string.Join(", ", notes)).Append(')');
        return sb.ToString();
    }

    private static string StatusText(SideDiagnosis side)
    {
        var label = OneLine(side.StatusLabel);
        if (label.Length == 0) label = "—";
        if (side.IsStale && !label.Contains("устар", StringComparison.OrdinalIgnoreCase))
            label += " · значение устарело";
        return label;
    }

    private static string PeriodText(Operation op, DateTime processedAt)
    {
        var end = op.End ?? processedAt;
        var openNote = op.IsOpen ? " (не закрыта; конец — время разбора)" : "";
        if (op.Start <= DateTime.MinValue)
            return $"начало не указано – {FormatDateTime(end)}{openNote}";
        if (op.Start.Date == end.Date)
            return $"{FormatDateTime(op.Start)}–{end.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}{openNote}";
        return $"{FormatDateTime(op.Start)} – {FormatDateTime(end)}{openNote}";
    }

    private static string OccurrencesText(int count)
    {
        var mod100 = count % 100;
        if (mod100 is >= 11 and <= 14) return $"{count} вхождений";
        return (count % 10) switch
        {
            1 => $"{count} вхождение",
            2 or 3 or 4 => $"{count} вхождения",
            _ => $"{count} вхождений"
        };
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalDays >= 1) return $"{Num.Short(age.TotalDays, "0.#")} сут";
        if (age.TotalHours >= 1) return $"{Num.Short(age.TotalHours, "0.#")} ч";
        return $"{Math.Max(1, (int)Math.Round(age.TotalMinutes))} мин";
    }

    private static string SeverityBadge(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => "🔴 Критично",
        FindingSeverity.Warning => "🟠 Предупреждение",
        FindingSeverity.Info => "🔵 Информация",
        _ => "✅ Подтверждено"
    };

    private static string Marker(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => "🔴",
        FindingSeverity.Warning => "🟠",
        FindingSeverity.Info => "🔵",
        _ => "✅"
    };

    private static string NonEmpty(string? value, string fallback)
    {
        var text = OneLine(value);
        return text.Length > 0 ? text : fallback;
    }

    /// <summary>Однострочный текст: переводы строк заменяются пробелами (для списков и шапки).</summary>
    private static string OneLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    /// <summary>Ячейка Markdown-таблицы: переводы строк — пробелы, «|» экранируется.</summary>
    private static string Cell(string? value)
    {
        var text = OneLine(value);
        return text.Replace("|", "\\|");
    }

    // ------------------------------------------------------------------ демо-маркер

    private static bool IsDemoContext(string? providerName, string? sourceTitle, IEnumerable<Operation>? operations)
    {
        if (HasDemoWord(providerName) || HasDemoWord(sourceTitle)) return true;
        if (operations is null) return false;
        foreach (var op in operations)
        {
            if (op is null) continue;
            if (HasDemoWord(op.SourceName) || HasDemoWord(op.ReceiverName) || HasDemoWord(op.Uid) ||
                HasDemoWord(op.SourceProduct) || HasDemoWord(op.ReceiverProduct) ||
                HasDemoWord(op.SourceTag) || HasDemoWord(op.ReceiverTag))
                return true;
        }
        return false;
    }

    /// <summary>Признак демо-данных: «демо», «demo» или «синтетическ» в тексте (без учёта регистра).</summary>
    private static bool HasDemoWord(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.Contains("демо", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("demo", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("синтетическ", StringComparison.OrdinalIgnoreCase);
    }
}
