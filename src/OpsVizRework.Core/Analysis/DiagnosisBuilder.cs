using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Analysis;

/// <summary>
/// Строит разбор операции: добавляет к классификации анализ тегов и PI, объясняет
/// расхождение и даёт рекомендацию. Не делает сетевых вызовов: значения берутся
/// из <see cref="PiReadCache"/>, которую заполняет UI после чтения PI.
/// </summary>
public static class DiagnosisBuilder
{
    public static OperationDiagnosis Build(
        Operation operation,
        OperationAssessment? assessment = null,
        PiReadCache? readings = null,
        TagContext? tagContext = null,
        DateTime? processedAt = null,
        DiagnosisOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        options ??= DiagnosisOptions.Default;
        tagContext ??= TagContext.Empty;
        var threshold = options.ThresholdPct;
        assessment ??= IssueAnalyzer.Analyze(operation, threshold);
        var at = processedAt ?? DateTime.Now;
        var start = operation.Start > DateTime.MinValue ? operation.Start : at;
        var end = operation.End ?? at;
        if (end < start) end = start;

        var source = BuildSide(Side.Source, operation, assessment, readings, tagContext, start, end, options);
        var receiver = BuildSide(Side.Receiver, operation, assessment, readings, tagContext, start, end, options);

        var findings = new List<Finding>();
        findings.AddRange(assessment.Findings);
        findings.AddRange(source.Findings);
        findings.AddRange(receiver.Findings);

        // Сводный вывод по расхождению: если обе стороны подтверждены тегами,
        // это уже не ошибка ввода масс, а расхождение измерений/потери.
        if (assessment.HasImbalance && source.ConfirmedByTag == true && receiver.ConfirmedByTag == true)
        {
            var srcMass = source.Mass ?? 0;
            var dstMass = receiver.Mass ?? 0;
            var srcTag = source.ExpectedTagDelta ?? 0;
            var dstTag = receiver.ExpectedTagDelta ?? 0;
            findings.Add(new Finding(
                "imbalance.confirmed",
                FindingSeverity.Warning,
                "Расхождение подтверждается приборами с обеих сторон",
                $"Источник: масса {Num.Tons(srcMass)} ≈ Δ тега {Num.Signed(srcTag)} т; " +
                $"приёмник: масса {Num.Tons(dstMass)} ≈ Δ тега {Num.Signed(dstTag)} т. " +
                $"Расхождение {Num.Tons(Math.Abs(operation.Delta ?? 0))} ({Num.Pct(operation.DeltaPct)}%) — это расхождение измерений или фактические потери.",
                "Проверить погрешность приборов и фактические потери. Массы в I-OMS согласуются со своими тегами; искать ошибку ввода масс не нужно."));
        }

        var (verdict, nextStep) = BuildVerdict(operation, assessment, source, receiver, options, tagContext);
        var severity = MaxSeverity(assessment.Severity, findings);

        return new OperationDiagnosis
        {
            Operation = operation,
            Assessment = assessment,
            Source = source,
            Receiver = receiver,
            Findings = findings,
            Verdict = verdict,
            NextStep = nextStep,
            Severity = severity,
            TagContext = tagContext,
            ProcessedAt = at,
            Options = options
        };
    }

    public static IReadOnlyList<OperationDiagnosis> BuildMany(
        IEnumerable<Operation> operations,
        IReadOnlyDictionary<Operation, OperationAssessment>? assessments = null,
        PiReadCache? readings = null,
        Func<Operation, TagContext>? contextFactory = null,
        DateTime? processedAt = null,
        DiagnosisOptions? options = null)
    {
        var list = new List<OperationDiagnosis>();
        foreach (var op in operations)
        {
            OperationAssessment? assessment = null;
            assessments?.TryGetValue(op, out assessment);
            list.Add(Build(op, assessment, readings, contextFactory?.Invoke(op), processedAt, options));
        }
        return list;
    }

    private static FindingSeverity MaxSeverity(FindingSeverity baseSeverity, IReadOnlyList<Finding> findings)
    {
        // Severity — это важность проблемы, а не «успешность» проверки:
        // Success-находки (подтверждение тегом) не повышают её. Иначе у здоровой
        // операции Severity становился Success, и UI/отчёт путали его с проблемой.
        var max = baseSeverity;
        foreach (var finding in findings)
            if (finding.Severity >= FindingSeverity.Warning && finding.Severity > max) max = finding.Severity;
        return max;
    }

    private static SideDiagnosis BuildSide(
        Side side,
        Operation op,
        OperationAssessment assessment,
        PiReadCache? cache,
        TagContext tagContext,
        DateTime start,
        DateTime end,
        DiagnosisOptions options)
    {
        var mass = side == Side.Source ? op.SourceMass : op.ReceiverMass;
        var measured = side == Side.Source ? op.SourceMeasuredMass : op.ReceiverMeasuredMass;
        var manual = side == Side.Source ? op.AppliedManualSourceMass : op.AppliedManualReceiverMass;
        var tag = (side == Side.Source ? op.SourceTag : op.ReceiverTag)?.Trim();
        if (string.IsNullOrEmpty(tag)) tag = null;
        var kind = TagSemantics.Infer(tag);
        var findings = new List<Finding>();

        var startReading = tag is null ? null : cache?.Get(tag, start);
        var endReading = tag is null ? null : cache?.Get(tag, end);

        string? statusLabel;
        string statusDetail;
        SideTagState state;
        double? signedDelta = null;
        double? expectedDelta = null;
        double? massMinusExpected = null;
        double? diffPct = null;
        bool? confirmed = null;
        var isStale = false;

        if (tag is null)
        {
            state = SideTagState.NoTag;
            statusLabel = "тег не указан";
            statusDetail = "В операции не указан тег этой стороны.";
            findings.Add(new Finding(
                $"tag.notag.{side.ToString().ToLowerInvariant()}",
                FindingSeverity.Info,
                $"Тег {side.RuGenitive()} не указан",
                $"В операции отсутствует тег стороны «{side.Ru()}»; подтвердить массу по прибору нельзя.",
                "Проверить привязку тега к объекту/операции. Если тег не хранится в операции (например, виртуальная линия), искать его в других операциях объекта и в связанных тегах.",
                side));
            var suggestions = tagContext.Suggestions.Where(s => s.Side == side).Take(3).ToList();
            if (suggestions.Count > 0)
            {
                var suggText = string.Join(", ", suggestions.Select(s => $"«{s.Tag}» ({s.Reason})"));
                findings.Add(new Finding(
                    $"tag.suggestion.{side.ToString().ToLowerInvariant()}",
                    FindingSeverity.Info,
                    "Тег стороны не указан — есть возможные теги",
                    $"У объекта этой стороны в других операциях встречаются теги: {suggText}.",
                    "Проверить эти теги в тренде и привязку тега к объекту/операции. Это подсказка по другим операциям, а не подтверждение массы.",
                    side));
            }
            return Result();
        }

        // Читаем значения, если они есть в кэше.
        if (startReading is null && endReading is null)
        {
            state = SideTagState.NotRead;
            statusLabel = "PI не прочитан";
            statusDetail = "Значения PI на начало и конец операции ещё не прочитаны.";
            return Result();
        }

        if (!string.IsNullOrEmpty(startReading?.Error) || !string.IsNullOrEmpty(endReading?.Error))
        {
            state = SideTagState.ReadError;
            statusLabel = "ошибка чтения PI";
            var errors = new[] { startReading?.Error, endReading?.Error }
                .Where(e => !string.IsNullOrWhiteSpace(e)).Distinct().ToList();
            statusDetail = "Ошибка чтения PI: " + string.Join("; ", errors);
            findings.Add(new Finding(
                $"tag.readerror.{side.ToString().ToLowerInvariant()}",
                FindingSeverity.Warning,
                $"Не удалось прочитать тег {side.RuGenitive()}",
                statusDetail + ".",
                "Проверить доступность PI, имя тега и сервер; повторить чтение.",
                side));
            return Result();
        }

        // Одна граница не читалась вовсе (в кэше только одна запись): это не «в PI нет
        // значения», а «PI прочитан не полностью». Не выдаём преждевременный NoData.
        if (startReading is null || endReading is null)
        {
            state = SideTagState.NotRead;
            statusLabel = "PI прочитан не полностью";
            var missingBounds = new List<string>();
            if (startReading is null) missingBounds.Add("начало");
            if (endReading is null) missingBounds.Add("конец");
            statusDetail = $"Не читались значения PI на {(string.Join(" и ", missingBounds))} операции.";
            return Result();
        }

        var startValue = startReading?.Value;
        var endValue = endReading?.Value;
        if (startValue is null || endValue is null)
        {
            state = SideTagState.NoData;
            statusLabel = "нет данных PI";
            var missing = new List<string>();
            if (startValue is null) missing.Add($"на начало ({start:dd.MM HH:mm:ss})");
            if (endValue is null) missing.Add($"на конец ({end:dd.MM HH:mm:ss})");
            statusDetail = "В PI нет значения " + string.Join(" и ", missing) + ".";
            findings.Add(new Finding(
                $"tag.nodata.{side.ToString().ToLowerInvariant()}",
                FindingSeverity.Warning,
                $"Нет значений PI по тегу {side.RuGenitive()}",
                statusDetail,
                "Проверить наличие архива по тегу, правильность имени и моменты времени; возможно, тег не архивируется или ещё не записан.",
                side));
            return Result();
        }

        isStale = (startReading?.IsStale(options.StaleAfter) ?? false) || (endReading?.IsStale(options.StaleAfter) ?? false);
        var evaluation = TagSemantics.Evaluate(startValue.Value, endValue.Value, kind, side);
        signedDelta = evaluation.SignedDelta;
        // При аномалии направления ожидаемое изменение не определено (как и при сбросе):
        // сравнивать массу с нулём и показывать «масса − Δ» было бы бессмысленно.
        expectedDelta = evaluation.DirectionAnomaly ? null : evaluation.ExpectedPositiveDelta;

        if (!mass.HasValue)
        {
            state = SideTagState.MassMissing;
            statusLabel = "масса не заполнена";
            statusDetail = $"Δ тега {(signedDelta >= 0 ? "+" : "")}{Num.Signed(signedDelta)} т; масса стороны в операции не заполнена.";
            return Result();
        }

        var tolAbs = options.MatchAbsToleranceTons;
        var matchTol = Math.Max(tolAbs, Math.Max(Math.Abs(mass.Value), Math.Abs(expectedDelta ?? 0)) * options.ThresholdPct / 100.0);

        if (evaluation.ResetSuspected)
        {
            state = SideTagState.ResetSuspected;
            statusLabel = isStale ? "сброс сумматора · значение устарело" : "сброс сумматора";
            statusDetail = $"Показания снизились: {Num.Short(startValue.Value)} → {Num.Short(endValue.Value)} (Δ {Num.Signed(signedDelta)} т). Арифметическая Δ тега недействительна.";
            findings.Add(new Finding(
                $"tag.reset.{side.ToString().ToLowerInvariant()}",
                FindingSeverity.Warning,
                "Подозрение на сброс/обнуление сумматора",
                $"Тег {side.RuGenitive()} «{tag}»: начало {Num.Short(startValue.Value)} т ({start:dd.MM HH:mm:ss}), конец {Num.Short(endValue.Value)} т ({end:dd.MM HH:mm:ss}), Δ {Num.Signed(signedDelta)} т. " +
                "Показания сумматора снизились — вероятен сброс или обнуление; вычитать «конец − начало» для массы нельзя.",
                "Проверить в тренде момент сброса/обнуления и оценить расход по участкам до/после сброса; арифметическую Δ не использовать как подтверждение массы.",
                side));
        }
        else if (evaluation.DirectionAnomaly)
        {
            state = SideTagState.DirectionAnomaly;
            statusLabel = isStale ? "направление тега не то · устарело" : "направление тега не то";
            statusDetail = $"Тег «{tag}» ({TagSemantics.KindLabel(kind)}) изменился в противоположную ожидаемой сторону: {Num.Short(startValue.Value)} → {Num.Short(endValue.Value)} (Δ {Num.Signed(signedDelta)} т).";
            findings.Add(new Finding(
                $"tag.direction.{side.ToString().ToLowerInvariant()}",
                FindingSeverity.Warning,
                $"Тег {side.RuGenitive()} изменился не в ту сторону",
                statusDetail + " Для массы/уровня резервуара ожидается " + (side == Side.Source ? "снижение при откачке." : "рост при приходе."),
                "Проверить, тот ли тег привязан к стороне, и не было ли параллельного прихода/расхода в ёмкости; сверить тренд.",
                side));
        }
        else
        {
            var expected = expectedDelta ?? 0;
            var diff = mass.Value - expected;
            massMinusExpected = diff;
            var absDiff = Math.Abs(diff);
            var denom = Math.Max(Math.Abs(mass.Value), Math.Abs(expected));
            diffPct = denom > 0 ? absDiff / denom * 100.0 : 0;

            if (expected <= tolAbs)
            {
                state = SideTagState.TagUnchanged;
                confirmed = absDiff <= matchTol;
                statusLabel = isStale ? "тег не менялся · значение устарело" : "тег не менялся";
                statusDetail = $"Значения тега на начало и конец совпадают: {Num.Short(startValue.Value)} т. Масса стороны — {Num.Tons(mass.Value)}.";
                if (mass.Value <= tolAbs)
                {
                    findings.Add(new Finding(
                        $"tag.unchanged.{side.ToString().ToLowerInvariant()}",
                        FindingSeverity.Warning,
                        $"Тег {side.RuGenitive()} не менялся за операцию",
                        $"Начало {Num.Short(startValue.Value)} т ({start:dd.MM HH:mm:ss}), конец {Num.Short(endValue.Value)} т ({end:dd.MM HH:mm:ss}), Δ = 0. Масса стороны = 0 т. Прибор не зафиксировал изменения.",
                        "Проверить, была ли фактическая перекачка; обновляется ли тег/архив; корректно ли закрыта операция. Если расход был — искать причину в приборе/сборе данных.",
                        side));
                }
                else
                {
                    findings.Add(new Finding(
                        $"tag.unchanged.{side.ToString().ToLowerInvariant()}",
                        FindingSeverity.Warning,
                        $"Масса есть, но тег {side.RuGenitive()} не менялся",
                        $"Масса стороны — {Num.Tons(mass.Value)}, при этом тег «{tag}» на начало и конец равен {Num.Short(startValue.Value)} т (Δ = 0).",
                        "Проверить, тот ли тег привязан к стороне, обновляется ли он, и откуда взялась масса (ручной ввод/пересчёт/закрытие).",
                        side));
                }
            }
            else if (absDiff <= matchTol)
            {
                state = SideTagState.Confirmed;
                confirmed = true;
                statusLabel = isStale ? "подтверждается тегом · значение устарело" : "подтверждается тегом";
                statusDetail = $"Масса {Num.Tons(mass.Value)} ≈ Δ тега {Num.Signed(expected)} т (разница {Num.Signed(diff)} т).";
                var directionNote = kind switch
                {
                    TagKind.Totalizer => "прирост сумматора",
                    TagKind.TankMass => side == Side.Source ? "снижение массы резервуара" : "прирост массы резервуара",
                    TagKind.Level => side == Side.Source ? "снижение уровня в резервуаре" : "прирост уровня в резервуаре",
                    _ => "изменение тега по модулю (направление не проверялось)"
                };
                findings.Add(new Finding(
                    $"tag.confirmed.{side.ToString().ToLowerInvariant()}",
                    FindingSeverity.Success,
                    $"Масса {side.RuGenitive()} подтверждается тегом",
                    $"Масса стороны {Num.Tons(mass.Value)} ≈ Δ тега {Num.Signed(expected)} т ({directionNote}); разница {Num.Signed(diff)} т ({Num.Pct(diffPct)}%).",
                    null,
                    side));
            }
            else
            {
                state = SideTagState.Inconsistent;
                confirmed = false;
                if (mass.Value <= tolAbs)
                {
                    statusLabel = isStale ? "по тегу есть расход · устарело" : "по тегу есть расход, масса 0";
                    statusDetail = $"Масса стороны = 0 т, но тег изменился на {Num.Signed(expected)} т.";
                    findings.Add(new Finding(
                        $"tag.unaccounted.{side.ToString().ToLowerInvariant()}",
                        FindingSeverity.Critical,
                        $"По тегу {side.RuGenitive()} расход есть, а масса стороны = 0",
                        $"Тег «{tag}»: {Num.Short(startValue.Value)} → {Num.Short(endValue.Value)} т, ожидаемое изменение {Num.Signed(expected)} т. Масса стороны в операции = 0 т — расход не учтён в массе.",
                        "Сверить массу стороны с Δ тега в PI; проверить ручной ввод, аудит и пересчёт/закрытие операции. Если перекачка была — масса в I-OMS занижена.",
                        side));
                }
                else
                {
                    statusLabel = isStale ? "масса не подтверждается · устарело" : "масса не подтверждается тегом";
                    statusDetail = $"Масса {Num.Tons(mass.Value)}, ожидаемое изменение тега {Num.Signed(expected)} т; разница {Num.Signed(diff)} т ({Num.Pct(diffPct)}%).";
                    findings.Add(new Finding(
                        $"tag.mismatch.{side.ToString().ToLowerInvariant()}",
                        FindingSeverity.Warning,
                        $"Масса {side.RuGenitive()} не подтверждается тегом",
                        $"Масса стороны {Num.Tons(mass.Value)}, тег «{tag}»: {Num.Short(startValue.Value)} → {Num.Short(endValue.Value)} т, ожидаемое изменение {Num.Signed(expected)} т. Разница {Num.Signed(diff)} т ({Num.Pct(diffPct)}%).",
                        "Проверить привязку и тип тега, значения PI на границах, ручной ввод и аудит; сверить тренд около начала/конца операции.",
                        side));
                }
            }
        }

        // Устаревшие значения показываем отдельным предупреждением, если есть ненулевая масса
        // или ожидаемое изменение: для простаивающего тега с массой 0 это нормально.
        if (isStale && (mass > 0 || (expectedDelta ?? 0) > tolAbs))
        {
            var parts = new List<string>();
            AppendStale(parts, "на начало", start, startReading, options.StaleAfter);
            AppendStale(parts, "на конец", end, endReading, options.StaleAfter);
            var detail = string.Join("; ", parts) + ". Последнее архивное значение могло не обновиться к границе операции.";
            findings.Add(new Finding(
                $"tag.stale.{side.ToString().ToLowerInvariant()}",
                FindingSeverity.Warning,
                $"Устаревшее значение PI по тегу {side.RuGenitive()}",
                detail,
                "Проверить, обновляется ли тег и не оборвался ли сбор; сравнить с трендом около границы операции и фактическим временем архивной записи.",
                side));
        }

        return Result();

        SideDiagnosis Result() => new()
        {
            Side = side,
            Operation = op,
            Tag = tag,
            Mass = mass,
            MeasuredMass = measured,
            ManualMass = manual,
            TagKind = kind,
            StartMoment = start,
            EndMoment = end,
            StartReading = startReading,
            EndReading = endReading,
            State = state,
            StatusLabel = statusLabel ?? "",
            StatusDetail = statusDetail,
            SignedTagDelta = signedDelta,
            ExpectedTagDelta = expectedDelta,
            MassMinusExpected = massMinusExpected,
            DifferencePct = diffPct,
            ConfirmedByTag = confirmed,
            IsStale = isStale,
            Findings = findings
        };
    }

    private static void AppendStale(List<string> parts, string boundary, DateTime requested, PiReading? reading, TimeSpan threshold)
    {
        if (reading is null || !reading.HasValue || !reading.ArchiveTime.HasValue) return;
        var age = requested - reading.ArchiveTime.Value;
        if (age <= threshold) return;
        var ageText = FormatAge(age);
        parts.Add($"{boundary} запрошено {requested:dd.MM HH:mm:ss}, последняя архивная запись — {reading.ArchiveTime.Value:dd.MM HH:mm:ss} (на {ageText} раньше)");
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalDays >= 1) return $"{Num.Short(age.TotalDays, "0.#")} сут";
        if (age.TotalHours >= 1) return $"{Num.Short(age.TotalHours, "0.#")} ч";
        return $"{Math.Max(1, (int)Math.Round(age.TotalMinutes))} мин";
    }

    private static (string Verdict, string NextStep) BuildVerdict(
        Operation op,
        OperationAssessment assessment,
        SideDiagnosis source,
        SideDiagnosis receiver,
        DiagnosisOptions options,
        TagContext context)
    {
        var src = source.Mass;
        var dst = receiver.Mass;
        var anyMissing = !src.HasValue || !dst.HasValue;
        var anyZero = src == 0 || dst == 0;

        if (anyMissing || anyZero)
        {
            return BuildZeroVerdict(op, assessment, source, receiver, options, context);
        }

        if (assessment.HasImbalance)
        {
            var delta = (dst ?? 0) - (src ?? 0);
            var sign = delta < 0 ? "приёмник меньше источника" : "приёмник больше источника";
            var pct = Num.Pct(assessment.Operation.DeltaPct);
            var head = $"Расхождение {Num.Tons(Math.Abs(delta))} ({pct}%): {sign}";

            // Сопутствующие замечания по тегам (сброс/направление/устаревание) не должны
            // теряться в вердикте о разбалансе, даже если они относятся к «другой» стороне.
            var caveats = new List<string>();
            var caveatActions = new HashSet<string>();
            foreach (var side in new[] { source, receiver })
            {
                var name = side.Side.Ru();
                if (side.State == SideTagState.ResetSuspected)
                {
                    caveats.Add($"{name}: подозрение на сброс/обнуление сумматора");
                    caveatActions.Add("reset");
                }
                else if (side.State == SideTagState.DirectionAnomaly)
                {
                    caveats.Add($"{name}: тег изменился не в ту сторону");
                    caveatActions.Add("direction");
                }
                if (side.IsStale && (side.Mass ?? 0) > 0)
                {
                    caveats.Add($"{name}: значение PI устарело");
                    caveatActions.Add("stale");
                }
            }
            var caveatText = caveats.Count > 0 ? " При этом: " + string.Join("; ", caveats) + "." : "";
            var caveatNext = caveatActions.Contains("reset") || caveatActions.Contains("direction")
                ? " Также проверить тег с замечанием (сброс/направление) в тренде — его Δ недостоверна."
                : caveatActions.Contains("stale")
                    ? " Также проверить актуальность и обновление тега: значение PI устарело."
                    : "";

            var srcGood = source.ConfirmedByTag == true;
            var dstGood = receiver.ConfirmedByTag == true;
            if (srcGood && dstGood)
            {
                return (
                    head + ". Обе массы подтверждаются тегами — это расхождение измерений или фактические потери, а не ошибка ввода масс." + caveatText,
                    "Проверить погрешность приборов и фактические потери; данные I-OMS по обеим сторонам согласуются с тегами. Искать ошибку в массе операции не нужно." + caveatNext);
            }

            var bad = new List<SideDiagnosis>();
            if (source.ConfirmedByTag == false) bad.Add(source);
            if (receiver.ConfirmedByTag == false) bad.Add(receiver);
            if (bad.Count > 0)
            {
                var badText = string.Join(" и ", bad.Select(s => s.Side.RuGenitive()));
                var details = string.Join("; ", bad.Select(s => s.StatusDetail));
                var goodText = "";
                if (srcGood ^ dstGood)
                    goodText = $" {(srcGood ? "Источник" : "Приёмник")} тегом подтверждается.";
                var who = bad.Count == 1 ? $"Сторона {badText} не подтверждается тегом" : $"Стороны {badText} не подтверждаются тегами";
                var nextBad = bad.Any(s => s.State == SideTagState.TagUnchanged)
                    ? "Проверить, тот ли тег привязан к стороне и обновляется ли он; откуда взялась масса (ручной ввод/пересчёт/закрытие) и что показывает аудит."
                    : "Сверить массу неподтверждённой стороны с Δ её тега; проверить ручной ввод, аудит и пересчёт/закрытие операции. Если теги исправны — искать причину в учёте, а не в приборах.";
                return (head + $". {who}: {details.TrimEnd('.')}.{goodText}" + caveatText, nextBad + caveatNext);
            }

            // Ни одна сторона не подтверждена явно: нет тега / не читали / сброс / нет данных.
            var reasons = new List<string>();
            foreach (var side in new[] { source, receiver })
            {
                var reason = side.State switch
                {
                    SideTagState.NoTag => $"{side.Side.Ru()}: тег не указан",
                    SideTagState.NotRead => $"{side.Side.Ru()}: PI не прочитан",
                    SideTagState.ReadError => $"{side.Side.Ru()}: ошибка PI",
                    SideTagState.NoData => $"{side.Side.Ru()}: нет значений PI",
                    SideTagState.ResetSuspected => $"{side.Side.Ru()}: подозрение на сброс сумматора",
                    SideTagState.DirectionAnomaly => $"{side.Side.Ru()}: тег изменился не в ту сторону",
                    SideTagState.MassMissing => $"{side.Side.Ru()}: масса не заполнена",
                    _ => null
                };
                if (reason is not null) reasons.Add(reason);
            }
            var tail = reasons.Count > 0 ? " Проверить теги не удалось полностью (" + string.Join("; ", reasons) + ")." : "";
            var anyRead = source.HasReadings || receiver.HasReadings;
            var nextUnclear = !anyRead
                ? "Прочитать значения PI на границы операции, чтобы понять, какая сторона подтверждается тегом."
                : source.IsResetSuspected || receiver.IsResetSuspected
                    ? "Проверить сброс/обнуление сумматора в тренде; арифметическую Δ тега использовать нельзя. После проверки тегов решить, чья сторона не подтверждается."
                    : "Проверить отсутствующие теги/значения PI и ручной ввод; после чтения PI сравнить каждую массу с Δ её тега.";
            var unclearCaveat = caveatActions.Contains("stale") ? " При этом значение PI устарело." : "";
            var unclearNext = caveatActions.Contains("stale") ? " Также проверить актуальность и обновление тега." : "";
            return (head + "." + tail + unclearCaveat, nextUnclear + unclearNext);
        }

        // Нет проблем с массами: ручной ввод / незакрытая / здорово / только замечания по тегам.
        var notes = new List<string>();
        if (assessment.HasManualInput) notes.Add("есть ручной ввод массы");
        if (assessment.IsOpen) notes.Add("операция не закрыта");
        var warnings = new List<string>();
        var warningActions = new List<string>();
        foreach (var side in new[] { source, receiver })
        {
            var name = side.Side.Ru();
            switch (side.State)
            {
                case SideTagState.ResetSuspected:
                    warnings.Add($"{name}: на теге возможен сброс/обнуление сумматора — Δ недостоверна");
                    warningActions.Add("reset");
                    break;
                case SideTagState.DirectionAnomaly:
                    warnings.Add($"{name}: тег изменился в неожиданную сторону");
                    warningActions.Add("tag");
                    break;
                case SideTagState.Inconsistent:
                    warnings.Add($"{name}: масса не подтверждается тегом ({side.StatusDetail})");
                    warningActions.Add("mismatch");
                    break;
                case SideTagState.TagUnchanged when side.ConfirmedByTag == false:
                    warnings.Add($"{name}: масса есть, но тег не менялся");
                    warningActions.Add("unchanged");
                    break;
                case SideTagState.ReadError:
                    warnings.Add($"{name}: ошибка чтения PI");
                    warningActions.Add("read");
                    break;
                case SideTagState.NoData:
                    warnings.Add($"{name}: в PI нет значений на границах операции");
                    warningActions.Add("read");
                    break;
                case SideTagState.NoTag:
                    warnings.Add($"{name}: тег не указан");
                    warningActions.Add("notag");
                    break;
            }
            if (side.IsStale && (side.Mass ?? 0) > 0)
            {
                warnings.Add($"{name}: значение PI устарело");
                warningActions.Add("stale");
            }
        }

        var confirmedCount = (source.ConfirmedByTag == true ? 1 : 0) + (receiver.ConfirmedByTag == true ? 1 : 0);
        string verdict;
        if (warnings.Count > 0)
        {
            verdict = "Массы в допуске, но есть замечания по тегам: " + string.Join("; ", warnings) + ".";
            if (notes.Count > 0) verdict += " Также: " + string.Join(", ", notes) + ".";
        }
        else if (notes.Count > 0)
        {
            verdict = "Массы в допуске; " + string.Join(", ", notes) + ".";
            if (confirmedCount == 2) verdict += " Обе массы подтверждаются тегами.";
        }
        else if (confirmedCount == 2)
        {
            verdict = "Массы в допуске; обе стороны подтверждаются тегами.";
        }
        else if (source.HasValues || receiver.HasValues)
        {
            verdict = confirmedCount == 1
                ? "Массы в допуске; одна сторона подтверждается тегом, по второй нет полного подтверждения."
                : "Массы в допуске; теги не подтверждают массы полностью — проверьте замечания.";
        }
        else
        {
            verdict = "Массы в допуске; теги PI не проверялись.";
        }

        string nextStep;
        if (warningActions.Contains("reset"))
            nextStep = "Проверить сброс/обнуление сумматора в тренде; арифметическую Δ тега использовать нельзя — оценить расход по участкам до/после сброса.";
        else if (warningActions.Contains("mismatch"))
            nextStep = "Сверить массу стороны с Δ её тега; проверить привязку и тип тега, ручной ввод, аудит и пересчёт/закрытие операции.";
        else if (warningActions.Contains("unchanged"))
            nextStep = "Проверить, тот ли тег привязан к стороне и обновляется ли он; откуда взялась масса (ручной ввод/пересчёт/закрытие) и что показывает аудит.";
        else if (warningActions.Contains("read"))
            nextStep = "Проверить доступность PI, имя тега и наличие архива; повторить чтение значений на границы операции.";
        else if (warningActions.Contains("stale"))
            nextStep = "Проверить, обновляется ли тег и не оборвался ли сбор; сравнить с трендом около границы операции.";
        else if (warningActions.Contains("tag"))
            nextStep = "Проверить, тот ли тег привязан к стороне, и не было ли параллельного прихода/расхода; сверить тренд.";
        else if (warningActions.Contains("notag"))
            nextStep = "Проверить привязку тега стороны к объекту/операции; возможные теги из других операций того же объекта — в подсказках и тренде. Если тег есть, но не попадает в операцию — проверить выгрузку/закрытие.";
        else if (assessment.HasManualInput)
            nextStep = "Сверить ручной ввод с приборными значениями и журналом аудита: ручная масса заменяет приборную в расчёте.";
        else if (assessment.IsOpen)
            nextStep = "Проверить, должна ли операция быть закрыта; для незакрытой операции конец периода — время разбора.";
        else if (confirmedCount == 2)
            nextStep = "Действий не требуется.";
        else
            nextStep = "При необходимости прочитать PI на границы операции или открыть тренд; явных проблем с массами нет.";
        return (verdict, nextStep);
    }

    private static (string Verdict, string NextStep) BuildZeroVerdict(
        Operation op,
        OperationAssessment assessment,
        SideDiagnosis source,
        SideDiagnosis receiver,
        DiagnosisOptions options,
        TagContext context)
    {
        var src = source.Mass;
        var dst = receiver.Mass;
        var missingSides = new List<Side>();
        var zeroSides = new List<Side>();
        if (!src.HasValue) missingSides.Add(Side.Source);
        else if (src == 0) zeroSides.Add(Side.Source);
        if (!dst.HasValue) missingSides.Add(Side.Receiver);
        else if (dst == 0) zeroSides.Add(Side.Receiver);

        string head;
        if (missingSides.Count > 0 && zeroSides.Count > 0)
            head = "Нет массы / нулевые значения";
        else if (missingSides.Count == 2)
            head = "Обе массы отсутствуют";
        else if (missingSides.Count == 1)
            head = $"Нет массы: {missingSides[0].Ru()}";
        else if (zeroSides.Count == 2)
            head = "Обе массы нулевые";
        else
            head = $"Нулевая масса {(zeroSides.Count == 1 ? zeroSides[0].RuGenitive() : "стороны")}";

        var bad = new List<SideDiagnosis>();
        if (!src.HasValue || src == 0) bad.Add(source);
        if (!dst.HasValue || dst == 0) bad.Add(receiver);
        var single = bad.Count == 1;
        var clauses = new List<string>();
        var actions = new List<string>();
        var tolAbs = options.MatchAbsToleranceTons;

        foreach (var side in bad)
        {
            var label = single ? "" : side.Side.Ru() + " — ";
            switch (side.State)
            {
                case SideTagState.NoTag:
                    clauses.Add(label + "тег не указан");
                    if (!actions.Contains("tag"))
                    {
                        var suggestions = context.Suggestions.Where(s => s.Side == side.Side).Take(2).ToList();
                        actions.Add("tag");
                        if (suggestions.Count > 0)
                            clauses.Add("возможный тег: " + string.Join(", ", suggestions.Select(s => $"«{s.Tag}»")));
                    }
                    break;
                case SideTagState.NotRead:
                    clauses.Add(label + "PI не прочитан — нажмите «Читать PI»");
                    if (!actions.Contains("read")) actions.Add("read");
                    break;
                case SideTagState.ReadError:
                    clauses.Add(label + "ошибка чтения PI");
                    if (!actions.Contains("read")) actions.Add("read");
                    break;
                case SideTagState.NoData:
                    clauses.Add(label + "в PI нет значений на границах операции");
                    if (!actions.Contains("read")) actions.Add("read");
                    break;
                case SideTagState.ResetSuspected:
                    clauses.Add(label + "на теге возможен сброс/обнуление сумматора — Δ недостоверна");
                    if (!actions.Contains("reset")) actions.Add("reset");
                    break;
                case SideTagState.DirectionAnomaly:
                    clauses.Add(label + "тег изменился в неожиданную сторону");
                    if (!actions.Contains("tag")) actions.Add("tag");
                    break;
                case SideTagState.TagUnchanged:
                    clauses.Add(label + "тег не менялся — прибор не зафиксировал изменение");
                    if (!actions.Contains("unchanged")) actions.Add("unchanged");
                    break;
                case SideTagState.Inconsistent:
                    if ((side.ExpectedTagDelta ?? 0) > tolAbs)
                    {
                        clauses.Add(label + $"по тегу есть расход (Δ {Num.Signed(side.ExpectedTagDelta)} т), но масса стороны 0 — расход не учтён");
                        if (!actions.Contains("unaccounted")) actions.Add("unaccounted");
                    }
                    else
                    {
                        clauses.Add(label + "тег не менялся");
                        if (!actions.Contains("unchanged")) actions.Add("unchanged");
                    }
                    break;
                case SideTagState.Confirmed:
                    clauses.Add(label + "тег подтверждает нулевое изменение");
                    break;
                case SideTagState.MassMissing:
                    clauses.Add(label + "масса не заполнена");
                    break;
                default:
                    clauses.Add(label + side.StatusLabel);
                    break;
            }
        }

        // Если вторая (ненулевая) сторона уже подтверждена тегом — это полезный факт для разбора.
        var other = bad.Count == 1 ? (bad[0].Side == Side.Source ? receiver : source) : null;
        if (other is not null && other.ConfirmedByTag == true)
            clauses.Add($"{other.Side.Ru()} подтверждается тегом");

        var verdict = head + ": " + string.Join("; ", clauses) + ".";
        string next;
        if (actions.Contains("unaccounted"))
            next = "Сверить массу стороны с Δ тега в PI; проверить ручной ввод, аудит и пересчёт/закрытие операции. Если расход по прибору был — масса в I-OMS занижена.";
        else if (actions.Contains("reset"))
            next = "Проверить в тренде момент сброса/обнуления сумматора; арифметическую Δ тега использовать нельзя. Оценить расход по участкам до/после сброса и сверить массу операции.";
        else if (actions.Contains("read"))
            next = "Прочитать значения PI на границы операции: проверить, менялись ли теги и есть ли архивные значения. Кнопка «Читать PI» в карточке операции.";
        else if (actions.Contains("unchanged"))
            next = "Проверить, была ли фактическая перекачка; обновляется ли тег/архив; корректно ли закрыта операция. Если расход был — искать причину в приборе/сборе данных и сверить аудит.";
        else if (actions.Contains("tag"))
            next = "Проверить привязку тега стороны к объекту/операции и возможные теги из других операций; открыть их в тренде. При необходимости проверить закрытие операции и аудит.";
        else
            next = "Проверить теги на границах операции, ручной ввод и аудит I-OMS.";
        return (verdict, next);
    }
}
